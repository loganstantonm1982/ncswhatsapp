using System.Net;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

int passed = 0, failed = 0;
var results = new List<object>();
async Task Test(string name, Func<Task> work)
{
    try { await work(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; results.Add(new { name, passed = false, error = ex.Message }); Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
static void Check(bool value) { if (!value) throw new Exception("Assertion failed"); }
async Task<(SubscriptionClient Client, Backend Backend, HttpClient Http)> Create(string scenario)
{
    var backend = new Backend(scenario);
    var http = new HttpClient(backend);
    var session = new SupabaseSession(http, new PublicConfiguration("Fixture", "https://auth.example.invalid", "sb_publishable_fixture"));
    await session.SignInAsync("fixture@example.invalid", "fixture-password", default);
    return (new SubscriptionClient(http, new Uri("https://api.example.invalid/"), session), backend, http);
}
foreach (string state in new[] { "active", "expired", "suspended", "not_started" })
    await Test("Server-reported " + state + " subscription is displayed without local-clock inference", async () =>
    {
        var (client, backend, http) = await Create(state); using (http)
        {
            var value = await client.GetAsync(); Check(value.Status == state && value.CanSend == (state == "active"));
            Check(backend.Reads == 1 && backend.Mutations == 0 && backend.AuthHeaderChecked);
        }
    });
foreach (string scenario in new[] { "missing-status", "unknown-status", "inconsistent-permission", "invalid-expiry", "bad-json" })
    await Test("Malformed subscription data fails closed: " + scenario, async () =>
    {
        var (client, _, http) = await Create(scenario); using (http)
        {
            try { await client.GetAsync(); } catch (ConnectException ex) { Check(ex.Code == "SERVICE_UNAVAILABLE"); return; }
            throw new Exception("Invalid subscription was accepted");
        }
    });
await Test("An unauthenticated response requires sign-in and is not retried", async () =>
{
    var (client, backend, http) = await Create("unauthorized"); using (http)
    {
        try { await client.GetAsync(); } catch (ConnectException ex) { Check(ex.Code == "AUTH_REQUIRED" && backend.Reads == 1); return; }
        throw new Exception("HTTP 401 was accepted");
    }
});
await Test("A cancelled request stops without a subscription request", async () =>
{
    var (client, backend, http) = await Create("active"); using (http)
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { await client.GetAsync(cancelled.Token); } catch (OperationCanceledException) { Check(backend.Reads == 0); return; }
        throw new Exception("Cancellation was ignored");
    }
});
string reportRoot = args.Length == 0 ? "." : args[0];
string folder = Path.Combine(reportRoot, "validation", "subscriptions-20261030"); Directory.CreateDirectory(folder);
await File.WriteAllTextAsync(Path.Combine(folder, "client-tests.json"), JsonSerializer.Serialize(new { passed, failed,
    scope = "Real .NET console with controlled HTTP; no hosted Supabase, Meta or Windows UI", results }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"TOTAL {passed} passed; {failed} failed"); return failed == 0 ? 0 : 1;

sealed class Backend(string scenario) : HttpMessageHandler
{
    public int Reads, Mutations; public bool AuthHeaderChecked;
    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value, Wire.Json), Encoding.UTF8, "application/json") };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var uri = request.RequestUri!;
        if (uri.Host == "auth.example.invalid" && uri.AbsolutePath == "/auth/v1/token")
            return Task.FromResult(Json(new { access_token = "fixture-access", refresh_token = "fixture-refresh", expires_in = 3600,
                user = new { id = "11111111-1111-1111-1111-111111111111", email = "fixture@example.invalid" } }));
        if (uri.AbsoluteUri != "https://api.example.invalid/api/subscription" || request.Method != HttpMethod.Get)
        { Mutations++; throw new Exception("Unexpected request"); }
        Reads++; AuthHeaderChecked = request.Headers.Authorization?.ToString() == "Bearer fixture-access";
        if (!AuthHeaderChecked) throw new Exception("Bearer authorization was omitted");
        if (scenario == "unauthorized") return Task.FromResult(Json(new { code = "AUTH_REQUIRED" }, HttpStatusCode.Unauthorized));
        if (scenario == "missing-status") return Task.FromResult(Json(new { server_time = "2026-10-30T00:00:00Z" }));
        if (scenario == "bad-json") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") });
        string status = scenario == "unknown-status" ? "fake-paid" :
            scenario is "inconsistent-permission" or "invalid-expiry" ? "active" : scenario;
        bool active = status == "active";
        return Task.FromResult(Json(new { status, plan_code = status == "not_started" ? null : "development",
            expires_at = status == "not_started" ? null : scenario == "invalid-expiry" || status == "expired" ? "2026-10-01T00:00:00Z" : "2026-11-30T00:00:00Z",
            server_time = "2026-10-30T00:00:00Z", can_send = scenario == "inconsistent-permission" ? false : active, can_connect = active }));
    }
}
