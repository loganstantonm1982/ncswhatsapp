using System.Text.Json;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Ncs.Connect.Api;
using Ncs.Connect.Core;

var builder = WebApplication.CreateBuilder(args);
string Required(string key) => string.IsNullOrWhiteSpace(builder.Configuration[key])
    ? throw new InvalidOperationException("Missing server setting: " + key) : builder.Configuration[key]!.Trim();
string supabaseUrl = Required("Supabase:Url").TrimEnd('/');
if (!Uri.TryCreate(supabaseUrl, UriKind.Absolute, out var authUrl) || authUrl.Scheme != "https" || authUrl.UserInfo.Length > 0 || authUrl.Query.Length > 0)
    throw new InvalidOperationException("Supabase:Url must be a public HTTPS project URL.");
var dbSettings = new DatabaseSettings(supabaseUrl, Required("Supabase:PublishableKey"), Required("Supabase:SecretKey"));
if (!dbSettings.PublishableKey.StartsWith("sb_publishable_",StringComparison.Ordinal) || !dbSettings.SecretKey.StartsWith("sb_secret_",StringComparison.Ordinal))
    throw new InvalidOperationException("Use Supabase publishable and server secret keys in their respective settings.");
string publicBase=Required("Public:BaseUrl").TrimEnd('/');
if(!Uri.TryCreate(publicBase,UriKind.Absolute,out var publicUrl)||publicUrl.Scheme!="https"||publicUrl.UserInfo.Length>0||publicUrl.Query.Length>0||publicUrl.Fragment.Length>0)
    throw new InvalidOperationException("Public:BaseUrl must be the external HTTPS API address.");
var vault = new TokenVault(Required("ConnectionSecrets:KeyBase64"));
builder.Services.AddSingleton(vault);
builder.Services.AddSingleton(dbSettings);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
builder.Services.AddHttpClient("database", h => h.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddSingleton(sp => new Database(sp.GetRequiredService<IHttpClientFactory>().CreateClient("database"), dbSettings));
builder.Services.AddHttpClient("meta", h => h.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp => new MetaGraphClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient("meta"),
    builder.Configuration["Meta:GraphVersion"] ?? "v24.0", "", ""));
builder.Services.AddMemoryCache(o=>o.SizeLimit=2000);
builder.Services.AddSingleton<WebhookSecrets>();
string issuer = supabaseUrl + "/auth/v1";
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = false; options.IncludeErrorDetails = false;
    options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(issuer + "/.well-known/jwks.json",
        new SupabaseJwks(issuer), new HttpDocumentRetriever { RequireHttps = true })
    { AutomaticRefreshInterval = TimeSpan.FromMinutes(5), RefreshInterval = TimeSpan.FromMinutes(1) };
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = issuer, ValidateAudience = true, ValidAudience = "authenticated",
        ValidateLifetime = true, ValidateIssuerSigningKey = true, RequireSignedTokens = true, RequireExpirationTime = true,
        ClockSkew = TimeSpan.FromSeconds(30), ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.RsaSha256]
    };
});
builder.Services.AddAuthorization(o => o.AddPolicy("user", p => p.RequireAuthenticatedUser().RequireClaim("role", "authenticated")
    .RequireAssertion(c => Guid.TryParse(c.User.FindFirst("sub")?.Value, out _))));
builder.Services.AddSignalR();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("user", context => RateLimitPartition.GetFixedWindowLimiter(context.User.FindFirst("sub")?.Value ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromSeconds(1), QueueLimit = 0 }));
});
if (!builder.Environment.IsDevelopment() || builder.Configuration.GetValue("Worker:Enabled",true))
    builder.Services.AddHostedService<InboxWorker>();
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 4 * 1024 * 1024);
var app = builder.Build();
app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (ConnectException e)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = e.Status;
        await context.Response.WriteAsJsonAsync(new { code = e.Code, trace_id = context.TraceIdentifier });
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
    catch (BadHttpRequestException e)
    {
        if(context.Response.HasStarted)throw;
        context.Response.StatusCode=e.StatusCode;
        await context.Response.WriteAsJsonAsync(new{code="REQUEST_INVALID",trace_id=context.TraceIdentifier});
    }
    catch (Exception e)
    {
        app.Logger.LogWarning("Request failed ({ErrorType}); reference {Reference}", e.GetType().Name, context.TraceIdentifier);
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 503;
        await context.Response.WriteAsJsonAsync(new { code = "SERVICE_UNAVAILABLE", trace_id = context.TraceIdentifier });
    }
});
app.UseAuthentication(); app.UseAuthorization(); app.UseRateLimiter();
app.MapGet("/health/live", () => Results.Ok(new { status = "up", version = "0.1.0" }));
app.MapGet("/api/config", () => new PublicConfiguration("NCS Connect", supabaseUrl, dbSettings.PublishableKey));
app.MapGet("/webhooks/whatsapp/{appId}", async (string appId,HttpRequest r,WebhookSecrets secrets,CancellationToken ct) =>
{
    if(!MessagingRules.IsGraphId(appId))return Results.NotFound();
    var appSecret=await secrets.GetAsync(appId,ct);
    if(appSecret is null)return Results.NotFound();
    return r.Query["hub.mode"]=="subscribe"&&r.Query["hub.verify_token"]==appSecret.VerifyToken&&!string.IsNullOrWhiteSpace(r.Query["hub.challenge"])
        ? Results.Text(r.Query["hub.challenge"].ToString(),"text/plain"):Results.Unauthorized();
});
app.MapPost("/webhooks/whatsapp/{appId}", async (string appId,HttpRequest request, Database db,WebhookSecrets secrets, CancellationToken ct) =>
{
    if(!MessagingRules.IsGraphId(appId))return Results.NotFound();
    var appSecret=await secrets.GetAsync(appId,ct);
    if(appSecret is null)return Results.NotFound();
    using var data = new MemoryStream(); await request.Body.CopyToAsync(data, ct);
    byte[] body = data.ToArray();
    if (!WebhookSignature.Verify(body, request.Headers["X-Hub-Signature-256"], appSecret.Secret)) return Results.Unauthorized();
    JsonDocument payload;
    try{payload=JsonDocument.Parse(body);}catch(JsonException){return Results.BadRequest(new{code="WEBHOOK_JSON_INVALID"});}
    using var ownedPayload=payload;
    await db.ServiceRpcAsync<bool>("ncs_save_webhook", new { p_app=appId,p_hash = WebhookSignature.Digest(body), p_payload = payload.RootElement }, ct);
    // Acknowledge only after a committed database receipt, never after an in-memory enqueue.
    return Results.Ok();
});
var api = app.MapGroup("/api").RequireAuthorization("user").RequireRateLimiting("user");
api.MapAdministration();
api.MapActivationKeys();
api.MapOrders();
api.MapGet("/subscription", (HttpContext c, Database db, CancellationToken ct) =>
    db.UserRpcAsync<SubscriptionView>("ncs_my_subscription", new { }, c.UserToken(), ct));
api.MapGet("/connections", (HttpContext c, Database db, Guid? after, CancellationToken ct) =>
    db.QueryAsync<ConnectionView>("ncs_connections?select=id,display_name,waba_id,phone_number_id,display_phone_number,verified_name,webhook_status,enabled&order=id.asc&limit=100" +
        (after is null ? "" : "&id=gt." + after.Value.ToString("D")), c.UserToken(), ct));
api.MapPost("/connections", async (ConnectRequest input, HttpContext c, Database db, IHttpClientFactory factory, TokenVault tokens,WebhookSecrets secrets, CancellationToken ct) =>
{
    await SubscriptionGate.RequireConnectionAsync(c, db, ct);
    if (string.IsNullOrWhiteSpace(input.DisplayName) || input.DisplayName.Length > 100 || !MessagingRules.IsGraphId(input.AppId) ||
        string.IsNullOrWhiteSpace(input.AppSecret)||input.AppSecret.Length<16||input.AppSecret.Length>256) throw new ConnectException("CONNECTION_INVALID");
    var meta=new MetaGraphClient(factory.CreateClient("meta"),builder.Configuration["Meta:GraphVersion"]??"v24.0",input.AppId,input.AppSecret);
    var probe = await meta.ProbeAsync(input, ct);
    var existing = await db.QueryAsync<ConnectionView>("ncs_connections?select=*&phone_number_id=eq." + probe.PhoneNumberId, c.UserToken(), ct);
    Guid id = existing.Length > 0 ? existing[0].Id : Guid.NewGuid();
    var result = await db.ServiceRpcAsync<ConnectionView>("ncs_register_connection", new { p_id = id, p_owner = c.User.UserId(),
        p_name = input.DisplayName.Trim(), p_waba = probe.WabaId, p_phone = probe.PhoneNumberId,
        p_display = probe.DisplayPhoneNumber, p_verified = probe.VerifiedName, p_app = probe.AppId,
        p_webhook = probe.WebhookStatus, p_cipher = tokens.Encrypt(id, input.AccessToken),
        p_app_cipher=tokens.EncryptApp(input.AppId,"secret",input.AppSecret),
        p_verify_cipher=tokens.EncryptApp(input.AppId,"verify",Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()) }, ct);
    secrets.Invalidate(input.AppId);
    return result;
});
api.MapGet("/connections/{id:guid}/webhook",async (Guid id,HttpContext c,Database db,WebhookSecrets secrets,CancellationToken ct)=>
{
    var rows=await db.QueryAsync<AppRoute>("ncs_connections?select=id,app_id&id=eq."+id.ToString("D"),c.UserToken(),ct);
    if(rows.Length==0)throw new ConnectException("CONNECTION_UNAVAILABLE",404);
    var value=await secrets.GetAsync(rows[0].AppId,ct)??throw new ConnectException("CONNECTION_UNAVAILABLE",404);
    return new WebhookConfiguration(publicBase+"/webhooks/whatsapp/"+rows[0].AppId,value.VerifyToken);
});
api.MapPost("/connections/{id:guid}/disconnect", (Guid id, HttpContext c, Database db, CancellationToken ct) =>
    db.UserRpcAsync<bool>("ncs_disconnect", new { p_connection_id = id }, c.UserToken(), ct));
api.MapGet("/conversations", (Guid connectionId, int? offset, HttpContext c, Database db, CancellationToken ct) =>
    db.QueryAsync<ConversationView>("ncs_conversations?select=*&connection_id=eq." + connectionId.ToString("D") +
        "&order=updated_at.desc,id.desc&limit=50&offset=" + Math.Clamp(offset ?? 0, 0, int.MaxValue), c.UserToken(), ct));
api.MapGet("/conversations/{id:guid}/messages", (Guid id, long? before, long? after, HttpContext c, Database db, CancellationToken ct) =>
    db.QueryAsync<MessageView>("ncs_messages?select=id,seq,conversation_id,direction,kind,content,state,created_at,platform_id,error_code&conversation_id=eq." + id.ToString("D") +
        "&limit=100&order=seq." + (after is null ? "desc" : "asc") +
        (before is null ? "" : "&seq=lt." + Math.Max(0, before.Value)) + (after is null ? "" : "&seq=gt." + Math.Max(0, after.Value)), c.UserToken(), ct));
api.MapPost("/messages", async (QueueTextRequest input, HttpContext c, Database db, IHubContext<InboxHub> hub, CancellationToken ct) =>
{
    MessagingRules.ValidateText(input.Content);
    if (input.ClientRequestId == Guid.Empty) throw new ConnectException("IDEMPOTENCY_KEY_REQUIRED");
    var result = await db.UserRpcAsync<QueueReceipt>("ncs_queue_text", new { p_conversation = input.ConversationId,
        p_content = input.Content, p_request_id = input.ClientRequestId }, c.UserToken(), ct);
    await hub.Clients.Group("u:" + c.User.UserId().ToString("D")).SendAsync("changed", cancellationToken: ct);
    return result;
});
app.MapHub<InboxHub>("/inbox", o => o.CloseOnAuthenticationExpiration = true).RequireAuthorization("user");
app.Run();

namespace Ncs.Connect.Api
{
    public sealed record AppRoute(Guid Id,string AppId);
    public sealed class InboxHub : Hub
    {
        public override async Task OnConnectedAsync()
        { await Groups.AddToGroupAsync(Context.ConnectionId, "u:" + Context.User!.UserId().ToString("D")); await base.OnConnectedAsync(); }
    }
}
