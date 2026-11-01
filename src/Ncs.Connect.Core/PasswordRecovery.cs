using System.Net;
using System.Net.Mail;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ncs.Connect.Core;

public enum PasswordRecoveryStage { New, AwaitingCode, Verified, ChangingPassword, Completed, Uncertain, Closed }
public sealed record PasswordRecoveryResult(bool PasswordChanged, bool GlobalSignOutConfirmed);

// A password-recovery session never becomes the application's signed-in session.
// Its tokens stay private; no token, password or email code is written to disk.
public sealed class PasswordRecoveryClient
{
    private readonly HttpClient _http;
    private readonly PublicConfiguration _configuration;
    private readonly Uri _auth;
    private readonly DesktopNetworkOptions _network;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private PasswordRecoveryStage _stage;
    private SupabaseSession? _session;
    private string _email = "";
    private long _generation;
    private DateTimeOffset _resendAt, _verifiedUntil, _passwordRetryAt;
    public IMfaSession SecondFactor { get; }
    public string Email { get { lock (_sync) return _email; } }
    public PasswordRecoveryStage Stage { get { lock (_sync) return _stage; } }
    public DateTimeOffset ResendAt { get { lock (_sync) return _resendAt; } }
    public DateTimeOffset PasswordRetryAt { get { lock (_sync) return _passwordRetryAt; } }

    public PasswordRecoveryClient(HttpClient http, PublicConfiguration configuration, DesktopNetworkOptions? options = null, TimeProvider? time = null)
    {
        _http = http; _configuration = configuration; _auth = DesktopHttp.AuthOrigin(configuration);
        _network = (options ?? new()).Checked() with { MaxAttempts = 1 };
        _time = time ?? TimeProvider.System;
        SecondFactor = new RecoveryMfa(this);
    }
    private long Generation { get { lock (_sync) return _generation; } }
    private void Check(long version)
    {
        lock (_sync) if (_generation != version || _stage == PasswordRecoveryStage.Closed)
            throw new ConnectException("RECOVERY_CLOSED");
    }
    private static string EmailInput(string email)
    {
        string value = email?.Trim() ?? "";
        if (value.Length is < 3 or > 254 || !MailAddress.TryCreate(value, out var parsed) || parsed.Address != value || !value.Contains('@'))
            throw new ConnectException("RECOVERY_EMAIL_INVALID");
        return value;
    }
    public static void ValidatePasswords(string password, string confirmation)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length > 1024) throw new ConnectException("RECOVERY_PASSWORD_INVALID");
        if (!string.Equals(password, confirmation, StringComparison.Ordinal)) throw new ConnectException("RECOVERY_PASSWORD_MISMATCH");
    }
    private Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, string? token, object? body, CancellationToken ct) =>
        DesktopHttp.SendAsync(_http, () =>
        {
            var request = new HttpRequestMessage(method, new Uri(_auth, "auth/v1/" + path));
            request.Headers.Add("apikey", _configuration.PublishableKey);
            if (token is not null) request.Headers.Authorization = new("Bearer", token);
            if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
            return request;
        }, retry: false, _network, ct);

    private static async Task<ConnectException> FailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? source = await DesktopHttp.ErrorCodeAsync(response, ct).ConfigureAwait(false);
        string code = (int)response.StatusCode == 429 ? "RECOVERY_TRY_LATER" : source switch
        {
            "otp_expired" or "otp_disabled" or "invalid_credentials" => "RECOVERY_CODE_INVALID",
            "weak_password" => "RECOVERY_PASSWORD_WEAK",
            "same_password" => "RECOVERY_PASSWORD_SAME",
            "insufficient_aal" => "RECOVERY_MFA_REQUIRED",
            "captcha_failed" or "captcha_required" => "RECOVERY_CAPTCHA_REQUIRED",
            "reauthentication_needed" or "reauthentication_not_valid" or "current_password_required" or "session_not_found" or "bad_jwt" => "RECOVERY_SESSION_EXPIRED",
            "email_address_not_authorized" or "email_address_invalid" or "email_provider_disabled" or "email_not_confirmed" => "RECOVERY_EMAIL_UNAVAILABLE",
            _ => "RECOVERY_UNAVAILABLE"
        };
        return new ConnectException(code, (int)response.StatusCode);
    }
    public async Task RequestCodeAsync(string email, CancellationToken ct = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token); ct = operation.Token;
        string value = EmailInput(email); long version = Generation;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Check(version);
            lock (_sync)
            {
                if (_stage is not (PasswordRecoveryStage.New or PasswordRecoveryStage.AwaitingCode)) throw new ConnectException("RECOVERY_RESTART");
                if (_email.Length > 0 && !string.Equals(_email, value, StringComparison.OrdinalIgnoreCase)) throw new ConnectException("RECOVERY_RESTART");
                if (_resendAt > _time.GetUtcNow()) throw new ConnectException("RECOVERY_TRY_LATER", 429);
                _email = value; _stage = PasswordRecoveryStage.AwaitingCode;
                // Cooldown also covers an email that may have been sent before a lost response.
                _resendAt = _time.GetUtcNow().AddSeconds(60);
            }
            using var response = await RequestAsync(HttpMethod.Post, "recover", null, new { email = value }, ct).ConfigureAwait(false);
            Check(version);
            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 429)
                    lock (_sync) _resendAt = _time.GetUtcNow() + (DesktopHttp.RetryAfter(response) is { } delay && delay > TimeSpan.FromSeconds(60) ? delay : TimeSpan.FromSeconds(60));
                throw await FailureAsync(response, ct).ConfigureAwait(false);
            }
            // Success deliberately does not claim that the address exists or that email arrived.
        }
        finally { _gate.Release(); }
    }
    public async Task VerifyCodeAsync(string code, CancellationToken ct = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token); ct = operation.Token;
        if (code is not { Length: >= 6 and <= 10 } || code.Any(c => !char.IsAsciiDigit(c))) throw new ConnectException("RECOVERY_CODE_INVALID");
        long version = Generation;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Check(version); string email;
            lock (_sync)
            {
                if (_stage != PasswordRecoveryStage.AwaitingCode) throw new ConnectException("RECOVERY_RESTART");
                email = _email;
            }
            using var response = await RequestAsync(HttpMethod.Post, "verify", null, new { email, token = code, type = "recovery" }, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) { Check(version); throw await FailureAsync(response, ct).ConfigureAwait(false); }
            var result = await DesktopHttp.JsonAsync<AuthResponse>(response, "RECOVERY_UNAVAILABLE", ct).ConfigureAwait(false);
            var session = SupabaseSession.FromRecoveryResponse(_http, _configuration, _network, _time, result, email);
            bool accepted;
            lock (_sync)
            {
                accepted = _generation == version && _stage == PasswordRecoveryStage.AwaitingCode && !ct.IsCancellationRequested;
                if (accepted) { _session = session; _verifiedUntil = _time.GetUtcNow().AddMinutes(10); _stage = PasswordRecoveryStage.Verified; }
            }
            if (!accepted)
            {
                await ClearAsync(session).ConfigureAwait(false);
                Check(version); ct.ThrowIfCancellationRequested(); throw new ConnectException("RECOVERY_RESTART");
            }
        }
        finally { _gate.Release(); }
    }
    private SupabaseSession Verified(long version)
    {
        Check(version);
        lock (_sync)
        {
            if (_stage == PasswordRecoveryStage.Uncertain) throw new ConnectException("RECOVERY_RESULT_UNCERTAIN");
            if (_stage != PasswordRecoveryStage.Verified || _session is null) throw new ConnectException("RECOVERY_VERIFY_FIRST");
            if (_verifiedUntil <= _time.GetUtcNow()) throw new ConnectException("RECOVERY_SESSION_EXPIRED");
            return _session;
        }
    }
    private async Task<T> WithVerifiedAsync<T>(Func<SupabaseSession, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token); ct = operation.Token;
        long version = Generation; await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { var result = await action(Verified(version), ct).ConfigureAwait(false); Check(version); return result; }
        finally { _gate.Release(); }
    }
    public async Task<PasswordRecoveryResult> ChangePasswordAsync(string password, string confirmation, CancellationToken ct = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token); ct = operation.Token;
        ValidatePasswords(password, confirmation); long version = Generation;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        SupabaseSession? session = null; bool attempted = false, definitiveRejection = false;
        try
        {
            session = Verified(version);
            lock (_sync) if (_passwordRetryAt > _time.GetUtcNow()) throw new ConnectException("RECOVERY_TRY_LATER", 429);
            var status = await session.MfaStatusAsync(ct).ConfigureAwait(false);
            Check(version);
            if (status.HasVerifiedFactor && !status.IsAal2) throw new ConnectException("RECOVERY_MFA_REQUIRED", 403);
            string token = await session.AccessTokenAsync(ct).ConfigureAwait(false);
            Check(version); ct.ThrowIfCancellationRequested();
            lock (_sync) { Check(version); ct.ThrowIfCancellationRequested(); _stage = PasswordRecoveryStage.ChangingPassword; }
            attempted = true;
            using var response = await RequestAsync(HttpMethod.Put, "user", token, new { password }, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                definitiveRejection = (int)response.StatusCode is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout;
                if (definitiveRejection)
                {
                    lock (_sync) if (_generation == version && _stage != PasswordRecoveryStage.Closed)
                    {
                        _stage = PasswordRecoveryStage.Verified;
                        if ((int)response.StatusCode == 429) _passwordRetryAt = _time.GetUtcNow() + (DesktopHttp.RetryAfter(response) ?? TimeSpan.FromSeconds(60));
                    }
                    throw await FailureAsync(response, ct).ConfigureAwait(false);
                }
                throw new ConnectException("RECOVERY_RESULT_UNCERTAIN", (int)response.StatusCode);
            }
            var changed = await DesktopHttp.JsonAsync<AuthUser>(response, "RECOVERY_RESULT_UNCERTAIN", ct).ConfigureAwait(false);
            if (changed.Id != session.User?.Id || !string.Equals(changed.Email, _email, StringComparison.OrdinalIgnoreCase)) throw new ConnectException("RECOVERY_RESULT_UNCERTAIN", 502);
            Check(version);
            lock (_sync) { Check(version); _stage = PasswordRecoveryStage.Completed; }
            bool signedOut = false;
            try
            {
                using var logout = await RequestAsync(HttpMethod.Post, "logout?scope=global", token, null, CancellationToken.None).ConfigureAwait(false);
                signedOut = logout.IsSuccessStatusCode;
            }
            catch (Exception) { /* Password change succeeded; do not misreport it as a failed change. */ }
            lock (_sync) if (ReferenceEquals(_session, session)) _session = null;
            await ClearAsync(session).ConfigureAwait(false);
            return new(true, signedOut);
        }
        catch (Exception) when (attempted && !definitiveRejection && Stage != PasswordRecoveryStage.Completed)
        {
            lock (_sync)
            {
                if (_generation == version && _stage != PasswordRecoveryStage.Closed) _stage = PasswordRecoveryStage.Uncertain;
                if (ReferenceEquals(_session, session)) _session = null;
            }
            if (session is not null) await ClearAsync(session).ConfigureAwait(false);
            throw new ConnectException("RECOVERY_RESULT_UNCERTAIN");
        }
        finally { _gate.Release(); }
    }
    public async Task CloseAsync()
    {
        SupabaseSession? session;
        lock (_sync) { _generation++; _stage = PasswordRecoveryStage.Closed; session = _session; _session = null; }
        _lifetime.Cancel();
        if (session is not null) await ClearAsync(session).ConfigureAwait(false);
    }
    private static async Task ClearAsync(SupabaseSession session)
    { try { await session.SignOutAsync().ConfigureAwait(false); } catch (Exception) { /* Local sign-out clears memory before remote I/O. */ } }
    private sealed class RecoveryMfa(PasswordRecoveryClient owner) : IMfaSession
    {
        public Task<MfaStatus> MfaStatusAsync(CancellationToken ct = default) => owner.WithVerifiedAsync((s, op) => s.MfaStatusAsync(op), ct);
        public Task<TotpChallenge> ChallengeTotpAsync(Guid factor, CancellationToken ct = default) => owner.WithVerifiedAsync((s, op) => s.ChallengeTotpAsync(factor, op), ct);
        public Task VerifyTotpAsync(TotpChallenge challenge, string code, CancellationToken ct = default) => owner.WithVerifiedAsync(async (s, op) => { await s.VerifyTotpAsync(challenge, code, op).ConfigureAwait(false); return true; }, ct);
        public Task<TotpEnrollment> EnrollTotpAsync(CancellationToken ct = default) => throw new ConnectException("RECOVERY_FACTOR_MANAGEMENT_DENIED");
        public Task RemoveUnverifiedTotpAsync(Guid factor, CancellationToken ct = default) => throw new ConnectException("RECOVERY_FACTOR_MANAGEMENT_DENIED");
    }
}

public sealed partial class SupabaseSession
{
    internal static SupabaseSession FromRecoveryResponse(HttpClient http, PublicConfiguration config, DesktopNetworkOptions network,
        TimeProvider time, AuthResponse result, string email)
    {
        // Only this assembly's successful POST /verify(type=recovery) path uses this factory.
        // Claims below are consistency checks on the trusted HTTPS response, not a JWT signature verifier.
        if (result.User is null || result.User.Id == Guid.Empty || !string.Equals(result.User.Email, email, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(result.AccessToken) || string.IsNullOrWhiteSpace(result.RefreshToken) || result.ExpiresIn is <= 0 or > 604800 ||
            !RecoveryProof(result.AccessToken, result.User.Id, config, time)) throw new ConnectException("RECOVERY_UNAVAILABLE", 502);
        var session = new SupabaseSession(http, config, network, time);
        session._state = new(result.AccessToken, result.RefreshToken, time.GetUtcNow().AddSeconds(result.ExpiresIn), result.User);
        return session;
    }
    private static bool RecoveryProof(string token, Guid user, PublicConfiguration config, TimeProvider time)
    {
        try
        {
            if (token.Length > 32768) return false;
            var parts = token.Split('.'); if (parts.Length != 3) return false;
            string encoded = parts[1].Replace('-', '+').Replace('_', '/');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
            var p = doc.RootElement;
            return p.ValueKind == JsonValueKind.Object && p.GetProperty("iss").GetString() == config.SupabaseUrl.TrimEnd('/') + "/auth/v1" &&
                Guid.TryParse(p.GetProperty("sub").GetString(), out var id) && id == user && p.GetProperty("aud").GetString() == "authenticated" &&
                p.GetProperty("role").GetString() == "authenticated" && p.GetProperty("exp").GetInt64() > time.GetUtcNow().ToUnixTimeSeconds() &&
                p.GetProperty("aal").GetString() is "aal1" or "aal2" &&
                p.GetProperty("amr").EnumerateArray().Any(a => a.TryGetProperty("method", out var m) && m.GetString() == "otp");
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException) { return false; }
    }
}
