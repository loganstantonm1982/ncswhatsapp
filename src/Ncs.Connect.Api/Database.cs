using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ncs.Connect.Core;

namespace Ncs.Connect.Api;

public sealed record DatabaseSettings(string Url, string PublishableKey, string SecretKey);
public sealed class Database(HttpClient http, DatabaseSettings settings)
{
    private async Task<T> RequestAsync<T>(string path, object? body, string? jwt, bool service, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, settings.Url.TrimEnd('/') + "/rest/v1/" + path);
        string key = service ? settings.SecretKey : settings.PublishableKey;
        request.Headers.Add("apikey", key);
        if (jwt is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        else if (key.StartsWith("eyJ", StringComparison.Ordinal)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
        using var response = await http.SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            string code = "DATA_SERVICE_UNAVAILABLE";
            try
            {
                using var e = JsonDocument.Parse(text);
                string message = e.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                string[] known = ["ADMIN_MFA_REQUIRED", "ORDER_INPUT_INVALID", "ORDER_UNAVAILABLE", "KEY_INPUT_INVALID", "KEY_NOT_FOUND", "KEY_ALREADY_USED", "KEY_TRY_LATER", "ADMIN_REQUIRED", "CUSTOMER_NOT_FOUND", "CUSTOMER_INPUT_INVALID", "SUBSCRIPTION_INPUT_INVALID", "SUBSCRIPTION_REQUIRED", "SUBSCRIPTION_EXPIRED", "SUBSCRIPTION_SUSPENDED", "TEMPLATE_REQUIRED", "CONNECTION_UNAVAILABLE", "ACCOUNT_ALREADY_CONNECTED", "APP_ALREADY_OWNED", "IDEMPOTENCY_MISMATCH", "CONNECTION_CHANGED_RETRY", "NOT_ALLOWED", "TEXT_INVALID"];
                code = known.FirstOrDefault(message.Contains) ?? code;
            }
            catch (JsonException) { }
            int status = code switch
            {
                "DATA_SERVICE_UNAVAILABLE" => 503,
                "ADMIN_MFA_REQUIRED" or "ADMIN_REQUIRED" or "NOT_ALLOWED" or "SUBSCRIPTION_REQUIRED" or "SUBSCRIPTION_EXPIRED" or "SUBSCRIPTION_SUSPENDED" => 403,
                "CUSTOMER_NOT_FOUND" or "KEY_NOT_FOUND" or "ORDER_UNAVAILABLE" => 404,
                "KEY_TRY_LATER" => 429,
                "CUSTOMER_INPUT_INVALID" or "SUBSCRIPTION_INPUT_INVALID" or "KEY_INPUT_INVALID" or "ORDER_INPUT_INVALID" => 400,
                _ => 409
            };
            throw new ConnectException(code, status);
        }
        return JsonSerializer.Deserialize<T>(text, Wire.Json) ?? throw new ConnectException("DATA_SERVICE_UNAVAILABLE", 503);
    }
    public Task<T[]> QueryAsync<T>(string query, string jwt, CancellationToken ct) => RequestAsync<T[]>(query, null, jwt, false, ct);
    public Task<T> UserRpcAsync<T>(string name, object body, string jwt, CancellationToken ct) => RequestAsync<T>("rpc/" + name, body, jwt, false, ct);
    public Task<T> ServiceRpcAsync<T>(string name, object body, CancellationToken ct) => RequestAsync<T>("rpc/" + name, body, null, true, ct);
}
