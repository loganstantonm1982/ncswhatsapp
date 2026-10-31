using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Ncs.Connect.Core;

public static class OrderMoney
{
    public const long MaxMinor = 1_000_000_000_000;
    public static string[] Currencies => ["USD", "CNY", "VND", "EUR", "GBP", "JPY"];
    public static int Digits(string currency) => currency switch
    { "USD" or "CNY" or "EUR" or "GBP" => 2, "VND" or "JPY" => 0, _ => throw new ConnectException("ORDER_INPUT_INVALID", 400) };
    public static long Parse(string text, string currency)
    {
        int digits = Digits(currency); decimal scale = digits == 0 ? 1 : 100;
        if (text is null || text.Length > 40) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        string value = text.Trim(); int dot = value.IndexOf('.');
        // Decimal.TryParse may round beyond its own precision. Validate the
        // written fractional digits first, before accepting an exact minor unit.
        if (value.Any(c => !char.IsAsciiDigit(c) && c != '.') || value.Count(c => c == '.') > 1 ||
            (dot >= 0 && value[(dot + 1)..].TrimEnd('0').Length > digits) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal amount) ||
            amount <= 0 || amount > MaxMinor / scale) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        decimal exact = amount * scale;
        if (exact != decimal.Truncate(exact)) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        return checked((long)exact);
    }
    public static string Amount(long minor, string currency) => (minor / (Digits(currency) == 0 ? 1m : 100m)).ToString("F" + Digits(currency), CultureInfo.InvariantCulture);
    public static string Format(long minor, string currency) => currency + " " + Amount(minor, currency);
}
public sealed record OrderView(Guid Id, Guid CustomerId, string CustomerEmail, string OrderNumber, DateTimeOffset CreatedAt,
    string? CreatedByEmail, string PlanCode, int Days, long AmountMinor, string Currency, [property: JsonRequired] bool IsTest, string Note, string Status,
    DateTimeOffset? PaidAt, DateTimeOffset? FulfilledAt, string? FulfillmentCode, string? PaymentSource, string? PaymentReference,
    string? PaymentNote, string? PaidByEmail, DateTimeOffset? CancelledAt, string? CancelledByEmail, string? CancelNote, DateTimeOffset ServerTime);
public sealed record OrderPage(OrderView[] Items, Guid? NextCursor);
public sealed record OrderCommand(Guid ClientRequestId, Guid OrderId, string Kind, Guid? CustomerId, int? Days, string? PlanCode,
    long? AmountMinor, string? Currency, string Note, string? PaymentSource, string? PaymentReference, bool? IsTest)
{
    public override string ToString() => $"OrderCommand {{ ClientRequestId = {ClientRequestId:D}, OrderId = {OrderId:D}, Kind = {Kind}, Details = [REDACTED] }}";
}
public sealed record OrderCommandResult(bool Applied, bool Succeeded, string? Code, OrderView? Order);
public sealed record OrderCommandLookup(bool Found, OrderCommandResult? Result);
public sealed record OrderHistory(Guid RequestId, string? ActorEmail, DateTimeOffset CreatedAt, string Kind, string Note, bool Succeeded, bool Applied, string? Code);

public static class OrderInput
{
    public static string Source(string value)
    {
        string v = value.Trim().ToUpperInvariant();
        if (v.Length is < 1 or > 80 || !char.IsAsciiLetterOrDigit(v[0]) || v.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '.' or ':' or '/' or '-')))
            throw new ConnectException("ORDER_INPUT_INVALID", 400);
        return v;
    }
    public static string Reference(string value)
    {
        if (value.Length > 120) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        string v = value.Trim().Replace(" ", "").ToUpperInvariant();
        if (v.Length is < 1 or > 120 || v.Any(c => c is < '!' or > '~')) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        return v;
    }
    public static void Validate(OrderCommand value)
    {
        if (value.ClientRequestId == Guid.Empty || value.OrderId == Guid.Empty || string.IsNullOrWhiteSpace(value.Note) || value.Note.Length > 500 || value.Note != value.Note.Trim())
            throw new ConnectException("ORDER_INPUT_INVALID", 400);
        bool money = value.AmountMinor is >= 1 and <= OrderMoney.MaxMinor && value.Currency is not null && OrderMoney.Currencies.Contains(value.Currency, StringComparer.Ordinal);
        if (value.Kind == "create")
        {
            bool plan = value.PlanCode is { Length: >= 1 and <= 40 } p && char.IsAsciiLetterLower(p[0]) && p.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-');
            if (value.CustomerId is null || value.CustomerId == Guid.Empty || value.Days is not (>= 1 and <= 3650) || !plan || !money ||
                value.IsTest is null || value.PaymentSource is not null || value.PaymentReference is not null) throw new ConnectException("ORDER_INPUT_INVALID", 400);
            return;
        }
        if (value.CustomerId is not null || value.Days is not null || value.PlanCode is not null || value.IsTest is not null) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        if (value.Kind == "confirm_payment")
        {
            if (!money || value.PaymentSource is null || value.PaymentReference is null || value.PaymentSource.Length > 80) throw new ConnectException("ORDER_INPUT_INVALID", 400);
            _ = Source(value.PaymentSource); _ = Reference(value.PaymentReference); return;
        }
        if (value.Kind is not ("cancel" or "fulfill") || value.AmountMinor is not null || value.Currency is not null || value.PaymentSource is not null || value.PaymentReference is not null)
            throw new ConnectException("ORDER_INPUT_INVALID", 400);
    }
    internal static void Validate(OrderView value)
    {
        if (value.Id == Guid.Empty || value.CustomerId == Guid.Empty || value.CustomerEmail is null || value.OrderNumber != "NCS-" + value.Id.ToString("N").ToUpperInvariant() ||
            value.Days is < 1 or > 3650 || value.AmountMinor is < 1 or > OrderMoney.MaxMinor || value.Currency is null || !OrderMoney.Currencies.Contains(value.Currency, StringComparer.Ordinal) ||
            string.IsNullOrWhiteSpace(value.PlanCode) || string.IsNullOrWhiteSpace(value.Note) || value.CreatedAt == default || value.ServerTime == default ||
            value.Status is not ("pending" or "paid" or "cancelled") ||
            (value.Status == "paid") != (value.PaidAt is not null) || (value.Status == "cancelled") != (value.CancelledAt is not null) ||
            (value.FulfilledAt is not null && (value.Status != "paid" || value.FulfillmentCode is not null)))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
    internal static void Validate(OrderCommandResult value)
    {
        if (value.Succeeded)
        {
            if (value.Code is not null || value.Order is null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            Validate(value.Order);
        }
        else if (value.Applied || value.Order is not null || value.Code is not ("ORDER_COMMAND_CANCELLED" or "ORDER_ALREADY_EXISTS" or "ORDER_UNAVAILABLE" or
            "CUSTOMER_NOT_FOUND" or "ORDER_CANCELLED" or "ORDER_ALREADY_PAID" or "ORDER_NOT_PAID" or "PAYMENT_AMOUNT_MISMATCH" or "PAYMENT_REFERENCE_USED"))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
    public static void Match(OrderCommand command, OrderView order)
    {
        if (command.OrderId != order.Id || (command.Kind == "create" &&
            (command.CustomerId != order.CustomerId || command.Days != order.Days || command.PlanCode != order.PlanCode ||
             command.AmountMinor != order.AmountMinor || command.Currency != order.Currency || command.IsTest != order.IsTest || command.Note != order.Note)) ||
            (command.Kind == "confirm_payment" && (order.Status != "paid" || command.AmountMinor != order.AmountMinor || command.Currency != order.Currency ||
             order.PaymentSource != Source(command.PaymentSource!) || order.PaymentReference != Reference(command.PaymentReference!))) ||
            (command.Kind == "cancel" && order.Status != "cancelled") || (command.Kind == "fulfill" && order.Status != "paid"))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
}

public sealed class OrdersClient(HttpClient http, Uri server, SupabaseSession session)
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
    private void ValidateOwner(OrderView item)
    {
        OrderInput.Validate(item);
        if (item.CustomerId != session.User?.Id || item.CreatedByEmail is not null || item.PaymentSource is not null || item.PaymentReference is not null ||
            item.PaymentNote is not null || item.PaidByEmail is not null || item.CancelledByEmail is not null || item.CancelNote is not null)
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
    }
    private async Task<OrderPage> PageAsync(bool admin, Guid? customer, Guid? after, CancellationToken ct)
    {
        string path = admin ? "api/admin/orders?" + (customer is null ? "" : "customerId=" + customer.Value.ToString("D") + "&") : "api/orders?";
        if (after is not null) path += "after=" + after.Value.ToString("D");
        var value = await RequestAsync<OrderPage>(path, null, ct).ConfigureAwait(false);
        if (value.Items is null || value.Items.Length > 100 || value.Items.Any(i => i is null) || value.Items.Select(i => i.Id).Distinct().Count() != value.Items.Length ||
            (value.NextCursor is not null && (value.Items.Length == 0 || value.NextCursor != value.Items[^1].Id))) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        foreach (var item in value.Items)
        {
            if (admin) { OrderInput.Validate(item); if (customer is not null && item.CustomerId != customer) throw new ConnectException("SERVICE_UNAVAILABLE", 502); }
            else ValidateOwner(item);
        }
        return value;
    }
    public Task<OrderPage> AdminOrdersAsync(Guid? customer = null, Guid? after = null, CancellationToken ct = default) => PageAsync(true, customer, after, ct);
    public Task<OrderPage> MyOrdersAsync(Guid? after = null, CancellationToken ct = default) => PageAsync(false, null, after, ct);
    public async Task<OrderView> GetAsync(Guid id, bool admin, CancellationToken ct = default)
    {
        if (id == Guid.Empty) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        var value = await RequestAsync<OrderView>((admin ? "api/admin/orders/" : "api/orders/") + id.ToString("D"), null, ct).ConfigureAwait(false);
        if (value.Id != id) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        if (admin) OrderInput.Validate(value); else ValidateOwner(value); return value;
    }
    public async Task<OrderCommandResult> CommandAsync(OrderCommand value, bool cancelPending = false, CancellationToken ct = default)
    {
        OrderInput.Validate(value);
        var result = await RequestAsync<OrderCommandResult>("api/admin/orders/commands" + (cancelPending ? "/cancel-pending" : ""), value, ct).ConfigureAwait(false);
        OrderInput.Validate(result);
        if (result.Order is { } order) OrderInput.Match(value, order);
        return result;
    }
    public async Task<OrderCommandLookup> StatusAsync(Guid id, CancellationToken ct = default)
    {
        if (id == Guid.Empty) throw new ConnectException("ORDER_INPUT_INVALID", 400);
        var result = await RequestAsync<OrderCommandLookup>("api/admin/orders/commands/" + id.ToString("D"), null, ct).ConfigureAwait(false);
        if (result.Found)
        {
            if (result.Result is null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
            OrderInput.Validate(result.Result);
        }
        else if (result.Result is not null) throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        return result;
    }
    public Task<OrderHistory[]> HistoryAsync(Guid id, CancellationToken ct = default) => RequestAsync<OrderHistory[]>("api/admin/orders/" + id.ToString("D") + "/history", null, ct);
}
