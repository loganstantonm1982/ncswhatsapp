using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Text.Json;

namespace Ncs.Connect.Core;

public sealed record AuthUser(Guid Id, string Email);
public sealed record AuthResponse(string AccessToken, string RefreshToken, int ExpiresIn, AuthUser User)
{
    public override string ToString() => "Authentication response; credentials redacted";
}

// Optional settings preserve existing constructor calls. No extra NuGet package is needed.
public sealed record DesktopNetworkOptions
{
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan RefreshFailureCooldown { get; init; } = TimeSpan.FromSeconds(5);
    internal DesktopNetworkOptions Checked()
    {
        if (MaxAttempts is < 1 or > 5 || AttemptTimeout <= TimeSpan.Zero || AttemptTimeout > TimeSpan.FromMinutes(2) ||
            RetryDelay < TimeSpan.Zero || RetryDelay > TimeSpan.FromSeconds(5) ||
            RefreshFailureCooldown < TimeSpan.Zero || RefreshFailureCooldown > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(DesktopNetworkOptions));
        return this;
    }
}

internal static class DesktopHttp
{
    internal static Uri AuthOrigin(PublicConfiguration config)
    {
        if (!Uri.TryCreate(config.SupabaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/" ||
            string.IsNullOrWhiteSpace(config.PublishableKey) || !config.PublishableKey.StartsWith("sb_publishable_", StringComparison.Ordinal))
            throw new ConnectException("SERVER_CONFIG_INVALID");
        return uri;
    }
    private static bool Transient(HttpRequestException error) =>
        error.HttpRequestError != HttpRequestError.SecureConnectionError && error.InnerException is not AuthenticationException &&
        error.HttpRequestError is HttpRequestError.Unknown or HttpRequestError.NameResolutionError or
            HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded;
    internal static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var value = response.Headers.RetryAfter;
        if (value?.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (value?.Date is { } date) return date > DateTimeOffset.UtcNow ? date - DateTimeOffset.UtcNow : TimeSpan.Zero;
        return null;
    }
    internal static async Task<HttpResponseMessage> SendAsync(HttpClient http, Func<HttpRequestMessage> createRequest,
        bool retry, DesktopNetworkOptions options, CancellationToken ct)
    {
        int limit = retry ? options.MaxAttempts : 1;
        for (int attempt = 0; attempt < limit; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan delay = TimeSpan.FromMilliseconds(Math.Min(5000, options.RetryDelay.TotalMilliseconds * (1 << attempt)));
            using var request = createRequest();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(options.AttemptTimeout);
            try
            {
                var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token).ConfigureAwait(false);
                bool temporary = response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500;
                var requestedDelay = RetryAfter(response);
                // Return a long Retry-After instead of retrying early or waiting without a bound.
                if (temporary && attempt + 1 < limit && (requestedDelay is null || requestedDelay <= TimeSpan.FromSeconds(5)))
                {
                    if (requestedDelay is { } wait && wait > delay) delay = wait;
                    response.Dispose();
                }
                else return response;
            }
            catch (HttpRequestException ex)
            {
                if (!Transient(ex) || attempt + 1 >= limit) throw new ConnectException("NETWORK", 503);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (attempt + 1 >= limit) throw new ConnectException("NETWORK", 503);
            }
            await Task.Delay(delay, ct).ConfigureAwait(false);
        }
        throw new ConnectException("NETWORK", 503);
    }
    internal static async Task<T> JsonAsync<T>(HttpResponseMessage response, string errorCode, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Wire.Json, ct).ConfigureAwait(false)
                ?? throw new ConnectException(errorCode, 502);
        }
        catch (JsonException) { throw new ConnectException(errorCode, 502); }
        catch (HttpRequestException) { throw new ConnectException("NETWORK", 503); }
        catch (IOException) { throw new ConnectException("NETWORK", 503); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ConnectException("NETWORK", 503); }
    }
    internal static async Task<string?> ErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (error.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (string name in new[] { "error_code", "code", "error" })
                if (error.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                    return value.GetString();
        }
        catch (JsonException) { }
        return null;
    }
}

public sealed partial class SupabaseSession(HttpClient http, PublicConfiguration configuration,
    DesktopNetworkOptions? networkOptions = null, TimeProvider? timeProvider = null)
{
    private sealed record SessionState(string Access, string Refresh, DateTimeOffset Expires, AuthUser User);
    private sealed record RefreshFailure(string Code, int Status, DateTimeOffset RetryAt);
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly object _stateLock = new();
    private readonly DesktopNetworkOptions _network = (networkOptions ?? new()).Checked();
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Uri _auth = DesktopHttp.AuthOrigin(configuration);
    private SessionState? _state;
    private RefreshFailure? _failure;
    private long _generation;
    public AuthUser? User => Volatile.Read(ref _state)?.User;
    private long Generation { get { lock (_stateLock) return _generation; } }
    private void CheckGeneration(long generation)
    {
        lock (_stateLock)
            if (_generation != generation) throw new ConnectException("AUTH_REQUIRED", 401);
    }
    private void ClearSession(long generation)
    {
        lock (_stateLock)
        {
            if (_generation != generation) return;
            _generation++; Volatile.Write(ref _state, null); _failure = null;
        }
    }
    private async Task SetAsync(string path, object value, long generation, AuthUser? expectedUser, CancellationToken ct)
    {
        using var response = await DesktopHttp.SendAsync(http, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_auth, "auth/v1/" + path));
            request.Headers.Add("apikey", configuration.PublishableKey);
            request.Content = JsonContent.Create(value, options: Wire.Json);
            return request;
        }, retry: true, _network, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string? code = await DesktopHttp.ErrorCodeAsync(response, ct).ConfigureAwait(false);
            if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500)
            {
                lock (_stateLock)
                    if (expectedUser is not null && _generation == generation)
                        _failure = new("SERVICE_UNAVAILABLE", (int)response.StatusCode,
                            _time.GetUtcNow() + (DesktopHttp.RetryAfter(response) ?? _network.RefreshFailureCooldown));
                throw new ConnectException("SERVICE_UNAVAILABLE", (int)response.StatusCode);
            }
            if (expectedUser is null) throw new ConnectException("SIGN_IN_FAILED", 401);
            bool ended = code is "refresh_token_not_found" or "refresh_token_already_used" or "session_not_found" or
                "session_expired" or "user_not_found" or "user_banned" or "invalid_grant";
            if (ended || (code is null && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                ClearSession(generation);
                throw new ConnectException("AUTH_REQUIRED", 401);
            }
            // Service/configuration errors do not prove that the refresh token is invalid.
            throw new ConnectException("SERVICE_UNAVAILABLE", (int)response.StatusCode);
        }
        var session = await DesktopHttp.JsonAsync<AuthResponse>(response, "SERVICE_UNAVAILABLE", ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(session.AccessToken) || string.IsNullOrWhiteSpace(session.RefreshToken) ||
            session.User is null || session.User.Id == Guid.Empty || string.IsNullOrWhiteSpace(session.User.Email) ||
            (expectedUser is not null && expectedUser.Id != session.User.Id))
            throw new ConnectException("SERVICE_UNAVAILABLE", 502);
        ct.ThrowIfCancellationRequested();
        lock (_stateLock)
        {
            // Discard a late sign-in/refresh response after the user has signed out.
            if (_generation != generation) throw new ConnectException("AUTH_REQUIRED", 401);
            Volatile.Write(ref _state, new(session.AccessToken, session.RefreshToken,
                _time.GetUtcNow().AddSeconds(Math.Max(0, session.ExpiresIn)), session.User));
            _failure = null;
        }
    }
    public async Task SignInAsync(string email, string password, CancellationToken ct)
    {
        long generation = Generation;
        await _refresh.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckGeneration(generation);
            await SetAsync("token?grant_type=password", new { email, password }, generation, null, ct).ConfigureAwait(false);
        }
        finally { _refresh.Release(); }
    }
    public async Task<string> AccessTokenAsync(CancellationToken ct = default)
    {
        await _refresh.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SessionState state; long generation;
            lock (_stateLock)
            {
                state = _state ?? throw new ConnectException("AUTH_REQUIRED", 401);
                generation = _generation;
            }
            if (state.Expires > _time.GetUtcNow().AddSeconds(60))
            {
                CheckGeneration(generation);
                return state.Access;
            }
            lock (_stateLock)
            {
                if (_failure is { } failure && failure.RetryAt > _time.GetUtcNow())
                    throw new ConnectException(failure.Code, failure.Status);
                _failure = null;
            }
            try
            {
                await SetAsync("token?grant_type=refresh_token", new { refresh_token = state.Refresh }, generation, state.User, ct).ConfigureAwait(false);
            }
            catch (ConnectException ex) when (ex.Code is "NETWORK" or "SERVICE_UNAVAILABLE")
            {
                lock (_stateLock)
                    if (_generation == generation && _failure is null)
                        _failure = new(ex.Code, ex.Status, _time.GetUtcNow() + _network.RefreshFailureCooldown);
                throw;
            }
            CheckGeneration(generation);
            return Volatile.Read(ref _state)?.Access ?? throw new ConnectException("AUTH_REQUIRED", 401);
        }
        finally { _refresh.Release(); }
    }
    public async Task SignOutAsync()
    {
        SessionState? state;
        lock (_stateLock)
        {
            state = _state; _generation++; Volatile.Write(ref _state, null); _failure = null;
        }
        if (state is null) return;
        try
        {
            using var response = await DesktopHttp.SendAsync(http, () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_auth, "auth/v1/logout?scope=local"));
                request.Headers.Add("apikey", configuration.PublishableKey);
                request.Headers.Authorization = new("Bearer", state.Access);
                return request;
            }, retry: false, _network, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ConnectException) { /* Local sign-out is complete even when the network is unavailable. */ }
    }
}

public sealed class InboxClient(HttpClient http, Uri server, SupabaseSession session, DesktopNetworkOptions? networkOptions = null)
{
    private readonly DesktopNetworkOptions _network = (networkOptions ?? new()).Checked();
    public static Uri ValidateServer(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ConnectException("SERVER_URL_INVALID");
        return uri;
    }
    public static async Task<PublicConfiguration> ConfigurationAsync(HttpClient http, Uri server, CancellationToken ct,
        DesktopNetworkOptions? networkOptions = null)
    {
        using var response = await DesktopHttp.SendAsync(http, () => new(HttpMethod.Get, new Uri(server, "api/config")),
            retry: true, (networkOptions ?? new()).Checked(), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new ConnectException("SERVICE_UNAVAILABLE", (int)response.StatusCode);
        var config = await DesktopHttp.JsonAsync<PublicConfiguration>(response, "SERVER_CONFIG_INVALID", ct).ConfigureAwait(false);
        _ = DesktopHttp.AuthOrigin(config);
        return config;
    }
    private async Task<T> RequestAsync<T>(string path, object? body, CancellationToken ct)
    {
        string access = await session.AccessTokenAsync(ct).ConfigureAwait(false);
        using var response = await DesktopHttp.SendAsync(http, () =>
        {
            var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(server, path));
            request.Headers.Authorization = new("Bearer", access);
            if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
            return request;
        }, retry: body is null, _network, ct).ConfigureAwait(false);
        // A POST timeout can occur after commit: leave replay decisions to the idempotent workflow.
        if (!response.IsSuccessStatusCode)
        {
            string code = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? "AUTH_REQUIRED" : "SERVICE_UNAVAILABLE";
            string? supplied = await DesktopHttp.ErrorCodeAsync(response, ct).ConfigureAwait(false);
            if (supplied is { Length: > 0 and <= 80 } && supplied.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')) code = supplied;
            throw new ConnectException(code, (int)response.StatusCode);
        }
        return await DesktopHttp.JsonAsync<T>(response, "SERVICE_UNAVAILABLE", ct).ConfigureAwait(false);
    }
    public Task<ConnectionView[]> ConnectionsAsync(Guid? after = null, CancellationToken ct = default) =>
        RequestAsync<ConnectionView[]>("api/connections" + (after is null ? "" : "?after=" + after.Value.ToString("D")), null, ct);
    public Task<ConnectionView> ConnectAsync(ConnectRequest request, CancellationToken ct = default) => RequestAsync<ConnectionView>("api/connections", request, ct);
    public Task<bool> DisconnectAsync(Guid id, CancellationToken ct = default) => RequestAsync<bool>("api/connections/" + id.ToString("D") + "/disconnect", new { }, ct);
    public Task<WebhookConfiguration> WebhookAsync(Guid id, CancellationToken ct = default) => RequestAsync<WebhookConfiguration>("api/connections/" + id.ToString("D") + "/webhook", null, ct);
    public Task<ConversationView[]> ConversationsAsync(Guid connection, int offset = 0, CancellationToken ct = default) =>
        RequestAsync<ConversationView[]>("api/conversations?connectionId=" + connection.ToString("D") + "&offset=" + offset, null, ct);
    public Task<MessageView[]> MessagesAsync(Guid conversation, long? before = null, long? after = null, CancellationToken ct = default) =>
        RequestAsync<MessageView[]>("api/conversations/" + conversation.ToString("D") + "/messages?" +
            (before is null ? "" : "before=" + before) + (after is null ? "" : "&after=" + after), null, ct);
    public Task<QueueReceipt> SendAsync(QueueTextRequest request, CancellationToken ct = default) => RequestAsync<QueueReceipt>("api/messages", request, ct);
}
