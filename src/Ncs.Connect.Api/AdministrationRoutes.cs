using Ncs.Connect.Core;

namespace Ncs.Connect.Api;

internal static class AdministrationRoutes
{
    internal static void MapAdministration(this RouteGroupBuilder api)
    {
        // Every RPC uses the operator's validated user JWT, never a caller-supplied
        // actor ID, editable metadata, or the server's service key.
        api.MapGet("/admin/access", (HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<AdminAccess>("ncs_platform_access", new { }, c.UserToken(), ct));
        api.MapGet("/admin/customers", (string? search, Guid? after, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<AdminCustomerPage>("ncs_platform_customers", new { p_search = search ?? "", p_after = after, p_limit = 50 }, c.UserToken(), ct));
        api.MapGet("/admin/customers/{id:guid}", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<AdminCustomer>("ncs_platform_customer", new { p_owner = id }, c.UserToken(), ct));
        api.MapGet("/admin/customers/{id:guid}/history", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<AdminHistory[]>("ncs_platform_customer_history", new { p_owner = id, p_limit = 50 }, c.UserToken(), ct));
        api.MapGet("/admin/subscription-changes/{id:guid}", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<AdminChangeLookup>("ncs_platform_change_status", new { p_request_id = id }, c.UserToken(), ct));
        api.MapPost("/admin/subscription-changes", (AdminSubscriptionChange input, HttpContext c, Database db, CancellationToken ct) =>
            ChangeAsync(input, false, c, db, ct));
        api.MapPost("/admin/subscription-changes/cancel", (AdminSubscriptionChange input, HttpContext c, Database db, CancellationToken ct) =>
            ChangeAsync(input, true, c, db, ct));
    }

    private static Task<AdminChangeResult> ChangeAsync(AdminSubscriptionChange input, bool cancel, HttpContext c, Database db, CancellationToken ct)
    {
        AdminInput.Validate(input);
        return db.UserRpcAsync<AdminChangeResult>("ncs_platform_change_subscription", new
        {
            p_owner = input.CustomerId, p_request_id = input.ClientRequestId, p_kind = input.Kind, p_days = input.Days,
            p_plan = input.PlanCode, p_suspended = input.Suspended, p_note = input.Note, p_cancel = cancel
        }, c.UserToken(), ct);
    }
}
