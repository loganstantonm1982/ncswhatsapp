using System.Net;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

int passed = 0, failed = 0; var results = new List<object>();
void Check(bool condition) { if (!condition) throw new Exception("Assertion failed"); }
async Task Reject(string code, Func<Task> work)
{
    try { await work(); }
    catch (ConnectException error) { Check(error.Code == code); return; }
    throw new Exception("Expected rejection: " + code);
}
async Task Test(string name, Func<Task> work)
{
    try { await work(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception error) { failed++; results.Add(new { name, passed = false }); Console.WriteLine("FAIL " + name + ": " + error.GetType().Name); }
}

await Test("Signup sends only email and password with a publishable key", async () =>
{
    using var f = new Fixture(); await f.Create();
    var call = f.Calls.Single(x => x.Path == "/auth/v1/signup"); using var body = JsonDocument.Parse(call.Body);
    Check(call.Method == "POST" && call.Bearer is null && call.Key == "sb_publishable_fixture");
    Check(body.RootElement.EnumerateObject().Count() == 2 && body.RootElement.GetProperty("email").GetString() == Fixture.Email);
    Check(body.RootElement.GetProperty("password").GetString() == Fixture.Password && f.Client.Stage == RegistrationStage.AwaitingCode);
    Check(f.Calls[0].Path == "/auth/v1/settings" && f.Calls[0].Bearer is null);
});
await Test("Invalid emails and mismatched or empty passwords never reach the network", async () =>
{
    using var f = new Fixture();
    foreach (string email in new[] { "", "abc", "User <x@example.invalid>", "x\r\n@example.invalid", new string('a', 255) + "@example.invalid" })
        await Reject("REGISTRATION_EMAIL_INVALID", () => f.Client.CreateAsync(email, Fixture.Password, Fixture.Password));
    await Reject("REGISTRATION_PASSWORD_MISMATCH", () => f.Client.CreateAsync(Fixture.Email, Fixture.Password, "different"));
    foreach (string value in new[] { "", "   ", new string('a', 1025) })
        await Reject("REGISTRATION_PASSWORD_INVALID", () => f.Client.CreateAsync(Fixture.Email, value, value));
    Check(f.Calls.Count == 0);
});
await Test("Only HTTPS auth origins and publishable keys are accepted", async () =>
{
    using var f = new Fixture();
    foreach (var config in new[] { new PublicConfiguration("fixture", "http://remote.example.invalid", "sb_publishable_fixture"),
        new PublicConfiguration("fixture", Fixture.Origin + "/nested", "sb_publishable_fixture"),
        new PublicConfiguration("fixture", Fixture.Origin, "sb_secret_fixture") })
        await Reject("SERVER_CONFIG_INVALID", () => { using var client = new RegistrationClient(f.Http, config); return Task.CompletedTask; });
});
foreach (string settings in new[] {
    "{\"external\":{\"email\":true},\"disable_signup\":true,\"mailer_autoconfirm\":false}",
    "{\"external\":{\"email\":false},\"disable_signup\":false,\"mailer_autoconfirm\":false}",
    "{\"external\":{\"email\":true},\"disable_signup\":false,\"mailer_autoconfirm\":true}",
    "{}", "null", "{\"external\":{\"email\":true},\"disable_signup\":false}", "not-json" })
    await Test("Unsafe or incomplete auth settings block account creation: " + (passed + failed + 1), async () =>
    {
        using var f = new Fixture(); f.Settings = settings;
        await Reject("REGISTRATION_SETUP_REQUIRED", () => f.Create());
        Check(f.Calls.Count == 1 && f.Client.Stage == RegistrationStage.New);
    });
await Test("Settings transport failure cannot create an account", async () =>
{
    using var f = new Fixture(); f.Handle = (_, _) => throw new HttpRequestException();
    await Reject("NETWORK", () => f.Create()); Check(f.Calls.Count == 1 && f.Client.Stage == RegistrationStage.New);
});
await Test("An existing-account sanitized response stays generic", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("signup")
        ? Fixture.Json(new { id = Guid.NewGuid(), email = Fixture.Email, identities = Array.Empty<object>() }) : f.Default(request));
    await f.Create(); Check(f.Client.Stage == RegistrationStage.AwaitingCode);
});
await Test("Unexpected auto-confirm sessions are never adopted", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("signup") ? Fixture.Json(f.Session()) : f.Default(request));
    await Reject("REGISTRATION_SETUP_REQUIRED", () => f.Create());
    Check(f.Client.Stage == RegistrationStage.Blocked && f.Calls.All(x => x.Bearer is null));
});
await Test("Already-confirmed signup user is blocked", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("signup")
        ? Fixture.Json(new { id = Fixture.User, email = Fixture.Email, email_confirmed_at = f.Clock.Now }) : f.Default(request));
    await Reject("REGISTRATION_SETUP_REQUIRED", () => f.Create()); Check(f.Client.Stage == RegistrationStage.Blocked);
});
await Test("Concurrent create calls issue one signup request", async () =>
{
    using var f = new Fixture();
    async Task<bool> Try() { try { await f.Create(); return true; } catch (ConnectException) { return false; } }
    var accepted = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Try()));
    Check(accepted.Count(x => x) == 1 && f.Calls.Count(x => x.Path.EndsWith("signup")) == 1);
});
await Test("Lost signup response is attempted once and leaves code entry available", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("signup") ? throw new HttpRequestException() : Task.FromResult(f.Default(request));
    await Reject("NETWORK", () => f.Create());
    Check(f.Client.Stage == RegistrationStage.AwaitingCode && f.Calls.Count == 2);
    await Reject("REGISTRATION_RESTART", () => f.Create()); Check(f.Calls.Count == 2);
});
await Test("A signup timeout is not retried", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("signup") ? throw new TaskCanceledException() : Task.FromResult(f.Default(request));
    await Reject("NETWORK", () => f.Create()); Check(f.Calls.Count == 2 && f.Client.Stage == RegistrationStage.AwaitingCode);
});
await Test("Provider rate limit honors a longer Retry-After", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) =>
    {
        var result = request.RequestUri!.AbsolutePath.EndsWith("signup") ? Fixture.Error("over_email_send_rate_limit", 429) : f.Default(request);
        if ((int)result.StatusCode == 429) result.Headers.RetryAfter = new(TimeSpan.FromSeconds(180));
        return Task.FromResult(result);
    };
    await Reject("REGISTRATION_TRY_LATER", () => f.Create()); f.Clock.Now = f.Clock.Now.AddSeconds(61);
    await Reject("REGISTRATION_TRY_LATER", () => f.Client.ResendAsync()); Check(f.Calls.Count == 2);
});
await Test("Resending uses the signup resend endpoint and no password", async () =>
{
    using var f = new Fixture(); await f.Create();
    await Reject("REGISTRATION_TRY_LATER", () => f.Client.ResendAsync()); f.Clock.Now = f.Clock.Now.AddSeconds(61); await f.Client.ResendAsync();
    var call = f.Calls.Last(); using var body = JsonDocument.Parse(call.Body);
    Check(call.Path == "/auth/v1/resend" && call.Bearer is null && body.RootElement.EnumerateObject().Count() == 2);
    Check(body.RootElement.GetProperty("type").GetString() == "signup" && body.RootElement.GetProperty("email").GetString() == Fixture.Email);
});
await Test("A failed resend is not replayed automatically", async () =>
{
    using var f = new Fixture(); await f.Create(); f.Clock.Now = f.Clock.Now.AddSeconds(61);
    f.Handle = (_, _) => throw new HttpRequestException();
    await Reject("NETWORK", () => f.Client.ResendAsync()); Check(f.Calls.Count == 3 && f.Client.Stage == RegistrationStage.AwaitingCode);
});
await Test("Weak password rejection allows correction after the cooldown", async () =>
{
    using var f = new Fixture(); f.Handle = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("signup") ? Fixture.Error("weak_password", 422) : f.Default(request));
    await Reject("REGISTRATION_PASSWORD_INVALID", () => f.Create()); Check(f.Client.Stage == RegistrationStage.New);
    f.Handle = null; f.Clock.Now = f.Clock.Now.AddSeconds(61); await f.Create(); Check(f.Client.Stage == RegistrationStage.AwaitingCode);
});
foreach (var pair in new[] { ("captcha_failed", "REGISTRATION_CAPTCHA_REQUIRED"), ("email_address_not_authorized", "REGISTRATION_EMAIL_UNAVAILABLE"),
    ("signup_disabled", "REGISTRATION_SETUP_REQUIRED"), ("unexpected_provider_message", "REGISTRATION_UNAVAILABLE") })
    await Test("Provider errors are sanitized: " + pair.Item1, async () =>
    {
        using var f = new Fixture(); f.Handle = (request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("signup") ? Fixture.Error(pair.Item1, 400) : f.Default(request));
        await Reject(pair.Item2, () => f.Create());
    });
foreach (string code in new[] { "123456", "12345678", "1234567890", "00001234" })
    await Test("Verification preserves OTP digits: " + (code.StartsWith('0') ? "leading zeros" : code.Length), async () =>
    {
        using var f = new Fixture(); await f.Create(); var result = await f.Client.VerifyAsync(code);
        var call = f.Calls.Single(x => x.Path == "/auth/v1/verify"); using var body = JsonDocument.Parse(call.Body);
        Check(body.RootElement.GetProperty("token").GetString() == code && body.RootElement.GetProperty("type").GetString() == "signup");
        Check(result.EmailVerified && result.LocalSignOutConfirmed && f.Client.Stage == RegistrationStage.Verified);
        Check(f.Calls.Last().Path == "/auth/v1/logout?scope=local");
    });
await Test("Non-ASCII, short and long codes are rejected locally", async () =>
{
    using var f = new Fixture(); await f.Create();
    foreach (string code in new[] { "", "12345", "12345678901", "１２３４５６", "123 456", "abcdef" })
        await Reject("REGISTRATION_CODE_INVALID", () => f.Client.VerifyAsync(code));
    Check(f.Calls.Count == 2);
});
await Test("Invalid OTP can be corrected without recreating the account", async () =>
{
    using var f = new Fixture(); await f.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Error("otp_expired", 403));
    await Reject("REGISTRATION_CODE_INVALID", () => f.Client.VerifyAsync("12345678"));
    Check(f.Client.Stage == RegistrationStage.AwaitingCode); f.Handle = null; await f.Client.VerifyAsync("12345678");
    Check(f.Calls.Count(x => x.Path.EndsWith("signup")) == 1);
});
await Test("Verification rate limits block early repeated code checks", async () =>
{
    using var f = new Fixture(); await f.Create(); f.Handle = (_, _) =>
    { var result = Fixture.Error("over_request_rate_limit", 429); result.Headers.RetryAfter = new(TimeSpan.FromSeconds(180)); return Task.FromResult(result); };
    await Reject("REGISTRATION_TRY_LATER", () => f.Client.VerifyAsync("12345678")); f.Clock.Now = f.Clock.Now.AddSeconds(61);
    await Reject("REGISTRATION_TRY_LATER", () => f.Client.VerifyAsync("12345678")); Check(f.Calls.Count == 3);
});
foreach (string mode in new[] { "network", "server", "malformed", "wrong-email", "empty-access", "missing-user" })
    await Test("Uncertain verification stops blind retries: " + mode, async () =>
    {
        using var f = new Fixture(); await f.Create(); f.Handle = (_, _) => mode switch
        {
            "network" => throw new HttpRequestException(),
            "server" => Task.FromResult(Fixture.Error("unexpected_failure", 503)),
            "malformed" => Task.FromResult(Fixture.Raw("bad-json")),
            "wrong-email" => Task.FromResult(Fixture.Json(new AuthResponse("fixture-access", "fixture-refresh", 3600, new(Fixture.User, "other@example.invalid")))),
            "empty-access" => Task.FromResult(Fixture.Json(new AuthResponse("", "fixture-refresh", 3600, new(Fixture.User, Fixture.Email)))),
            _ => Task.FromResult(Fixture.Json(new { access_token = "fixture-access", refresh_token = "fixture-refresh", expires_in = 3600 }))
        };
        await Reject("REGISTRATION_VERIFY_UNKNOWN", () => f.Client.VerifyAsync("12345678"));
        Check(f.Client.Stage == RegistrationStage.Uncertain); int count = f.Calls.Count;
        await Reject("REGISTRATION_RESTART", () => f.Client.VerifyAsync("12345678")); Check(f.Calls.Count == count);
    });
foreach (string mode in new[] { "id", "email", "unconfirmed", "transport" })
    await Test("Verified session identity is checked at the Auth user endpoint: " + mode, async () =>
    {
        using var f = new Fixture(); await f.Create(); f.Handle = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("user")) return Task.FromResult(f.Default(request));
            if (mode == "transport") throw new HttpRequestException();
            return Task.FromResult(Fixture.Json(new { id = mode == "id" ? Guid.NewGuid() : Fixture.User,
                email = mode == "email" ? "other@example.invalid" : Fixture.Email,
                email_confirmed_at = mode == "unconfirmed" ? (DateTimeOffset?)null : f.Clock.Now }));
        };
        await Reject("REGISTRATION_VERIFY_UNKNOWN", () => f.Client.VerifyAsync("12345678"));
        Check(f.Client.Stage == RegistrationStage.Uncertain && f.Calls.All(x => !x.Path.StartsWith("/auth/v1/logout")));
    });
await Test("Logout failure preserves the already confirmed verification result", async () =>
{
    using var f = new Fixture(); await f.Create(); f.Handle = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("logout")
        ? throw new HttpRequestException() : Task.FromResult(f.Default(request));
    var result = await f.Client.VerifyAsync("12345678"); Check(result.EmailVerified && !result.LocalSignOutConfirmed && f.Client.Stage == RegistrationStage.Verified);
});
await Test("Concurrent verification consumes the code only once", async () =>
{
    using var f = new Fixture(); await f.Create();
    async Task<bool> Try() { try { await f.Client.VerifyAsync("12345678"); return true; } catch (ConnectException) { return false; } }
    var accepted = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Try()));
    Check(accepted.Count(x => x) == 1 && f.Calls.Count(x => x.Path == "/auth/v1/verify") == 1);
});
await Test("Closing during account creation discards a late response", async () =>
{
    using var f = new Fixture(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Handle = async (request, _) => { if (request.RequestUri!.AbsolutePath.EndsWith("signup")) { entered.SetResult(); await release.Task; } return f.Default(request); };
    var work = f.Create(); await entered.Task; f.Client.Dispose(); release.SetResult();
    try { await work; } catch (Exception e) when (e is OperationCanceledException or ConnectException) { }
    Check(f.Client.Stage == RegistrationStage.Closed && f.Client.Email == "");
});
await Test("Closing during verification cannot resurrect a confirmed local flow", async () =>
{
    using var f = new Fixture(); await f.Create(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Handle = async (request, _) => { if (request.RequestUri!.AbsolutePath.EndsWith("verify")) { entered.SetResult(); await release.Task; } return f.Default(request); };
    var work = f.Client.VerifyAsync("12345678"); await entered.Task; f.Client.Dispose(); release.SetResult();
    await Reject("REGISTRATION_VERIFY_UNKNOWN", () => work); Check(f.Client.Stage == RegistrationStage.Closed);
});
await Test("Pre-cancelled requests never reach the network", async () =>
{
    using var f = new Fixture(); using var stop = new CancellationTokenSource(); stop.Cancel();
    try { await f.Client.CreateAsync(Fixture.Email, Fixture.Password, Fixture.Password, stop.Token); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) { }
    Check(f.Calls.Count == 0 && f.Client.Stage == RegistrationStage.New);
});
await Test("A closed client rejects further signup operations", async () =>
{
    using var f = new Fixture(); f.Client.Dispose();
    try { await f.Create(); throw new Exception("Expected cancellation"); } catch (OperationCanceledException) { }
    Check(f.Calls.Count == 0 && f.Client.Stage == RegistrationStage.Closed);
});
await Test("Signup exposes no access token, refresh token, password or inbox session", () =>
{
    var names = typeof(RegistrationClient).GetProperties().Select(p => p.Name).ToArray();
    Check(names.All(n => !n.Contains("Token") && !n.Contains("Password") && !n.Contains("Session")));
    return Task.CompletedTask;
});
await Test("Registration never calls entitlement, role, database or password-update routes", async () =>
{
    using var f = new Fixture(); await f.Create(); await f.Client.VerifyAsync("12345678");
    Check(f.Calls.All(x => new[] { "/auth/v1/settings", "/auth/v1/signup", "/auth/v1/verify", "/auth/v1/user", "/auth/v1/logout?scope=local" }.Contains(x.Path)));
    Check(f.Calls.All(x => x.Method is "GET" or "POST"));
});

Console.WriteLine($"TOTAL {passed} passed; {failed} failed");
if (args.Length == 2 && args[0] == "--report")
{
    string path = Path.GetFullPath(args[1]); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed, failed, scope = "Synthetic HTTP fixtures; no hosted Auth writes or emails; no Windows UI acceptance", tests = results }, new JsonSerializerOptions { WriteIndented = true }));
}
return failed == 0 ? 0 : 1;

sealed class Clock : TimeProvider { public DateTimeOffset Now = new(2026, 11, 2, 0, 0, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }
sealed record Call(string Path, string Method, string Body, string? Bearer, string? Key);
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{ protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handler(request, ct); }
sealed class Fixture : IDisposable
{
    public const string Origin = "https://auth.example.invalid", Email = "learner@example.invalid", Password = "TEST_registration_password_42!";
    public static readonly Guid User = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public readonly Clock Clock = new(); public readonly List<Call> Calls = [];
    public string Settings = "{\"external\":{\"email\":true},\"disable_signup\":false,\"mailer_autoconfirm\":false}";
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Handle;
    public HttpClient Http { get; } public RegistrationClient Client { get; }
    public Fixture()
    {
        Http = new(new Handler(async (request, ct) =>
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add(new(request.RequestUri!.PathAndQuery, request.Method.Method, body, request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("apikey", out var keys) ? keys.Single() : null));
            return Handle is null ? Default(request) : await Handle(request, ct);
        }));
        Client = new(Http, new("fixture", Origin, "sb_publishable_fixture"), new DesktopNetworkOptions { RetryDelay = TimeSpan.Zero }, Clock);
    }
    public Task Create() => Client.CreateAsync(" " + Email + " ", Password, Password);
    public AuthResponse Session() => new("fixture-access", "fixture-refresh", 3600, new(User, Email));
    public HttpResponseMessage Default(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/auth/v1/settings" => Raw(Settings),
        "/auth/v1/signup" => Json(new { id = User, email = Email, email_confirmed_at = (DateTimeOffset?)null }),
        "/auth/v1/resend" => Json(new { }),
        "/auth/v1/verify" => Json(Session()),
        "/auth/v1/user" => Json(new { id = User, email = Email, email_confirmed_at = Clock.Now }),
        "/auth/v1/logout" => new(HttpStatusCode.NoContent),
        _ => throw new Exception("Unexpected request")
    };
    public static HttpResponseMessage Json(object value) => Raw(JsonSerializer.Serialize(value, Wire.Json));
    public static HttpResponseMessage Raw(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    public static HttpResponseMessage Error(string value, int status) => new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(new { error_code = value, message = "Do not display provider details" }), Encoding.UTF8, "application/json") };
    public void Dispose() { Client.Dispose(); Http.Dispose(); }
}
