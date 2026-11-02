using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;

namespace Ncs.Connect.Core;

public enum RegistrationStage { New, AwaitingCode, Verified, Uncertain, Blocked, Closed }
public sealed record RegistrationResult(bool EmailVerified, bool LocalSignOutConfirmed);

// This flow never exposes a session to the inbox and never grants a subscription or platform role.
public sealed class RegistrationClient : IDisposable
{
    private sealed record EmailProviders(bool? Email);
    private sealed record AuthSettings(EmailProviders? External, bool? DisableSignup, bool? MailerAutoconfirm);
    private sealed record ConfirmedUser(Guid Id, string Email, DateTimeOffset? EmailConfirmedAt);
    private sealed record VerificationSession(string AccessToken, string RefreshToken, int ExpiresIn, AuthUser User)
    {
        public override string ToString() => "Registration verification response; credentials redacted";
    }
    private readonly HttpClient _http;
    private readonly PublicConfiguration _configuration;
    private readonly Uri _origin;
    private readonly DesktopNetworkOptions _network;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _sync = new();
    private RegistrationStage _stage;
    private string _email = "";
    private DateTimeOffset _resendAt, _verifyAt;
    public RegistrationStage Stage { get { lock (_sync) return _stage; } }
    public string Email { get { lock (_sync) return _email; } }
    public DateTimeOffset ResendAt { get { lock (_sync) return _resendAt; } }
    public DateTimeOffset VerifyAt { get { lock (_sync) return _verifyAt; } }

    public RegistrationClient(HttpClient http, PublicConfiguration configuration,
        DesktopNetworkOptions? networkOptions = null, TimeProvider? timeProvider = null)
    {
        _http = http; _configuration = configuration; _origin = DesktopHttp.AuthOrigin(configuration);
        _network = (networkOptions ?? new()).Checked(); _clock = timeProvider ?? TimeProvider.System;
    }
    private void Require(RegistrationStage stage)
    {
        lock (_sync)
            if (_stage != stage) throw new ConnectException(_stage == RegistrationStage.Closed ? "REGISTRATION_CLOSED" : "REGISTRATION_RESTART");
    }
    private void SetStage(RegistrationStage stage)
    {
        lock (_sync) { if (_stage != RegistrationStage.Closed) _stage = stage; }
    }
    private void Cooldown(TimeSpan? requested = null)
    {
        lock (_sync)
        {
            if (_stage == RegistrationStage.Closed) return;
            var delay = requested is { } value && value > TimeSpan.FromSeconds(60) ? value : TimeSpan.FromSeconds(60);
            var now = _clock.GetUtcNow();
            var until = delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + delay;
            if (until > _resendAt) _resendAt = until;
        }
    }
    private HttpRequestMessage Request(HttpMethod method, string path, object? body = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, new Uri(_origin, "auth/v1/" + path));
        request.Headers.Add("apikey", _configuration.PublishableKey);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
        return request;
    }
    private Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body, CancellationToken ct, string? bearer = null) =>
        DesktopHttp.SendAsync(_http, () => Request(method, path, body, bearer), retry: false, _network, ct);

    private async Task CheckSettingsAsync(CancellationToken ct)
    {
        using var response = await Send(HttpMethod.Get, "settings", null, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new ConnectException("REGISTRATION_UNAVAILABLE", (int)response.StatusCode);
        var settings = await DesktopHttp.JsonAsync<AuthSettings>(response, "REGISTRATION_SETUP_REQUIRED", ct).ConfigureAwait(false);
        if (settings.External?.Email != true || settings.DisableSignup != false || settings.MailerAutoconfirm != false)
            throw new ConnectException("REGISTRATION_SETUP_REQUIRED");
    }
    public static void ValidatePasswords(string password, string confirmation)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length > 1024) throw new ConnectException("REGISTRATION_PASSWORD_INVALID");
        if (!string.Equals(password, confirmation, StringComparison.Ordinal)) throw new ConnectException("REGISTRATION_PASSWORD_MISMATCH");
    }
    private static string ValidateEmail(string email)
    {
        email = email.Trim();
        if (email.Length is < 3 or > 254 || email.Any(char.IsWhiteSpace) ||
            !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || !email.Contains('@'))
            throw new ConnectException("REGISTRATION_EMAIL_INVALID");
        return email;
    }
    // A request may create an unconfirmed account even when its response is lost. Do not replay it.
    public async Task CreateAsync(string email, string password, string confirmation, CancellationToken ct = default)
    {
        email = ValidateEmail(email); ValidatePasswords(password, confirmation);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            Require(RegistrationStage.New);
            if (ResendAt > _clock.GetUtcNow()) throw new ConnectException("REGISTRATION_TRY_LATER", 429);
            await CheckSettingsAsync(linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                Require(RegistrationStage.New); _email = email; _stage = RegistrationStage.AwaitingCode;
            }
            Cooldown();
            using var response = await Send(HttpMethod.Post, "signup", new { email, password }, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var error = await DesktopHttp.ErrorCodeAsync(response, linked.Token).ConfigureAwait(false);
                if (error is "weak_password" or "validation_failed" or "email_address_invalid") SetStage(RegistrationStage.New);
                if (error is "signup_disabled" or "email_provider_disabled") SetStage(RegistrationStage.Blocked);
                throw Failure(response, error);
            }
            var user = await DesktopHttp.JsonAsync<JsonElement>(response, "REGISTRATION_UNAVAILABLE", linked.Token).ConfigureAwait(false);
            if (user.ValueKind == JsonValueKind.Object &&
                (user.TryGetProperty("access_token", out _) || user.TryGetProperty("refresh_token", out _) ||
                (user.TryGetProperty("email_confirmed_at", out var confirmed) && confirmed.ValueKind != JsonValueKind.Null)))
            {
                SetStage(RegistrationStage.Blocked); throw new ConnectException("REGISTRATION_SETUP_REQUIRED");
            }
            if (user.ValueKind != JsonValueKind.Object || !user.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var guid) || guid == Guid.Empty ||
                !user.TryGetProperty("email", out var address) || address.ValueKind != JsonValueKind.String ||
                !string.Equals(address.GetString(), email, StringComparison.OrdinalIgnoreCase))
                throw new ConnectException("REGISTRATION_UNAVAILABLE", 502);
            linked.Token.ThrowIfCancellationRequested(); Require(RegistrationStage.AwaitingCode);
        }
        finally { _gate.Release(); }
    }
    private ConnectException Failure(HttpResponseMessage response, string? code)
    {
        if ((int)response.StatusCode == 429 || code is "over_email_send_rate_limit" or "over_request_rate_limit")
        { Cooldown(DesktopHttp.RetryAfter(response)); return new("REGISTRATION_TRY_LATER", 429); }
        return new(code switch
        {
            "weak_password" => "REGISTRATION_PASSWORD_INVALID",
            "email_address_invalid" or "validation_failed" => "REGISTRATION_EMAIL_INVALID",
            "signup_disabled" or "email_provider_disabled" => "REGISTRATION_SETUP_REQUIRED",
            "captcha_failed" => "REGISTRATION_CAPTCHA_REQUIRED",
            "email_address_not_authorized" or "email_address_not_allowed" => "REGISTRATION_EMAIL_UNAVAILABLE",
            _ => "REGISTRATION_UNAVAILABLE"
        }, (int)response.StatusCode);
    }
    public async Task ResendAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            Require(RegistrationStage.AwaitingCode);
            if (ResendAt > _clock.GetUtcNow()) throw new ConnectException("REGISTRATION_TRY_LATER", 429);
            Cooldown();
            using var response = await Send(HttpMethod.Post, "resend", new { type = "signup", email = Email }, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw Failure(response, await DesktopHttp.ErrorCodeAsync(response, linked.Token).ConfigureAwait(false));
            linked.Token.ThrowIfCancellationRequested(); Require(RegistrationStage.AwaitingCode);
        }
        finally { _gate.Release(); }
    }
    public async Task<RegistrationResult> VerifyAsync(string code, CancellationToken ct = default)
    {
        code = code.Trim();
        if (code.Length is < 6 or > 10 || code.Any(c => c is < '0' or > '9')) throw new ConnectException("REGISTRATION_CODE_INVALID");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
        await _gate.WaitAsync(linked.Token).ConfigureAwait(false);
        bool sent = false, rejected = false;
        try
        {
            Require(RegistrationStage.AwaitingCode);
            if (VerifyAt > _clock.GetUtcNow()) throw new ConnectException("REGISTRATION_TRY_LATER", 429);
            sent = true;
            // Signup verification intentionally cannot consume a password-recovery / magic-link OTP.
            using var response = await Send(HttpMethod.Post, "verify", new { type = "signup", email = Email, token = code }, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string? error = await DesktopHttp.ErrorCodeAsync(response, linked.Token).ConfigureAwait(false);
                if (error is "otp_expired" or "otp_disabled" or "validation_failed")
                { rejected = true; throw new ConnectException("REGISTRATION_CODE_INVALID", (int)response.StatusCode); }
                if ((int)response.StatusCode == 429)
                {
                    rejected = true; Cooldown(DesktopHttp.RetryAfter(response));
                    lock (_sync) _verifyAt = _resendAt;
                    throw new ConnectException("REGISTRATION_TRY_LATER", 429);
                }
                throw new ConnectException("REGISTRATION_VERIFY_UNKNOWN", (int)response.StatusCode);
            }
            var session = await DesktopHttp.JsonAsync<VerificationSession>(response, "REGISTRATION_VERIFY_UNKNOWN", linked.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(session.AccessToken) || string.IsNullOrWhiteSpace(session.RefreshToken) ||
                session.ExpiresIn is < 1 or > 604800 || session.User is null || session.User.Id == Guid.Empty ||
                !string.Equals(session.User.Email, Email, StringComparison.OrdinalIgnoreCase))
                throw new ConnectException("REGISTRATION_VERIFY_UNKNOWN", 502);
            using var userResponse = await Send(HttpMethod.Get, "user", null, linked.Token, session.AccessToken).ConfigureAwait(false);
            if (!userResponse.IsSuccessStatusCode) throw new ConnectException("REGISTRATION_VERIFY_UNKNOWN", (int)userResponse.StatusCode);
            var user = await DesktopHttp.JsonAsync<ConfirmedUser>(userResponse, "REGISTRATION_VERIFY_UNKNOWN", linked.Token).ConfigureAwait(false);
            if (user.Id != session.User.Id || !string.Equals(user.Email, Email, StringComparison.OrdinalIgnoreCase) || user.EmailConfirmedAt is null)
                throw new ConnectException("REGISTRATION_VERIFY_UNKNOWN", 502);
            bool signedOut = false;
            try
            {
                using var logout = await Send(HttpMethod.Post, "logout?scope=local", null, linked.Token, session.AccessToken).ConfigureAwait(false);
                signedOut = logout.IsSuccessStatusCode;
            }
            catch (ConnectException) { /* Confirmation succeeded; remote cleanup may be unavailable. */ }
            linked.Token.ThrowIfCancellationRequested(); Require(RegistrationStage.AwaitingCode);
            SetStage(RegistrationStage.Verified);
            return new(true, signedOut);
        }
        catch when (sent && !rejected)
        {
            SetStage(RegistrationStage.Uncertain); throw new ConnectException("REGISTRATION_VERIFY_UNKNOWN");
        }
        finally { _gate.Release(); }
    }
    public void Dispose()
    {
        lock (_sync)
        {
            if (_stage == RegistrationStage.Closed) return;
            _stage = RegistrationStage.Closed; _email = ""; _resendAt = default;
        }
        _lifetime.Cancel();
        // Pending operations own linked tokens. Do not dispose the gate / source underneath them.
    }
}
