using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace Ncs.Connect.Core;

public sealed record ActivationKeyView(Guid Id, string Suffix, string PlanCode, int Days, int ClaimDays,
    Guid? RestrictedCustomerId, string? RestrictedEmail, string Note, Guid CreatedBy, string? CreatedByEmail,
    DateTimeOffset CreatedAt, DateTimeOffset ClaimExpiresAt, string Status, Guid? RedeemedBy, string? RedeemedByEmail,
    DateTimeOffset? RedeemedAt, string? RevokedByEmail, DateTimeOffset? RevokedAt, string? RevokeNote, DateTimeOffset ServerTime);
public sealed record ActivationKeyPage(ActivationKeyView[] Items, Guid? NextCursor);
public sealed record IssueActivationKey(Guid Id, string Key, int Days, string PlanCode, int ClaimDays,
    Guid? RestrictedCustomerId, string Note)
{
    public override string ToString() => $"IssueActivationKey {{ Id = {Id:D}, Credentials = [REDACTED] }}";
}
public sealed record KeyIssuanceResult(bool Found, bool Applied, ActivationKeyView? Key);
public sealed record RevokeActivationKey(Guid Id, string Note);
public sealed record KeyRevocationResult(bool Applied, ActivationKeyView Key);
public sealed record RedeemActivationKey(Guid ClientRequestId, string Key)
{
    public override string ToString() => $"RedeemActivationKey {{ ClientRequestId = {ClientRequestId:D}, Credentials = [REDACTED] }}";
}
public sealed record KeyRedemptionResult(bool Applied, bool Succeeded, string? Code, SubscriptionView? Subscription);
public sealed record KeyRedemptionLookup(bool Found, KeyRedemptionResult? Result);

public static class ActivationKeyCode
{
    public static string Generate()
    {
        string hex = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return "NCSC-" + string.Join('-', Enumerable.Range(0, 8).Select(i => hex.Substring(i * 8, 8)));
    }
    public static string Normalize(string? value)
    {
        if (value is null || value.Length > 200) throw new ConnectException("KEY_INPUT_INVALID", 400);
        string canonical = new(value.Where(c => c is not ('-' or ' ' or '\t' or '\r' or '\n')).Select(char.ToUpperInvariant).ToArray());
        if (canonical.Length != 68 || !canonical.StartsWith("NCSC", StringComparison.Ordinal) ||
            canonical.AsSpan(4).ContainsAnyExcept("0123456789ABCDEF")) throw new ConnectException("KEY_INPUT_INVALID", 400);
        return canonical;
    }
    public static void Validate(IssueActivationKey value)
    {
        _ = Normalize(value.Key);
        if (value.Id == Guid.Empty || value.Days is < 1 or > 3650 || value.ClaimDays is < 1 or > 3650 ||
            value.RestrictedCustomerId == Guid.Empty || value.Note is null || value.Note.Length is < 1 or > 500 || value.Note != value.Note.Trim() ||
            value.PlanCode is not { Length: >= 1 and <= 40 } plan || !char.IsAsciiLetterLower(plan[0]) ||
            !plan.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-'))
            throw new ConnectException("KEY_INPUT_INVALID", 400);
    }
    public static void Validate(RedeemActivationKey value)
    {
        _ = Normalize(value.Key);
        if (value.ClientRequestId == Guid.Empty) throw new ConnectException("KEY_INPUT_INVALID", 400);
    }
    internal static void Validate(ActivationKeyView value)
    {
        if (value.Id == Guid.Empty || value.CreatedBy == Guid.Empty || value.Suffix is not { Length: 8 } ||
            value.Suffix.Any(c => !char.IsAsciiHexDigitUpper(c)) || value.Days is < 1 or > 3650 || value.ClaimDays is < 1 or > 3650 ||
            value.CreatedAt == default || value.ClaimExpiresAt <= value.CreatedAt || value.ServerTime == default ||
            value.Status is not ("available" or "expired" or "redeemed" or "revoked") ||
            (value.Status == "redeemed" && (value.RedeemedBy is null || value.RedeemedAt is null)) ||
            (value.Status == "revoked" && value.RevokedAt is null)) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
    internal static void Validate(KeyRedemptionResult result)
    {
        if (result.Succeeded)
        {
            if (result.Code is not null || result.Subscription is null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            AdminInput.Validate(result.Subscription);
        }
        else if (result.Applied || result.Subscription is not null || result.Code is not
            ("KEY_UNAVAILABLE" or "KEY_REQUEST_CANCELLED" or "SUBSCRIPTION_SUSPENDED" or "IDEMPOTENCY_MISMATCH" or "CUSTOMER_NOT_FOUND"))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
}

public sealed class ActivationKeyClient(HttpClient http, Uri server, SupabaseSession session)
{
    private async Task<T> RequestAsync<T>(string path, object? body, CancellationToken ct)
    {
        string access = await session.AccessTokenAsync(ct).ConfigureAwait(false);
        using var response = await DesktopHttp.SendAsync(http, () =>
        {
            var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(server, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
            return request;
        }, body is null, new DesktopNetworkOptions(), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string? code = await DesktopHttp.ErrorCodeAsync(response, ct).ConfigureAwait(false);
            if (code is null || code.Length > 80 || !code.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_'))
                code = response.StatusCode == HttpStatusCode.Unauthorized ? "AUTH_REQUIRED" : "SERVICE_UNAVAILABLE";
            throw new ConnectException(code, (int)response.StatusCode);
        }
        return await DesktopHttp.JsonAsync<T>(response, "SERVICE_UNAVAILABLE", ct).ConfigureAwait(false);
    }
    public async Task<KeyIssuanceResult> IssueAsync(IssueActivationKey input, bool checkOnly = false, CancellationToken ct = default)
    {
        ActivationKeyCode.Validate(input);
        var result = await RequestAsync<KeyIssuanceResult>("api/admin/activation-keys" + (checkOnly ? "/check" : ""), input, ct).ConfigureAwait(false);
        if (!result.Found)
        {
            if (!checkOnly || result.Applied || result.Key is not null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            return result;
        }
        if (result.Key is not { } key || (checkOnly && result.Applied)) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        ActivationKeyCode.Validate(key);
        if (key.Id != input.Id || key.Days != input.Days || key.ClaimDays != input.ClaimDays || key.PlanCode != input.PlanCode ||
            key.RestrictedCustomerId != input.RestrictedCustomerId || key.Note != input.Note || key.CreatedBy != session.User?.Id ||
            key.Suffix != ActivationKeyCode.Normalize(input.Key)[^8..]) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        return result;
    }
    public async Task<ActivationKeyPage> ListAsync(Guid? after = null, CancellationToken ct = default)
    {
        var result = await RequestAsync<ActivationKeyPage>("api/admin/activation-keys" + (after is null ? "" : "?after=" + after.Value.ToString("D")), null, ct).ConfigureAwait(false);
        if (result.Items is null || result.Items.Length > 100 || result.Items.Select(k => k.Id).Distinct().Count() != result.Items.Length ||
            (result.NextCursor is not null && (result.Items.Length == 0 || result.NextCursor != result.Items[^1].Id)))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        foreach (var item in result.Items) ActivationKeyCode.Validate(item);
        return result;
    }
    public async Task<KeyRevocationResult> RevokeAsync(RevokeActivationKey input, CancellationToken ct = default)
    {
        if (input.Id == Guid.Empty || string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 500 || input.Note != input.Note.Trim())
            throw new ConnectException("KEY_INPUT_INVALID", 400);
        var result = await RequestAsync<KeyRevocationResult>("api/admin/activation-keys/revoke", input, ct).ConfigureAwait(false);
        if (result.Key is null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        ActivationKeyCode.Validate(result.Key);
        if (result.Key.Id != input.Id || result.Key.Status != "revoked") throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        return result;
    }
    public async Task<KeyRedemptionResult> RedeemAsync(RedeemActivationKey input, bool cancel = false, CancellationToken ct = default)
    {
        ActivationKeyCode.Validate(input);
        var result = await RequestAsync<KeyRedemptionResult>("api/activation-keys/" + (cancel ? "cancel" : "redeem"), input, ct).ConfigureAwait(false);
        ActivationKeyCode.Validate(result); return result;
    }
    public async Task<KeyRedemptionLookup> RedemptionStatusAsync(Guid requestId, CancellationToken ct = default)
    {
        if (requestId == Guid.Empty) throw new ConnectException("KEY_INPUT_INVALID", 400);
        var result = await RequestAsync<KeyRedemptionLookup>("api/activation-keys/redemptions/" + requestId.ToString("D"), null, ct).ConfigureAwait(false);
        if (result.Found)
        {
            if (result.Result is null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            ActivationKeyCode.Validate(result.Result);
        }
        else if (result.Result is not null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        return result;
    }
}
