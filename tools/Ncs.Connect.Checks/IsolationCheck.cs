using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ncs.Connect.Core;

namespace Ncs.Connect.Checks;

// Passwords, JWTs, email addresses, user IDs and response bodies never enter this report.
public sealed record ProbeResult(string Name, bool Passed, string Detail, int? HttpStatus = null);
public sealed class IsolationReport
{
    public string Scope { get; } = "Live read-isolation checks for the existing NCS Connect API and Supabase; no Meta calls or messaging";
    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
    public List<ProbeResult> Results { get; } = [];
    public int Passed => Results.Count(x => x.Passed);
    public int Failed => Results.Count(x => !x.Passed);
    public bool Completed { get; internal set; }
    public bool Success => Completed && Results.Count == 9 && Failed == 0;
    public bool CommercialAcceptanceComplete => false;
    public void Add(string name, bool passed, string detail, int? status = null) => Results.Add(new(name, passed, detail, status));
}

public sealed class IsolationCheck(HttpClient http, Action<string>? progress = null)
{
    public const string ExpectedSupabase = "https://tpmagrnqjvfjkbdirytl.supabase.co";
    public const string TargetPhoneId = "1395315013655061";
    private static readonly Uri Server = new("https://localhost:5081/");
    private static readonly DesktopNetworkOptions Network = new()
    { MaxAttempts = 1, AttemptTimeout = TimeSpan.FromSeconds(20), RetryDelay = TimeSpan.Zero };

    public async Task<IsolationReport> RunAsync(string emailA, string passwordA, string emailB, string passwordB, CancellationToken ct)
    {
        var report = new IsolationReport();
        SupabaseSession? sessionA = null, sessionB = null;
        string phase = "CONFIGURATION";
        try
        {
            progress?.Invoke("Dang kiem tra API NCS va dia chi Supabase...");
            var config = await InboxClient.ConfigurationAsync(http, Server, ct, Network);
            if (!string.Equals(config.SupabaseUrl.TrimEnd('/'), ExpectedSupabase, StringComparison.OrdinalIgnoreCase))
            {
                report.Add(phase, false, "UNEXPECTED_AUTH_ORIGIN: stop before sending login credentials");
                return report;
            }
            phase = "AUTH_A_AND_B";
            progress?.Invoke("Dang dang nhap hai tai khoan A/B...");
            sessionA = new SupabaseSession(http, config, Network);
            sessionB = new SupabaseSession(http, config, Network);
            await sessionA.SignInAsync(emailA, passwordA, ct);
            await sessionB.SignInAsync(emailB, passwordB, ct);
            if (sessionA.User is null || sessionB.User is null || sessionA.User.Id == sessionB.User.Id)
            {
                report.Add(phase, false, "TWO_DISTINCT_USERS_REQUIRED");
                return report;
            }
            report.Add(phase, true, "Both sign-ins succeeded and user IDs are distinct");
            string tokenA = await sessionA.AccessTokenAsync(ct), tokenB = await sessionB.AccessTokenAsync(ct);

            phase = "OWNER_A_CONTROL";
            progress?.Invoke("Dang xac nhan ket noi Gabriela thuoc A...");
            using var list = await SendAsync(HttpMethod.Get, new Uri(Server, "api/connections"), tokenA, null, null, ct);
            var rows = await ParseArrayAsync(list, ct);
            var target = rows.EnumerateArray().FirstOrDefault(x => String(x, "phone_number_id") == TargetPhoneId);
            if (target.ValueKind != JsonValueKind.Object || !Guid.TryParse(String(target, "id"), out var connectionId) || connectionId == Guid.Empty)
            {
                report.Add(phase, false, "TARGET_NOT_VISIBLE_TO_A: no cross-user conclusion is possible", (int)list.StatusCode);
                return report;
            }
            report.Add(phase, true, "The target exists and is visible to A", (int)list.StatusCode);
            string webhookPath = "api/connections/" + connectionId.ToString("D") + "/webhook";

            // A positive owner control prevents accepting a 404 caused by a missing target.
            phase = "OWNER_A_WEBHOOK_CONTROL";
            using var ownerWebhook = await SendAsync(HttpMethod.Get, new Uri(Server, webhookPath), tokenA, null, null, ct);
            using var ownerBody = await ParseAsync(ownerWebhook, ct);
            var callback = String(ownerBody.RootElement, "callback_url");
            var verify = String(ownerBody.RootElement, "verify_token");
            string appId = Uri.TryCreate(callback, UriKind.Absolute, out var callbackUri) ? callbackUri.AbsolutePath.TrimEnd('/').Split('/')[^1] : "";
            if (ownerWebhook.StatusCode != HttpStatusCode.OK || string.IsNullOrWhiteSpace(verify) || !MessagingRules.IsGraphId(appId))
            {
                report.Add(phase, false, "OWNER_CONTROL_FAILED: no cross-user webhook conclusion is possible", (int)ownerWebhook.StatusCode);
                return report;
            }
            report.Add(phase, true, "A can read its own webhook configuration; response contents are omitted", (int)ownerWebhook.StatusCode);

            progress?.Invoke("Dang thu quyen doc cua B bang ID ket noi cua A...");
            phase = "B_CONNECTION_LIST";
            using var bList = await SendAsync(HttpMethod.Get, new Uri(Server, "api/connections"), tokenB, null, null, ct);
            var bRows = await ParseArrayAsync(bList, ct);
            bool hidden = !bRows.EnumerateArray().Any(x => String(x, "id") == connectionId.ToString("D") || String(x, "phone_number_id") == TargetPhoneId);
            report.Add(phase, hidden, hidden ? "A's connection is hidden from B's list" : "CROSS_USER_CONNECTION_EXPOSED", (int)bList.StatusCode);

            phase = "B_KNOWN_ID_WEBHOOK";
            using var bWebhook = await SendAsync(HttpMethod.Get, new Uri(Server, webhookPath), tokenB, null, null, ct);
            using var bBody = await ParseAsync(bWebhook, ct);
            bool webhookDenied = bWebhook.StatusCode == HttpStatusCode.NotFound && String(bBody.RootElement, "code") == "CONNECTION_UNAVAILABLE";
            report.Add(phase, webhookDenied, webhookDenied ? "Known ID does not grant B access to A's webhook" : "EXPECTED_404_CONNECTION_UNAVAILABLE: response contents are omitted", (int)bWebhook.StatusCode);

            phase = "B_DIRECT_SUPABASE_READ";
            using var direct = await SendAsync(HttpMethod.Get,
                new Uri(ExpectedSupabase + "/rest/v1/ncs_connections?select=id&id=eq." + connectionId.ToString("D")), tokenB, config.PublishableKey, null, ct);
            var dRows = await ParseArrayAsync(direct, ct);
            report.Add(phase, dRows.GetArrayLength() == 0, dRows.GetArrayLength() == 0 ? "Direct Supabase access also hides A's connection from B" : "DIRECT_DATABASE_CROSS_USER_EXPOSURE", (int)direct.StatusCode);

            // This RPC is read-only in the supplied migration. Never print a successful response because it may contain encrypted credentials.
            phase = "B_SERVICE_RPC_DENIED";
            using var rpc = await SendAsync(HttpMethod.Post, new Uri(ExpectedSupabase + "/rest/v1/rpc/ncs_get_app_secrets"),
                tokenB, config.PublishableKey, new { p_app = appId }, ct);
            bool rpcDenied = rpc.StatusCode == HttpStatusCode.Forbidden;
            report.Add(phase, rpcDenied, rpcDenied ? "Customer B cannot call the service-only secret lookup RPC" : "EXPECTED_403_FOR_SERVICE_RPC: response contents are omitted", (int)rpc.StatusCode);

            phase = "ANONYMOUS_API_DENIED";
            using var anonymous = await SendAsync(HttpMethod.Get, new Uri(Server, "api/connections"), null, null, null, ct);
            bool anonymousDenied = anonymous.StatusCode == HttpStatusCode.Unauthorized;
            report.Add(phase, anonymousDenied, anonymousDenied ? "Unauthenticated API access is rejected" : "EXPECTED_401_FOR_ANONYMOUS_API", (int)anonymous.StatusCode);

            phase = "ANONYMOUS_DIRECT_DATABASE_DENIED";
            using var anonymousDatabase = await SendAsync(HttpMethod.Get,
                new Uri(ExpectedSupabase + "/rest/v1/ncs_connections?select=id&id=eq." + connectionId.ToString("D")), null, config.PublishableKey, null, ct);
            bool anonymousDatabaseDenied = anonymousDatabase.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
            report.Add(phase, anonymousDatabaseDenied, anonymousDatabaseDenied ? "Publishable key alone cannot read the protected connection table" : "EXPECTED_401_OR_403_FOR_ANONYMOUS_DATABASE", (int)anonymousDatabase.StatusCode);
            report.Completed = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { report.Add(phase, false, "CANCELLED: remaining checks were not run"); }
        catch (ConnectException ex)
        { report.Add(phase, false, SafeCode(ex.Code), ex.Status); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        { report.Add(phase, false, ex is HttpRequestException or OperationCanceledException ? "NETWORK_OR_TIMEOUT" : "UNEXPECTED_RESPONSE_FORMAT"); }
        finally
        {
            // These sessions were created by this tool. Local scope does not revoke the separate WPF session.
            if (sessionA is not null) await sessionA.SignOutAsync();
            if (sessionB is not null) await sessionB.SignOutAsync();
        }
        return report;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri uri, string? jwt, string? key, object? body, CancellationToken ct)
    {
        bool allowed = uri.Scheme == "https" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
            ((uri.Host == "localhost" && uri.Port == 5081) || (uri.Host == new Uri(ExpectedSupabase).Host && uri.Port == 443));
        if (!allowed) throw new ConnectException("UNEXPECTED_REQUEST_ORIGIN");
        using var request = new HttpRequestMessage(method, uri);
        if (jwt is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (key is not null) request.Headers.Add("apikey", key);
        if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
        return await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }
    private static async Task<JsonDocument> ParseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > 1024 * 1024) throw new ConnectException("RESPONSE_TOO_LARGE");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }
    private static async Task<JsonElement> ParseArrayAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode != HttpStatusCode.OK) throw new ConnectException("EXPECTED_200_FOR_AUTHENTICATED_READ", (int)response.StatusCode);
        using var body = await ParseAsync(response, ct);
        if (body.RootElement.ValueKind != JsonValueKind.Array) throw new ConnectException("EXPECTED_JSON_ARRAY");
        return body.RootElement.Clone();
    }
    private static string String(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static string SafeCode(string code) => code.Length is > 0 and <= 80 && code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_') ? code : "REQUEST_FAILED";
}
