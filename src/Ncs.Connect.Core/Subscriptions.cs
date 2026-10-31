using System.Net;
using System.Net.Http.Headers;

namespace Ncs.Connect.Core;

/// <summary>Entitlements are evaluated by the database using server time.</summary>
public sealed record SubscriptionView(string Status, string? PlanCode,
    DateTimeOffset? ExpiresAt, DateTimeOffset ServerTime, bool CanConnect, bool CanSend);

public sealed class SubscriptionClient(HttpClient http, Uri server, SupabaseSession session)
{
    public async Task<SubscriptionView> GetAsync(CancellationToken ct = default)
    {
        string access = await session.AccessTokenAsync(ct).ConfigureAwait(false);
        using var response = await DesktopHttp.SendAsync(http, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(server, "api/subscription"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            return request;
        }, true, new DesktopNetworkOptions(), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ConnectException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? "AUTH_REQUIRED" : "SERVICE_UNAVAILABLE", (int)response.StatusCode);
        var value = await DesktopHttp.JsonAsync<SubscriptionView>(response, "SERVICE_UNAVAILABLE", ct).ConfigureAwait(false);
        bool active = value.Status == "active";
        if (value.Status is not ("not_started" or "active" or "expired" or "suspended") ||
            value.ServerTime == default || value.CanSend != active || value.CanConnect != active ||
            (active && (value.ExpiresAt is null || value.ExpiresAt <= value.ServerTime || string.IsNullOrWhiteSpace(value.PlanCode))) ||
            ((value.Status is "expired" or "suspended") && value.ExpiresAt is null))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        return value;
    }
}
