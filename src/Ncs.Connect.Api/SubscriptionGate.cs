using Ncs.Connect.Core;

namespace Ncs.Connect.Api;

internal static class SubscriptionGate
{
    internal static async Task RequireConnectionAsync(HttpContext context, Database database, CancellationToken ct)
    {
        var subscription = await database.UserRpcAsync<SubscriptionView>("ncs_my_subscription", new { }, context.UserToken(), ct);
        if (subscription.Status == "active" && subscription.CanConnect && subscription.ExpiresAt > subscription.ServerTime) return;
        string code = subscription.Status switch
        {
            "not_started" => "SUBSCRIPTION_REQUIRED",
            "expired" => "SUBSCRIPTION_EXPIRED",
            "suspended" => "SUBSCRIPTION_SUSPENDED",
            _ => "DATA_SERVICE_UNAVAILABLE"
        };
        throw new ConnectException(code, code == "DATA_SERVICE_UNAVAILABLE" ? 503 : 403);
    }
}
