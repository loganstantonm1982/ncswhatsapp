using Microsoft.Extensions.Caching.Memory;
using Ncs.Connect.Core;

namespace Ncs.Connect.Api;
public sealed record AppCipher(string AppId,string SecretCipher,string VerifyCipher);
public sealed record AppSecrets(string Secret,string VerifyToken)
{public override string ToString()=>"App credentials redacted";}
public sealed class WebhookSecrets(Database db,TokenVault vault,IMemoryCache cache)
{
    public void Invalidate(string appId)=>cache.Remove("app:"+appId);
    public Task<AppSecrets?> GetAsync(string appId,CancellationToken ct)=>cache.GetOrCreateAsync("app:"+appId,async entry=>
    {
        entry.AbsoluteExpirationRelativeToNow=TimeSpan.FromMinutes(2);entry.Size=1;
        var rows=await db.ServiceRpcAsync<AppCipher[]>("ncs_get_app_secrets",new{p_app=appId},ct);
        return rows.Length==0?null:new AppSecrets(vault.DecryptApp(appId,"secret",rows[0].SecretCipher),vault.DecryptApp(appId,"verify",rows[0].VerifyCipher));
    });
}
