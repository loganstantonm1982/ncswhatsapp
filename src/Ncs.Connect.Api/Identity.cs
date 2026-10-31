using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;

namespace Ncs.Connect.Api;

public sealed class SupabaseJwks(string issuer) : IConfigurationRetriever<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
    {
        var keys = new JsonWebKeySet(await retriever.GetDocumentAsync(address, cancel));
        var config = new OpenIdConnectConfiguration { Issuer = issuer };
        foreach (var key in keys.GetSigningKeys()) config.SigningKeys.Add(key);
        return config;
    }
}
public static class Identity
{
    public static Guid UserId(this ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue("sub"), out var id)
        ? id : throw new Ncs.Connect.Core.ConnectException("AUTH_REQUIRED", 401);
    public static string UserToken(this HttpContext context)
    {
        string header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) throw new Ncs.Connect.Core.ConnectException("AUTH_REQUIRED", 401);
        return header[7..];
    }
}
