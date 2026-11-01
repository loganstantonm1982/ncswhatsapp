using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ncs.Connect.Core;

public sealed record MfaFactor(Guid Id, string FactorType, string Status, string? FriendlyName);
public sealed record MfaStatus(MfaFactor[] Factors, bool IsAal2)
{
    public bool HasVerifiedFactor => Factors.Any(f => f.Status == "verified");
}
public sealed record TotpEnrollment(Guid Id, string Secret)
{
    public override string ToString() => "TOTP enrollment; setup secret redacted";
}
public sealed record TotpChallenge(Guid Id, Guid FactorId, DateTimeOffset ExpiresAt);

public interface IMfaSession
{
    Task<MfaStatus> MfaStatusAsync(CancellationToken ct = default);
    Task<TotpEnrollment> EnrollTotpAsync(CancellationToken ct = default);
    Task<TotpChallenge> ChallengeTotpAsync(Guid factor, CancellationToken ct = default);
    Task VerifyTotpAsync(TotpChallenge challenge, string code, CancellationToken ct = default);
    Task RemoveUnverifiedTotpAsync(Guid factor, CancellationToken ct = default);
}

public sealed partial class SupabaseSession : IMfaSession
{
    private sealed record MfaUser(Guid Id, MfaFactor[]? Factors);
    private sealed record TotpDetails(string Secret);
    private sealed record EnrollmentResponse(Guid Id, string Type, TotpDetails? Totp);
    private sealed record ChallengeResponse(Guid Id, string Type, long ExpiresAt);
    private sealed record UnenrollResponse(Guid Id);

    // This hint controls the desktop prompt only. The API validates the signed JWT;
    // SQL independently enforces its AAL claim for every administrative RPC.
    private static bool HasAal2(string token, Guid user)
    {
        try
        {
            if (token.Length > 32768) return false;
            var parts = token.Split('.');
            if (parts.Length != 3) return false;
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            return root.TryGetProperty("aal", out var aal) && aal.ValueKind == JsonValueKind.String && aal.GetString() == "aal2" &&
                root.TryGetProperty("sub", out var sub) && sub.ValueKind == JsonValueKind.String &&
                Guid.TryParse(sub.GetString(), out var id) && id == user;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { return false; }
    }

    private async Task<T> MfaLockedAsync<T>(Func<SessionState, long, Task<T>> work, CancellationToken ct)
    {
        long generation = Generation;
        Guid expectedUser = User?.Id ?? throw new ConnectException("AUTH_REQUIRED", 401);
        await AccessTokenAsync(ct).ConfigureAwait(false); // Outside the same semaphore: no recursive wait.
        await _refresh.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckGeneration(generation);
            var state = Volatile.Read(ref _state) ?? throw new ConnectException("AUTH_REQUIRED", 401);
            if (state.User.Id != expectedUser) throw new ConnectException("AUTH_REQUIRED", 401);
            T result = await work(state, generation).ConfigureAwait(false);
            CheckGeneration(generation);
            ct.ThrowIfCancellationRequested();
            return result;
        }
        finally { _refresh.Release(); }
    }

    private async Task<T> MfaRequestAsync<T>(SessionState state, string path, HttpMethod method, object? body, CancellationToken ct)
    {
        using var response = await DesktopHttp.SendAsync(http, () =>
        {
            var request = new HttpRequestMessage(method, new Uri(_auth, "auth/v1/" + path));
            request.Headers.Add("apikey", configuration.PublishableKey);
            request.Headers.Authorization = new("Bearer", state.Access);
            if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
            return request;
        }, retry: method == HttpMethod.Get, _network, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string? upstream = await DesktopHttp.ErrorCodeAsync(response, ct).ConfigureAwait(false);
            string code = (int)response.StatusCode == 429 ? "MFA_TRY_LATER" : upstream switch
            {
                "mfa_totp_enroll_not_enabled" or "mfa_totp_verify_not_enabled" => "MFA_DISABLED",
                "mfa_verification_failed" or "mfa_verification_rejected" => "MFA_CODE_INVALID",
                "mfa_challenge_expired" or "mfa_verification_attempts_exceeded" => "MFA_CHALLENGE_EXPIRED",
                "insufficient_aal" => "ADMIN_MFA_REQUIRED",
                "mfa_factor_not_found" => "MFA_FACTOR_UNAVAILABLE",
                "mfa_factor_name_conflict" => "MFA_SETUP_PENDING",
                _ => response.StatusCode == HttpStatusCode.Unauthorized ? "AUTH_REQUIRED" : "MFA_UNAVAILABLE"
            };
            // Never surface provider text, tokens, setup secrets or OTP values.
            throw new ConnectException(code, (int)response.StatusCode);
        }
        return await DesktopHttp.JsonAsync<T>(response, "MFA_UNAVAILABLE", ct).ConfigureAwait(false);
    }

    public Task<MfaStatus> MfaStatusAsync(CancellationToken ct = default) => MfaLockedAsync(async (state, _) =>
    {
        var user = await MfaRequestAsync<MfaUser>(state, "user", HttpMethod.Get, null, ct).ConfigureAwait(false);
        var factors = user.Factors ?? [];
        if (user.Id != state.User.Id || factors.Any(f => f is null || f.Id == Guid.Empty || string.IsNullOrWhiteSpace(f.FactorType) ||
            f.Status is not ("verified" or "unverified")) || factors.Select(f => f.Id).Distinct().Count() != factors.Length)
            throw new ConnectException("MFA_UNAVAILABLE", 502);
        return new MfaStatus(factors, HasAal2(state.Access, user.Id));
    }, ct);

    public Task<TotpEnrollment> EnrollTotpAsync(CancellationToken ct = default) => MfaLockedAsync(async (state, _) =>
    {
        var result = await MfaRequestAsync<EnrollmentResponse>(state, "factors", HttpMethod.Post,
            new { factor_type = "totp", friendly_name = "NCS Connect", issuer = "NCS Connect" }, ct).ConfigureAwait(false);
        string? secret = result.Totp?.Secret;
        if (result.Id == Guid.Empty || result.Type != "totp" || secret is not { Length: >= 16 and <= 256 } ||
            secret.Any(c => !(c is >= 'A' and <= 'Z' or >= '2' and <= '7' or '=')))
            throw new ConnectException("MFA_UNAVAILABLE", 502);
        return new TotpEnrollment(result.Id, secret);
    }, ct);

    public Task<TotpChallenge> ChallengeTotpAsync(Guid factor, CancellationToken ct = default)
    {
        if (factor == Guid.Empty) throw new ConnectException("MFA_FACTOR_UNAVAILABLE");
        return MfaLockedAsync(async (state, _) =>
        {
            var result = await MfaRequestAsync<ChallengeResponse>(state, "factors/" + factor.ToString("D") + "/challenge",
                HttpMethod.Post, new { }, ct).ConfigureAwait(false);
            if (result.Id == Guid.Empty || result.Type != "totp" || result.ExpiresAt <= _time.GetUtcNow().ToUnixTimeSeconds() ||
                result.ExpiresAt > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) throw new ConnectException("MFA_UNAVAILABLE", 502);
            return new TotpChallenge(result.Id, factor, DateTimeOffset.FromUnixTimeSeconds(result.ExpiresAt));
        }, ct);
    }

    public Task VerifyTotpAsync(TotpChallenge challenge, string code, CancellationToken ct = default)
    {
        if (code is not { Length: 6 } || code.Any(c => !char.IsAsciiDigit(c))) throw new ConnectException("MFA_CODE_INVALID");
        if (challenge is null || challenge.Id == Guid.Empty || challenge.FactorId == Guid.Empty || challenge.ExpiresAt <= _time.GetUtcNow())
            throw new ConnectException("MFA_CHALLENGE_EXPIRED");
        return MfaLockedAsync(async (state, generation) =>
        {
            var result = await MfaRequestAsync<AuthResponse>(state, "factors/" + challenge.FactorId.ToString("D") + "/verify",
                HttpMethod.Post, new { challenge_id = challenge.Id, code }, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(result.AccessToken) || string.IsNullOrWhiteSpace(result.RefreshToken) ||
                result.User is null || result.User.Id != state.User.Id || string.IsNullOrWhiteSpace(result.User.Email) ||
                result.ExpiresIn <= 0 || result.ExpiresIn > 604800 || !HasAal2(result.AccessToken, state.User.Id))
                throw new ConnectException("MFA_UNAVAILABLE", 502);
            ct.ThrowIfCancellationRequested();
            lock (_stateLock)
            {
                if (_generation != generation) throw new ConnectException("AUTH_REQUIRED", 401);
                Volatile.Write(ref _state, new(result.AccessToken, result.RefreshToken,
                    _time.GetUtcNow().AddSeconds(result.ExpiresIn), result.User));
                _failure = null;
            }
            return true;
        }, ct);
    }

    // Only abandoned, unverified setup entries can be removed by this client.
    // Verified-factor removal/recovery requires a separate, explicitly designed flow.
    public Task RemoveUnverifiedTotpAsync(Guid factor, CancellationToken ct = default)
    {
        if (factor == Guid.Empty) throw new ConnectException("MFA_FACTOR_UNAVAILABLE");
        return MfaLockedAsync(async (state, _) =>
        {
            var user = await MfaRequestAsync<MfaUser>(state, "user", HttpMethod.Get, null, ct).ConfigureAwait(false);
            if (user.Id != state.User.Id || user.Factors is null || user.Factors.Any(f => f is null) ||
                user.Factors.Count(f => f.Id == factor) != 1 ||
                user.Factors.Single(f => f.Id == factor) is not { FactorType: "totp", Status: "unverified" })
                throw new ConnectException("MFA_FACTOR_UNAVAILABLE");
            var result = await MfaRequestAsync<UnenrollResponse>(state, "factors/" + factor.ToString("D"), HttpMethod.Delete, null, ct).ConfigureAwait(false);
            if (result.Id != factor) throw new ConnectException("MFA_UNAVAILABLE", 502);
            return true;
        }, ct);
    }
}
