using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Ncs.Connect.Core;

public sealed record AdminAccess(bool IsAdmin);
public sealed record AdminCustomer(Guid Id, string Email, DateTimeOffset? CreatedAt, SubscriptionView Subscription);
public sealed record AdminCustomerPage(AdminCustomer[] Items, Guid? NextCursor);
public sealed record AdminSubscriptionChange(Guid CustomerId, Guid ClientRequestId, string Kind,
    int? Days, string? PlanCode, bool? Suspended, string Note);
public sealed record AdminChangeResult(bool Applied, bool Succeeded, string? Code, SubscriptionView? Subscription);
public sealed record AdminChangeLookup(bool Found, Guid? CustomerId, AdminChangeResult? Result);
public sealed record AdminHistory(Guid RequestId, Guid? ActorId, string? ActorEmail, DateTimeOffset CreatedAt,
    string Action, int? Days, string? PlanCode, string Note, bool Succeeded, string? Code,
    DateTimeOffset? ExpiresBefore, DateTimeOffset? ExpiresAfter);

public static class AdminInput
{
    public static void Validate(AdminSubscriptionChange? value)
    {
        if (value is null || value.CustomerId == Guid.Empty || value.ClientRequestId == Guid.Empty || string.IsNullOrWhiteSpace(value.Note) ||
            value.Note.Length > 500 || value.Note != value.Note.Trim()) throw new ConnectException("CUSTOMER_INPUT_INVALID");
        bool plan = value.PlanCode is { Length: >= 1 and <= 40 } code && char.IsAsciiLetterLower(code[0]) &&
            code.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-');
        if (value.Kind == "grant" && value.Days is >= 1 and <= 3650 && plan && value.Suspended is null) return;
        if (value.Kind == "set_suspended" && value.Suspended is not null && value.Days is null && value.PlanCode is null) return;
        throw new ConnectException("CUSTOMER_INPUT_INVALID");
    }

    internal static void Validate(SubscriptionView s)
    {
        bool active = s.Status == "active";
        if (s.Status is not ("active" or "expired" or "suspended" or "not_started") || s.ServerTime == default ||
            s.CanSend != active || s.CanConnect != active ||
            (active && (s.ExpiresAt is null || s.ExpiresAt <= s.ServerTime || string.IsNullOrWhiteSpace(s.PlanCode))))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
    internal static void Validate(AdminChangeResult r)
    {
        if (r.Succeeded)
        {
            if (r.Subscription is null || r.Code is not null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            Validate(r.Subscription);
        }
        else if (r.Applied || r.Code is not ("ADMIN_CHANGE_CANCELLED" or "SUBSCRIPTION_REQUIRED" or "SUBSCRIPTION_SUSPENDED" or
            "SUBSCRIPTION_INPUT_INVALID" or "CUSTOMER_NOT_FOUND" or "IDEMPOTENCY_MISMATCH"))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
}

public sealed class AdministrationClient(HttpClient http, Uri server, SupabaseSession session)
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
            string code = await DesktopHttp.ErrorCodeAsync(response, ct).ConfigureAwait(false) ??
                (response.StatusCode == HttpStatusCode.Unauthorized ? "AUTH_REQUIRED" :
                    response.StatusCode == HttpStatusCode.Forbidden ? "ADMIN_REQUIRED" : "SERVICE_UNAVAILABLE");
            throw new ConnectException(code, (int)response.StatusCode);
        }
        return await DesktopHttp.JsonAsync<T>(response, "SERVICE_UNAVAILABLE", ct).ConfigureAwait(false);
    }

    public Task<AdminAccess> AccessAsync(CancellationToken ct = default) => RequestAsync<AdminAccess>("api/admin/access", null, ct);
    public async Task<AdminCustomerPage> CustomersAsync(string search = "", Guid? after = null, CancellationToken ct = default)
    {
        if (search.Length > 200) throw new ConnectException("CUSTOMER_INPUT_INVALID");
        var page = await RequestAsync<AdminCustomerPage>("api/admin/customers?search=" + Uri.EscapeDataString(search) +
            (after is null ? "" : "&after=" + after.Value.ToString("D")), null, ct).ConfigureAwait(false);
        if (page.Items is null || page.Items.Length > 100 || page.Items.Any(c => c.Id == Guid.Empty || c.Subscription is null || c.Email is null) ||
            page.Items.Select(x => x.Id).Distinct().Count() != page.Items.Length ||
            (page.NextCursor is not null && (page.Items.Length == 0 || page.NextCursor != page.Items[^1].Id)))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        foreach (var item in page.Items) AdminInput.Validate(item.Subscription);
        return page;
    }
    public async Task<AdminCustomer> CustomerAsync(Guid id, CancellationToken ct = default)
    {
        var item = await RequestAsync<AdminCustomer>("api/admin/customers/" + id.ToString("D"), null, ct).ConfigureAwait(false);
        if (item.Id != id || item.Subscription is null || item.Email is null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        AdminInput.Validate(item.Subscription); return item;
    }
    public Task<AdminHistory[]> HistoryAsync(Guid id, CancellationToken ct = default) =>
        RequestAsync<AdminHistory[]>("api/admin/customers/" + id.ToString("D") + "/history", null, ct);
    public async Task<AdminChangeResult> ChangeAsync(AdminSubscriptionChange change, bool cancel = false, CancellationToken ct = default)
    {
        AdminInput.Validate(change);
        var result = await RequestAsync<AdminChangeResult>("api/admin/subscription-changes" + (cancel ? "/cancel" : ""), change, ct).ConfigureAwait(false);
        AdminInput.Validate(result); return result;
    }
    public async Task<AdminChangeLookup> ChangeStatusAsync(Guid id, CancellationToken ct = default)
    {
        var result = await RequestAsync<AdminChangeLookup>("api/admin/subscription-changes/" + id.ToString("D"), null, ct).ConfigureAwait(false);
        if (result.Found)
        {
            if (result.CustomerId is null || result.CustomerId == Guid.Empty || result.Result is null)
                throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            AdminInput.Validate(result.Result);
        }
        else if (result.CustomerId is not null || result.Result is not null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        return result;
    }
}
