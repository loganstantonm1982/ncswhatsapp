using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

int passed=0,failed=0;var results=new List<object>();
async Task Test(string name,Func<Task> work)
{
    try{await work();passed++;results.Add(new{name,passed=true});Console.WriteLine("PASS "+name);}
    catch(Exception ex){failed++;results.Add(new{name,passed=false,error=ex.Message});Console.WriteLine("FAIL "+name+": "+ex.Message);}
}
static void Check(bool value){if(!value)throw new Exception("Assertion failed");}
static async Task Reject(Func<Task> work,string code)
{
    try{await work();}catch(ConnectException e){Check(e.Code==code);return;}
    throw new Exception("An operation that should fail succeeded");
}
var actor=Guid.Parse("11111111-1111-1111-1111-111111111111");
var customer=Guid.Parse("22222222-2222-2222-2222-222222222222");
var change=new AdminSubscriptionChange(customer,Guid.NewGuid(),"grant",30,"development",null,"Fixture order reference");
async Task<(AdministrationClient Client,Backend Backend,HttpClient Http)> Create(string scenario="ok")
{
    var backend=new Backend(scenario);var http=new HttpClient(backend);
    var session=new SupabaseSession(http,new PublicConfiguration("fixture","https://auth.example.invalid","sb_publishable_fixture"));
    await session.SignInAsync("admin@example.invalid","fixture-password",default);
    return(new AdministrationClient(http,new Uri("https://api.example.invalid/"),session),backend,http);
}
await Test("Valid grant, suspend and resume input passes without inventing a new request ID",()=>
{
    AdminInput.Validate(change);AdminInput.Validate(change with{Kind="set_suspended",Days=null,PlanCode=null,Suspended=true});
    AdminInput.Validate(change with{Kind="set_suspended",Days=null,PlanCode=null,Suspended=false});return Task.CompletedTask;
});
await Test("Invalid IDs, days, plan and blank or oversized reasons are rejected",async()=>
{
    foreach(var invalid in new[]{change with{CustomerId=Guid.Empty},change with{ClientRequestId=Guid.Empty},change with{Days=0},
        change with{Days=3651},change with{PlanCode="UPPER CASE"},change with{PlanCode="1plan"},change with{Note=" "},
        change with{Note=new string('x',501)},change with{Note=" untrimmed"},change with{Kind="arbitrary"},change with{Suspended=true}})
        await Reject(()=>{AdminInput.Validate(invalid);return Task.CompletedTask;},"CUSTOMER_INPUT_INVALID");
});
await Test("Ordinary customer admin-access response remains false",async()=>
{
    var(c,b,h)=await Create("not-admin");using(h){Check(!(await c.AccessAsync()).IsAdmin);Check(b.Reads==1);}
});
await Test("Customer search encodes literal separators and uses only the NCS bearer token",async()=>
{
    var(c,b,h)=await Create();using(h){await c.CustomersAsync("buyer+%_&",customer);Check(b.LastUri!.Query.Contains("buyer%2B%25_%26"));
        Check(b.LastUri.Query.Contains(customer.ToString("D"))&&b.AuthChecked&&!b.ApiKeySeen);}
});
await Test("Malformed customer cursors and missing subscription state fail closed",async()=>
{
    foreach(string mode in new[]{"wrong-cursor","bad-subscription","missing-items"})
    {var(c,_,h)=await Create(mode);using(h)await Reject(()=>c.CustomersAsync(),"SERVICE_UNAVAILABLE");}
});
await Test("A grant sends the explicit target and request ID once without an editable actor ID",async()=>
{
    var(c,b,h)=await Create();using(h){var r=await c.ChangeAsync(change);Check(r.Succeeded&&r.Applied&&b.Writes==1);
        using var doc=JsonDocument.Parse(b.Bodies[0]);Check(doc.RootElement.GetProperty("client_request_id").GetGuid()==change.ClientRequestId);
        Check(doc.RootElement.GetProperty("customer_id").GetGuid()==customer&&!doc.RootElement.TryGetProperty("actor_id",out _));}
});
await Test("A timed-out administrative POST is attempted once; manual retry keeps the same payload",async()=>
{
    var(c,b,h)=await Create("timeout-once");using(h){await Reject(()=>c.ChangeAsync(change),"NETWORK");Check(b.Writes==1);
        var r=await c.ChangeAsync(change);Check(r.Succeeded&&!r.Applied&&b.Writes==2&&b.Bodies[0]==b.Bodies[1]);}
});
await Test("Recorded command lookup resolves a result without a mutation",async()=>
{
    var(c,b,h)=await Create();using(h){var r=await c.ChangeStatusAsync(change.ClientRequestId);Check(r.Found&&r.CustomerId==customer&&r.Result!.Succeeded&&b.Writes==0);}
});
await Test("An inconsistent command lookup is rejected",async()=>
{
    var(c,_,h)=await Create("bad-lookup");using(h)await Reject(()=>c.ChangeStatusAsync(change.ClientRequestId),"SERVICE_UNAVAILABLE");
});
await Test("Cancellation uses the original payload and returns the durable cancellation result",async()=>
{
    var(c,b,h)=await Create();using(h){var r=await c.ChangeAsync(change,true);Check(!r.Succeeded&&r.Code=="ADMIN_CHANGE_CANCELLED"&&b.LastUri!.AbsolutePath.EndsWith("/cancel"));
        using var doc=JsonDocument.Parse(b.Bodies[0]);Check(doc.RootElement.GetProperty("client_request_id").GetGuid()==change.ClientRequestId);}
});
await Test("Permission denial is shown immediately without retrying the mutation",async()=>
{
    var(c,b,h)=await Create("denied");using(h){await Reject(()=>c.ChangeAsync(change),"ADMIN_REQUIRED");Check(b.Writes==1);}
});
await Test("Caller cancellation prevents any administrative mutation",async()=>
{
    var(c,b,h)=await Create();using(h){using var stop=new CancellationTokenSource();stop.Cancel();
        try{await c.ChangeAsync(change,false,stop.Token);}catch(OperationCanceledException){Check(b.Writes==0);return;}throw new Exception("Cancellation ignored");}
});
await Test("A recorded business rejection is a terminal result rather than an automatic retry",async()=>
{
    var(c,b,h)=await Create("rejected");using(h){var r=await c.ChangeAsync(change);Check(!r.Succeeded&&r.Code=="SUBSCRIPTION_SUSPENDED"&&b.Writes==1);}
});
await Test("Contradictory successful and rejected responses fail closed",async()=>
{
    foreach(string mode in new[]{"bad-result","bad-failure"}){var(c,_,h)=await Create(mode);using(h)await Reject(()=>c.ChangeAsync(change),"SERVICE_UNAVAILABLE");}
});

string temporary=Path.Combine(Path.GetTempPath(),"ncs-admin-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temporary);
using var protection=new TestProtection();var server=new Uri("https://api.example.invalid/");
AdminPendingJournal Store(string folder="normal",Guid? who=null,Uri? url=null)=>new(Path.Combine(temporary,folder),url??server,who??actor,protection);
try
{
    await Test("Encrypted pending operation survives a new journal instance",()=>
    {
        Store().Save(change);Check(Store().Load()==change);string file=Directory.GetFiles(Path.Combine(temporary,"normal"),"*.bin").Single();
        string bytes=Encoding.UTF8.GetString(File.ReadAllBytes(file));Check(!bytes.Contains(change.Note)&&!bytes.Contains(change.CustomerId.ToString("D")));return Task.CompletedTask;
    });
    await Test("Saving the same immutable operation is idempotent",()=>{Store().Save(change);Check(Store().Load()==change);return Task.CompletedTask;});
    await Test("Another operation cannot overwrite an unresolved operation",async()=>
    {await Reject(()=>{Store().Save(change with{ClientRequestId=Guid.NewGuid()});return Task.CompletedTask;},"ADMIN_CHANGE_PENDING");Check(Store().Load()==change);});
    await Test("Clear requires the exact outstanding request ID",async()=>
    {await Reject(()=>{Store().Clear(Guid.NewGuid());return Task.CompletedTask;},"ADMIN_CHANGE_PENDING");Check(Store().Load()==change);Store().Clear(change.ClientRequestId);Check(Store().Load() is null);});
    await Test("A changed encrypted ciphertext fails closed without replacing the record",async()=>
    {
        Store("corrupt").Save(change);string file=Directory.GetFiles(Path.Combine(temporary,"corrupt"),"*.bin").Single();var bytes=File.ReadAllBytes(file);bytes[^1]^=1;File.WriteAllBytes(file,bytes);
        await Reject(()=>{_ =Store("corrupt").Load();return Task.CompletedTask;},"ADMIN_JOURNAL_UNAVAILABLE");
        await Reject(()=>{Store("corrupt").Save(change);return Task.CompletedTask;},"ADMIN_JOURNAL_UNAVAILABLE");
        Check(File.ReadAllBytes(file).SequenceEqual(bytes));
    });
    await Test("Actor and server partition pending operations",()=>
    {Store("partition").Save(change);Check(Store("partition",customer).Load() is null);Check(Store("partition",url:new Uri("https://other.example.invalid/")).Load() is null);return Task.CompletedTask;});
    await Test("Copying ciphertext into a different account partition is rejected by its envelope",async()=>
    {
        Store("source").Save(change);var destination=Store("destination",customer);destination.Save(change);string source=Directory.GetFiles(Path.Combine(temporary,"source"),"*.bin").Single();
        string target=Directory.GetFiles(Path.Combine(temporary,"destination"),"*.bin").Single();File.Copy(source,target,true);
        await Reject(()=>{_ =destination.Load();return Task.CompletedTask;},"ADMIN_JOURNAL_UNAVAILABLE");
    });
    await Test("A second process-style file lock blocks writes before changing the record",async()=>
    {
        Store("locked").Save(change);string file=Directory.GetFiles(Path.Combine(temporary,"locked"),"*.lock").Single();
        using var held=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        await Reject(()=>{Store("locked").Clear(change.ClientRequestId);return Task.CompletedTask;},"ADMIN_JOURNAL_UNAVAILABLE");
    });
}
finally{Directory.Delete(temporary,true);}
string root=args.Length==0?".":args[0];string report=Path.Combine(root,"validation","platform-admin-20261030");Directory.CreateDirectory(report);
await File.WriteAllTextAsync(Path.Combine(report,"client-journal-tests.json"),JsonSerializer.Serialize(new{passed,failed,
    scope="Actual .NET with controlled HTTP, real AES-GCM test protector and filesystem; DPAPI source compiled but Windows DPAPI runtime and WPF UI are not verified",results},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"TOTAL {passed} passed; {failed} failed");return failed==0?0:1;

sealed class Backend(string scenario):HttpMessageHandler
{
    public int Reads,Writes;public bool AuthChecked,ApiKeySeen;public Uri? LastUri;public List<string>Bodies=[];
    private static readonly Guid Customer=Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly SubscriptionView Active=new("active","development",DateTimeOffset.Parse("2099-11-30T00:00:00Z"),DateTimeOffset.Parse("2026-10-30T00:00:00Z"),true,true);
    private static HttpResponseMessage Json(object value,HttpStatusCode code=HttpStatusCode.OK)=>new(code){Content=new StringContent(JsonSerializer.Serialize(value,Wire.Json),Encoding.UTF8,"application/json")};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var uri=request.RequestUri!;
        if(uri.Host=="auth.example.invalid"&&uri.AbsolutePath=="/auth/v1/token")return Json(new{access_token="fixture-access",refresh_token="fixture-refresh",expires_in=3600,user=new{id="11111111-1111-1111-1111-111111111111",email="admin@example.invalid"}});
        if(uri.Host!="api.example.invalid")throw new Exception("Unexpected destination");
        LastUri=uri;AuthChecked=request.Headers.Authorization?.ToString()=="Bearer fixture-access";ApiKeySeen=request.Headers.Contains("apikey");
        if(!AuthChecked)throw new Exception("Bearer token missing");
        if(request.Method==HttpMethod.Post)
        {
            Writes++;Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            if(scenario=="timeout-once"&&Writes==1)throw new OperationCanceledException();
            if(scenario=="denied")return Json(new{code="ADMIN_REQUIRED"},HttpStatusCode.Forbidden);
            if(uri.AbsolutePath.EndsWith("/cancel"))return Json(new AdminChangeResult(false,false,"ADMIN_CHANGE_CANCELLED",null));
            if(scenario=="rejected")return Json(new AdminChangeResult(false,false,"SUBSCRIPTION_SUSPENDED",null));
            if(scenario=="bad-result")return Json(new AdminChangeResult(true,true,null,null));
            if(scenario=="bad-failure")return Json(new AdminChangeResult(true,false,"SUBSCRIPTION_SUSPENDED",null));
            return Json(new AdminChangeResult(scenario!="timeout-once",true,null,Active));
        }
        Reads++;
        if(uri.AbsolutePath.EndsWith("/access"))return Json(new AdminAccess(scenario!="not-admin"));
        if(uri.AbsolutePath.Contains("/subscription-changes/"))return Json(scenario=="bad-lookup"?new AdminChangeLookup(true,null,null):new AdminChangeLookup(true,Customer,new(false,true,null,Active)));
        if(uri.AbsolutePath=="/api/admin/customers")
        {
            if(scenario=="missing-items")return Json(new{next_cursor=(Guid?)null});
            var sub=scenario=="bad-subscription"?Active with{CanSend=false}:Active;
            return Json(new AdminCustomerPage([new(Customer,"buyer@example.invalid",null,sub)],scenario=="wrong-cursor"?Guid.NewGuid():null));
        }
        throw new Exception("Unexpected route");
    }
}

sealed class TestProtection: IAdminJournalProtection,IDisposable
{
    private readonly byte[] _key=RandomNumberGenerator.GetBytes(32);
    public byte[] Protect(byte[] data)
    {var output=new byte[28+data.Length];RandomNumberGenerator.Fill(output.AsSpan(0,12));using var aes=new AesGcm(_key,16);aes.Encrypt(output.AsSpan(0,12),data,output.AsSpan(28),output.AsSpan(12,16));return output;}
    public byte[] Unprotect(byte[] data)
    {if(data.Length<28)throw new CryptographicException();var output=new byte[data.Length-28];using var aes=new AesGcm(_key,16);aes.Decrypt(data.AsSpan(0,12),data.AsSpan(28),data.AsSpan(12,16),output);return output;}
    public void Dispose()=>CryptographicOperations.ZeroMemory(_key);
}
