using Ncs.Connect.Core;

namespace Ncs.Connect.Api;

internal static class ActivationKeyRoutes
{
    internal static void MapActivationKeys(this RouteGroupBuilder api)
    {
        api.MapGet("/admin/activation-keys", (Guid? after, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<ActivationKeyPage>("ncs_platform_activation_keys", new { p_after = after, p_limit = 50 }, c.UserToken(), ct));
        api.MapPost("/admin/activation-keys", (IssueActivationKey input, HttpContext c, Database db, CancellationToken ct) => Issue(input, false, c, db, ct));
        api.MapPost("/admin/activation-keys/check", (IssueActivationKey input, HttpContext c, Database db, CancellationToken ct) => Issue(input, true, c, db, ct));
        api.MapPost("/admin/activation-keys/revoke", (RevokeActivationKey input, HttpContext c, Database db, CancellationToken ct) =>
        {
            if (input.Id == Guid.Empty || string.IsNullOrWhiteSpace(input.Note) || input.Note.Length > 500 || input.Note != input.Note.Trim())
                throw new ConnectException("KEY_INPUT_INVALID", 400);
            return db.UserRpcAsync<KeyRevocationResult>("ncs_platform_revoke_activation_key", new { p_id = input.Id, p_note = input.Note }, c.UserToken(), ct);
        });
        api.MapPost("/activation-keys/redeem", (RedeemActivationKey input, HttpContext c, Database db, CancellationToken ct) => Redeem(input, false, c, db, ct));
        api.MapPost("/activation-keys/cancel", (RedeemActivationKey input, HttpContext c, Database db, CancellationToken ct) => Redeem(input, true, c, db, ct));
        api.MapGet("/activation-keys/redemptions/{id:guid}", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
            db.UserRpcAsync<KeyRedemptionLookup>("ncs_activation_key_redemption_status", new { p_request_id = id }, c.UserToken(), ct));
    }
    private static Task<KeyIssuanceResult> Issue(IssueActivationKey value, bool check, HttpContext c, Database db, CancellationToken ct)
    {
        ActivationKeyCode.Validate(value);
        return db.UserRpcAsync<KeyIssuanceResult>("ncs_platform_issue_activation_key", new
        {
            p_id = value.Id, p_key = ActivationKeyCode.Normalize(value.Key), p_days = value.Days, p_plan = value.PlanCode,
            p_claim_days = value.ClaimDays, p_restricted_owner = value.RestrictedCustomerId, p_note = value.Note, p_check = check
        }, c.UserToken(), ct);
    }
    private static Task<KeyRedemptionResult> Redeem(RedeemActivationKey value, bool cancel, HttpContext c, Database db, CancellationToken ct)
    {
        ActivationKeyCode.Validate(value);
        return db.UserRpcAsync<KeyRedemptionResult>("ncs_redeem_activation_key", new
        { p_request_id = value.ClientRequestId, p_key = ActivationKeyCode.Normalize(value.Key), p_cancel = cancel }, c.UserToken(), ct);
    }
}
