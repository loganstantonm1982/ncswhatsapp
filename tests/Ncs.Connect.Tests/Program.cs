using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

var results=new List<object>();int passed=0,failed=0;
void Check(bool ok,string reason="Assertion failed"){if(!ok)throw new Exception(reason);}
async Task Case(string name,Func<Task> test)
{try{await test();passed++;results.Add(new{name,passed=true});Console.WriteLine("PASS "+name);}catch(Exception e){failed++;results.Add(new{name,passed=false,error=e.Message});Console.WriteLine("FAIL "+name+": "+e.Message);}}
Task Sync(Action test){test();return Task.CompletedTask;}
async Task Reject(string code,Func<Task> test)
{try{await test();}catch(ConnectException e){Check(e.Code==code);return;}throw new Exception("Expected rejection "+code);}
HttpResponseMessage Json(string body,HttpStatusCode status=HttpStatusCode.OK)=>new(status){Content=new StringContent(body,Encoding.UTF8,"application/json")};
string key=Convert.ToBase64String(Enumerable.Range(1,32).Select(x=>(byte)x).ToArray());
byte[] bytes=Encoding.UTF8.GetBytes("{\"entry\":[]}");
string secret="unit-test-app-secret-not-a-live-credential";
string signature="sha256="+Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),bytes)).ToLowerInvariant();
await Case("Webhook accepts only the signature for exact raw bytes",()=>Sync(()=>
{Check(WebhookSignature.Verify(bytes,signature,secret));Check(!WebhookSignature.Verify(Encoding.UTF8.GetBytes("{ \"entry\":[]}"),signature,secret));Check(!WebhookSignature.Verify(bytes,signature,secret+"x"));}));
await Case("Malformed and missing signatures are rejected",()=>Sync(()=>
{foreach(var s in new string?[]{null,"", "sha256=",new string('x',71),"sha256="+new string('z',64)})Check(!WebhookSignature.Verify(bytes,s,secret));Check(!WebhookSignature.Verify(bytes,signature,""));}));
await Case("Vault uses a fresh nonce and channel-bound authenticated encryption",()=>Sync(()=>
{var vault=new TokenVault(key);Guid a=Guid.NewGuid(),b=Guid.NewGuid();string first=vault.Encrypt(a,"test-token");Check(vault.Decrypt(a,first)=="test-token");Check(first!=vault.Encrypt(a,"test-token"));bool denied=false;try{vault.Decrypt(b,first);}catch(CryptographicException){denied=true;}Check(denied);}));
await Case("Vault rejects ciphertext modification",()=>Sync(()=>
{var v=new TokenVault(key);Guid id=Guid.NewGuid();string e=v.Encrypt(id,"test-token");byte[] encoded=Convert.FromBase64String(e[3..]);encoded[^1]^=1;bool denied=false;try{v.Decrypt(id,"v1."+Convert.ToBase64String(encoded));}catch(CryptographicException){denied=true;}Check(denied);}));
await Case("App secrets cannot be decrypted under a different app or purpose",()=>Sync(()=>
{
 var v=new TokenVault(key);string cipher=v.EncryptApp("12345","secret","test-app-secret");Check(v.DecryptApp("12345","secret",cipher)=="test-app-secret");
 foreach(var pair in new[]{("54321","secret"),("12345","verify")}){bool rejected=false;try{v.DecryptApp(pair.Item1,pair.Item2,cipher);}catch(CryptographicException){rejected=true;}Check(rejected);}
}));
await Case("Connection request string formatting does not disclose credentials",()=>Sync(()=>
{var input=new ConnectRequest("Demo","11111","22222","fake-access-token","33333","fake-app-secret");string rendered=input.ToString();Check(!rendered.Contains("fake-access-token")&&!rendered.Contains("fake-app-secret"));}));
await Case("Reply window is per incoming timestamp, exclusive at 24 hours",()=>Sync(()=>
{var now=DateTimeOffset.UtcNow;Check(!MessagingRules.CanReply(null,now));Check(MessagingRules.CanReply(now.AddHours(-23),now));Check(!MessagingRules.CanReply(now.AddHours(-24),now));Check(!MessagingRules.CanReply(now.AddMinutes(1),now));}));
await Case("Empty and oversized replies do not pass validation",async()=>
{await Reject("TEXT_INVALID",()=>Sync(()=>MessagingRules.ValidateText("  ")));await Reject("TEXT_INVALID",()=>Sync(()=>MessagingRules.ValidateText(new string('x',4097))));MessagingRules.ValidateText("你好 / hello");});
string payload="""
{"object":"whatsapp_business_account","entry":[{"id":"11111","changes":[{"field":"messages","value":{"metadata":{"phone_number_id":"22222"},"contacts":[{"wa_id":"90001","profile":{"name":"First"}},{"wa_id":"90002","profile":{"name":"Second"}}],"messages":[{"id":"wamid.a","from":"90002","timestamp":"1793080000","type":"text","text":{"body":"你好"}},{"id":"wamid.b","from":"90001","timestamp":"1793080001","type":"image"}],"statuses":[{"id":"wamid.out","status":"read","timestamp":"1793080002"}]}}]}]}
""";
await Case("Webhook preserves all messages and matches each contact identity",()=>Sync(()=>
{using var d=JsonDocument.Parse(payload);var b=WebhookReader.Parse(d.RootElement);Check(b.Messages.Count==2&&b.Statuses.Count==1);Check(b.Messages[0].RemoteName=="Second"&&b.Messages[0].Content=="你好");Check(b.Messages[1].Content=="[image]"&&b.Messages[1].Kind=="image");Check(b.Messages.All(m=>m.WabaId=="11111"&&m.PhoneNumberId=="22222"));}));
await Case("Unsupported webhook objects are not interpreted as messages",async()=>
{using var d=JsonDocument.Parse("{\"object\":\"other\"}");await Reject("WEBHOOK_OBJECT_INVALID",()=>Sync(()=>WebhookReader.Parse(d.RootElement)));});
await Case("Invalid webhook timestamps are rejected",async()=>
{using var d=JsonDocument.Parse(payload.Replace("1793080000","bad"));await Reject("WEBHOOK_TIMESTAMP_INVALID",()=>Sync(()=>WebhookReader.Parse(d.RootElement)));});
await Case("Graph validates token application, WABA phone membership and read-only subscription",async()=>
{
 int count=0;var handler=new FakeHandler(async r=>
 {
  count++;Check(r.Method==HttpMethod.Get,"Probe must not change subscriptions");
  if(r.RequestUri!.AbsolutePath.EndsWith("debug_token")){Check(r.Headers.Authorization?.Parameter=="12345|app-secret-test");return Json("{\"data\":{\"is_valid\":true,\"app_id\":\"12345\"}}");}
  Check(r.Headers.Authorization?.Parameter=="user-test-token");await Task.Yield();
  return r.RequestUri.AbsolutePath.EndsWith("phone_numbers")?Json("{\"data\":[{\"id\":\"33333\",\"display_phone_number\":\"+100000\",\"verified_name\":\"Test\"}]}"):
   Json("{\"data\":[{\"whatsapp_business_api_data\":{\"id\":\"12345\"}}]}");
 });
 var graph=new MetaGraphClient(new(handler),"v24.0","12345","app-secret-test");var p=await graph.ProbeAsync(new("Test","11111","33333","user-test-token"),default);
 Check(p.WebhookStatus=="confirmed"&&p.VerifiedName=="Test"&&count==3);
});
await Case("Graph rejects a token from another application",async()=>
{var g=new MetaGraphClient(new(new FakeHandler(_=>Task.FromResult(Json("{\"data\":{\"is_valid\":true,\"app_id\":\"99999\"}}")))),"v24.0","12345","test");await Reject("META_APP_MISMATCH",()=>g.ProbeAsync(new("Test","11111","33333","fake"),default));});
await Case("Graph does not follow an external pagination host",async()=>
{
 int calls=0;var g=new MetaGraphClient(new(new FakeHandler(r=>
 {calls++;return Task.FromResult(Json(r.RequestUri!.AbsolutePath.EndsWith("debug_token")?"{\"data\":{\"is_valid\":true,\"app_id\":\"12345\"}}":"{\"data\":[],\"paging\":{\"next\":\"https://attacker.invalid/private\"}}"));})),"v24.0","12345","test");
 await Reject("META_PAGINATION_INVALID",()=>g.ProbeAsync(new("Test","11111","33333","fake"),default));Check(calls==2);
});
async Task SendCase(HttpStatusCode status,string body,string state,string? expectedId=null)
{
 int calls=0;var g=new MetaGraphClient(new(new FakeHandler(async request=>
 {calls++;using var p=JsonDocument.Parse(await request.Content!.ReadAsStringAsync());Check(p.RootElement.GetProperty("text").GetProperty("body").GetString()=="hello");Check(request.Headers.Authorization?.Parameter=="fake-test-token");return Json(body,status);})),"v24.0","12345","test");
 var result=await g.SendTextAsync("33333","90001","hello","fake-test-token",default);Check(result.State==state&&result.PlatformId==expectedId);Check(calls==1,"A send must never be retried by this transport");
}
await Case("Accepted send keeps the platform message ID",()=>SendCase(HttpStatusCode.OK,"{\"messages\":[{\"id\":\"wamid.test\"}]}","accepted","wamid.test"));
await Case("Successful HTTP without a message ID is uncertain",()=>SendCase(HttpStatusCode.OK,"{}","uncertain"));
await Case("An empty message ID is uncertain",()=>SendCase(HttpStatusCode.OK,"{\"messages\":[{\"id\":\"\"}]}","uncertain"));
await Case("A server error is uncertain, not an automatic resend",()=>SendCase(HttpStatusCode.InternalServerError,"{\"error\":{\"code\":1}}","uncertain"));
await Case("Explicit Graph rejection is a failed send",()=>SendCase(HttpStatusCode.BadRequest,"{\"error\":{\"code\":131047}}","failed"));
await Case("Malformed send response is uncertain",()=>SendCase(HttpStatusCode.OK,"not-json","uncertain"));
await Case("A send timeout is uncertain and attempted once",async()=>
{int n=0;var g=new MetaGraphClient(new(new FakeHandler(_=>{n++;throw new TaskCanceledException();})),"v24.0","12345","test");var r=await g.SendTextAsync("33333","90001","hello","test",default);Check(r.State=="uncertain"&&n==1);});
await Case("Desktop denies plaintext remote endpoints and embedded passwords",async()=>
{foreach(string u in new[]{"http://public.example.com","https://user:pass@example.com","javascript:alert(1)"})await Reject("SERVER_URL_INVALID",()=>Sync(()=>InboxClient.ValidateServer(u)));Check(InboxClient.ValidateServer("http://127.0.0.1:5080").IsLoopback);Check(InboxClient.ValidateServer("https://api.example.com").Scheme=="https");});
await Case("Concurrent refresh requests perform a single refresh rotation",async()=>
{
 int refreshes=0;Guid authUser=Guid.NewGuid();var handler=new FakeHandler(async req=>
 {
  bool refresh=req.RequestUri!.Query.Contains("refresh_token");if(refresh){Interlocked.Increment(ref refreshes);await Task.Delay(20);}
  return Json(JsonSerializer.Serialize(new{access_token=refresh?"new-token":"old-token",refresh_token=refresh?"rotated":"first",expires_in=refresh?3600:0,user=new{id=authUser,email="test@example.invalid"}}));
 });
 var s=new SupabaseSession(new(handler),new("Test","https://auth.example.invalid","sb_publishable_test"));await s.SignInAsync("test","password",default);
 var tokens=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>s.AccessTokenAsync()));Check(tokens.All(t=>t=="new-token")&&refreshes==1);
});
await Case("A refresh cannot change the logged-in user and preserves the original session",async()=>
{
 Guid authUser=Guid.NewGuid(),otherUser=Guid.NewGuid();bool mismatch=true;int refreshes=0;
 using var http=new HttpClient(new FakeHandler(async req=>
 {
  bool refresh=req.RequestUri!.Query.Contains("refresh_token");
  if(refresh)
  {
   refreshes++;
   using var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync());
   Check(body.RootElement.GetProperty("refresh_token").GetString()=="first","An invalid identity response replaced the refresh token");
  }
  return Json(JsonSerializer.Serialize(new{access_token=refresh?"new-token":"old-token",refresh_token=refresh?"rotated":"first",expires_in=refresh?3600:0,
   user=new{id=refresh&&mismatch?otherUser:authUser,email="test@example.invalid"}}));
 }));
 var s=new SupabaseSession(http,new("Test","https://auth.example.invalid","sb_publishable_test"),
  new DesktopNetworkOptions{RefreshFailureCooldown=TimeSpan.Zero,RetryDelay=TimeSpan.Zero});
 await s.SignInAsync("test","password",default);
 await Reject("SERVICE_UNAVAILABLE",()=>s.AccessTokenAsync());
 Check(s.User?.Id==authUser,"Refresh changed the authenticated user");
 mismatch=false;
 Check(await s.AccessTokenAsync()=="new-token"&&refreshes==2&&s.User?.Id==authUser,"The original session did not recover");
});
await Case("Sign-out clears the local session even if remote sign-out fails",async()=>
{
 var h=new FakeHandler(r=>Task.FromResult(r.RequestUri!.AbsolutePath.EndsWith("logout")?Json("{}",HttpStatusCode.Unauthorized):
 Json("{\"access_token\":\"fake\",\"refresh_token\":\"fake-refresh\",\"expires_in\":3600,\"user\":{\"id\":\"11111111-1111-1111-1111-111111111111\",\"email\":\"test@example.invalid\"}}")));
 var s=new SupabaseSession(new(h),new("Test","https://auth.example.invalid","sb_publishable_test"));await s.SignInAsync("test","pass",default);await s.SignOutAsync();await Reject("AUTH_REQUIRED",()=>s.AccessTokenAsync());
});
await Case("Public server configuration never accepts a server secret key",async()=>
{using var client=new HttpClient(new FakeHandler(_=>Task.FromResult(Json("{\"product\":\"NCS\",\"supabase_url\":\"https://project.supabase.co\",\"publishable_key\":\"sb_secret_test\"}"))));await Reject("SERVER_CONFIG_INVALID",()=>InboxClient.ConfigurationAsync(client,new("https://api.example.invalid/"),default));});

string root=args.Length>0?Path.GetFullPath(args[0]):Directory.GetCurrentDirectory();Directory.CreateDirectory(Path.Combine(root,"validation"));
File.WriteAllText(Path.Combine(root,"validation","core-tests.json"),JsonSerializer.Serialize(new{passed,failed,scope="Real .NET code with deterministic fake HTTP; no live Meta/Supabase calls",results},Wire.Json));
Console.WriteLine($"TOTAL {passed} passed; {failed} failed");return failed==0?0:1;

sealed class FakeHandler(Func<HttpRequestMessage,Task<HttpResponseMessage>> handle):HttpMessageHandler
{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>handle(request);}
