using Ncs.Connect.Core;

namespace Ncs.Connect.Api;

internal static class OrderRoutes
{
    internal static void MapOrders(this RouteGroupBuilder api)
    {
        api.MapGet("/orders", (Guid? after, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<OrderPage>("ncs_my_orders", new { p_after = after, p_limit = 50 }, c.UserToken(), ct));
        api.MapGet("/orders/{id:guid}", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<OrderView>("ncs_my_order", new { p_id = id }, c.UserToken(), ct));
        api.MapGet("/admin/orders", (Guid? customerId, Guid? after, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<OrderPage>("ncs_platform_orders", new { p_customer = customerId, p_after = after, p_limit = 50 }, c.UserToken(), ct));
        api.MapGet("/admin/orders/{id:guid}", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<OrderView>("ncs_platform_order", new { p_id = id }, c.UserToken(), ct));
        api.MapGet("/admin/orders/{id:guid}/history", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<OrderHistory[]>("ncs_platform_order_history", new { p_id = id, p_limit = 50 }, c.UserToken(), ct));
        api.MapGet("/admin/orders/commands/{id:guid}", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<OrderCommandLookup>("ncs_platform_order_command_status", new { p_request_id = id }, c.UserToken(), ct));
        api.MapPost("/admin/orders/commands", (OrderCommand input, HttpContext c, Database db, CancellationToken ct) => Command(input, false, c, db, ct));
        api.MapPost("/admin/orders/commands/cancel-pending", (OrderCommand input, HttpContext c, Database db, CancellationToken ct) => Command(input, true, c, db, ct));
    }
    private static Task<OrderCommandResult> Command(OrderCommand value, bool cancel, HttpContext c, Database db, CancellationToken ct)
    {
        OrderInput.Validate(value);
        return db.UserRpcAsync<OrderCommandResult>("ncs_platform_order_command", new
        {
            p_request_id = value.ClientRequestId, p_order_id = value.OrderId, p_kind = value.Kind, p_customer = value.CustomerId,
            p_days = value.Days, p_plan = value.PlanCode, p_amount_minor = value.AmountMinor, p_currency = value.Currency, p_note = value.Note,
            p_source = value.PaymentSource is null ? null : OrderInput.Source(value.PaymentSource),
            p_reference = value.PaymentReference is null ? null : OrderInput.Reference(value.PaymentReference), p_test = value.IsTest, p_cancel = cancel
        }, c.UserToken(), ct);
    }
}
