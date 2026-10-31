using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ncs.Connect.Core;

public sealed class MetaGraphClient(HttpClient http, string version, string appId, string appSecret)
{
    private Uri Endpoint(string path)
    {
        if (!Regex.IsMatch(version, "^v[0-9]{1,3}\\.[0-9]{1,2}$")) throw new InvalidOperationException("Graph version is invalid.");
        return new Uri("https://graph.facebook.com/" + version + "/" + path);
    }
    private async Task<JsonDocument> GetAsync(Uri uri, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new ConnectException("META_CREDENTIALS_OR_PERMISSIONS", 422);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }
    public async Task<ConnectionProbe> ProbeAsync(ConnectRequest input, CancellationToken ct)
    {
        if (!MessagingRules.IsGraphId(appId) || string.IsNullOrWhiteSpace(appSecret) ||
            !MessagingRules.IsGraphId(input.WabaId) || !MessagingRules.IsGraphId(input.PhoneNumberId) ||
            string.IsNullOrWhiteSpace(input.AccessToken) || input.AccessToken.Length > 8192)
            throw new ConnectException("CONNECTION_INVALID");
        using (var debug = await GetAsync(Endpoint("debug_token?input_token=" + Uri.EscapeDataString(input.AccessToken)), appId + "|" + appSecret, ct))
        {
            if (!debug.RootElement.TryGetProperty("data", out var d) || !d.TryGetProperty("is_valid", out var ok) || !ok.GetBoolean())
                throw new ConnectException("META_TOKEN_INVALID", 422);
            if (d.GetProperty("app_id").GetString() != appId) throw new ConnectException("META_APP_MISMATCH", 422);
        }
        string name = "", display = ""; bool found = false;
        Uri? next = Endpoint(input.WabaId + "/phone_numbers?fields=id,display_phone_number,verified_name&limit=100");
        HashSet<string> visited = [];
        while (next is not null && visited.Add(next.AbsoluteUri))
        {
            if (visited.Count > 100) throw new ConnectException("META_PAGINATION_NOT_FINISHED", 422);
            if (next.Scheme != "https" || next.Host != "graph.facebook.com" || next.Port != 443 || next.UserInfo.Length != 0)
                throw new ConnectException("META_PAGINATION_INVALID", 422);
            using var page = await GetAsync(next, input.AccessToken, ct);
            foreach (var p in page.RootElement.GetProperty("data").EnumerateArray())
                if (p.GetProperty("id").GetString() == input.PhoneNumberId)
                {
                    found = true; display = p.TryGetProperty("display_phone_number", out var dp) ? dp.GetString() ?? "" : "";
                    name = p.TryGetProperty("verified_name", out var vn) ? vn.GetString() ?? "" : ""; break;
                }
            if (found) break;
            next = page.RootElement.TryGetProperty("paging", out var paging) && paging.TryGetProperty("next", out var n)
                ? new Uri(n.GetString()!, UriKind.Absolute) : null;
        }
        if (!found) throw new ConnectException("META_PHONE_NOT_IN_WABA", 422);
        string subscription = "unknown";
        try
        {
            using var subs = await GetAsync(Endpoint(input.WabaId + "/subscribed_apps"), input.AccessToken, ct);
            subscription = subs.RootElement.GetProperty("data").EnumerateArray().Any(p =>
                p.TryGetProperty("whatsapp_business_api_data", out var d) && d.TryGetProperty("id", out var id) && id.GetString() == appId)
                ? "confirmed" : "not_confirmed";
        }
        catch (ConnectException) { /* Read permissions can differ. Never change an existing subscription here. */ }
        return new(input.WabaId, input.PhoneNumberId, display, name, appId, subscription);
    }
    public async Task<SendResult> SendTextAsync(string phoneId, string remoteId, string text, string token, CancellationToken ct)
    {
        if (!MessagingRules.IsGraphId(phoneId)) throw new ConnectException("CONNECTION_INVALID");
        MessagingRules.ValidateText(text);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(phoneId + "/messages"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = JsonContent.Create(new { messaging_product = "whatsapp", recipient_type = "individual", to = remoteId,
            type = "text", text = new { body = text, preview_url = false } });
        try
        {
            using var response = await http.SendAsync(request, ct);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (response.IsSuccessStatusCode && body.RootElement.TryGetProperty("messages", out var messages) &&
                messages.ValueKind == JsonValueKind.Array && messages.GetArrayLength() > 0 && messages[0].TryGetProperty("id", out var id) &&
                id.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(id.GetString()))
                return new("accepted", id.GetString(), null);
            // A timeout, incomplete response or server failure can be an accepted send. Never retry blindly.
            if ((int)response.StatusCode >= 500 || response.IsSuccessStatusCode || !body.RootElement.TryGetProperty("error", out var error))
                return new("uncertain", null, "META_RESULT_UNKNOWN");
            string code = error.TryGetProperty("code", out var number) ? number.ToString() : "UNKNOWN";
            return new("failed", null, "META_" + code);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        { return new("uncertain", null, "META_RESULT_UNKNOWN"); }
    }
}
