using System.Net;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

int passed = 0, failed = 0; var results = new List<object>();
void Check(bool ok) { if (!ok) throw new Exception("Assertion failed"); }
async Task Reject(string code, Func<Task> work)
{
    try { await work(); }
    catch (ConnectException e) { Check(e.Code == code); return; }
    throw new Exception("Expected rejection: " + code);
}
async Task Test(string name, Func<Task> work)
{
    try { await work(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception e) { failed++; results.Add(new { name, passed = false }); Console.WriteLine("FAIL " + name + ": " + e.GetType().Name); }
}

await Test("Reset email uses only the publishable key and does not establish a session", async () =>
{
    using var f = new Fixture(); await f.Client.RequestCodeAsync(" " + Fixture.Email + " ");
    var call = f.Calls.Single(); using var body = JsonDocument.Parse(call.Body);
    Check(call.Path == "/auth/v1/recover" && call.Method == "POST" && call.Bearer is null && call.Key == "sb_publishable_fixture");
    Check(body.RootElement.GetProperty("email").GetString() == Fixture.Email && body.RootElement.EnumerateObject().Count() == 1);
    Check(f.Client.Stage == PasswordRecoveryStage.AwaitingCode);
});
await Test("Nonexistent-account responses remain indistinguishable from accepted reset requests", async () =>
{
    using var f = new Fixture(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(new { }));
    await f.Client.RequestCodeAsync("unknown@example.invalid"); Check(f.Client.Stage == PasswordRecoveryStage.AwaitingCode);
});
await Test("Invalid email formats never reach the network", async () =>
{
    using var f = new Fixture();
    foreach (string email in new[] { "", "no-at-sign", "User <x@example.invalid>", "x\r\n@example.invalid", new string('a', 255) + "@example.invalid" })
        await Reject("RECOVERY_EMAIL_INVALID", () => f.Client.RequestCodeAsync(email));
    Check(f.Calls.Count == 0);
});
await Test("Plaintext origins and server-secret configuration are rejected before recovery", async () =>
{
    using var f = new Fixture();
    foreach (var config in new[] { new PublicConfiguration("fixture", "http://remote.example.invalid", "sb_publishable_fixture"),
        new PublicConfiguration("fixture", Fixture.Origin, "sb_secret_fixture") })
        await Reject("SERVER_CONFIG_INVALID", () => { _ = new PasswordRecoveryClient(f.Http, config); return Task.CompletedTask; });
});
await Test("Concurrent send clicks create a single email request during cooldown", async () =>
{
    using var f = new Fixture();
    var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ => { try { await f.Client.RequestCodeAsync(Fixture.Email); return true; } catch (ConnectException) { return false; } }));
    Check(attempts.Count(x => x) == 1 && f.Calls.Count == 1);
});
await Test("A manual resend is allowed after the cooldown with the same address", async () =>
{
    using var f = new Fixture(); await f.Request(); f.Clock.Now = f.Clock.Now.AddSeconds(61); await f.Request(); Check(f.Calls.Count == 2);
});
await Test("An address cannot be silently changed in an existing recovery flow", async () =>
{
    using var f = new Fixture(); await f.Request(); f.Clock.Now = f.Clock.Now.AddSeconds(61);
    await Reject("RECOVERY_RESTART", () => f.Client.RequestCodeAsync("other@example.invalid")); Check(f.Calls.Count == 1);
});
await Test("A lost send response is attempted once and leaves an explicit email-code step", async () =>
{
    using var f = new Fixture(); f.Handle = (_, _) => throw new HttpRequestException("fixture failure");
    await Reject("NETWORK", () => f.Request()); Check(f.Calls.Count == 1 && f.Client.Stage == PasswordRecoveryStage.AwaitingCode);
});
await Test("Provider rate limits respect Retry-After without automatic resending", async () =>
{
    using var f = new Fixture(); f.Handle = (_, _) => { var r = Fixture.Error("over_email_send_rate_limit", 429); r.Headers.RetryAfter = new(TimeSpan.FromSeconds(180)); return Task.FromResult(r); };
    await Reject("RECOVERY_TRY_LATER", () => f.Request()); f.Clock.Now = f.Clock.Now.AddSeconds(61);
    await Reject("RECOVERY_TRY_LATER", () => f.Request()); Check(f.Calls.Count == 1 && f.Client.ResendAt == f.Clock.Now.AddSeconds(119));
});
await Test("Email delivery and CAPTCHA failures have safe actionable errors", async () =>
{
    foreach (var pair in new[] { ("email_address_not_authorized", "RECOVERY_EMAIL_UNAVAILABLE"), ("captcha_failed", "RECOVERY_CAPTCHA_REQUIRED") })
    {
        using var f = new Fixture(); f.Handle = (_, _) => Task.FromResult(Fixture.Error(pair.Item1, 400));
        await Reject(pair.Item2, () => f.Request());
    }
});
foreach (string code in new[] { "123456", "12345678", "1234567890", "00001234" })
    await Test("Email OTP length and leading zeros are preserved: " + (code.StartsWith('0') ? "leading zeros" : code.Length + " digits"), async () =>
    {
        using var f = new Fixture { ExpectedCode = code }; await f.Request(); await f.Client.VerifyCodeAsync(code);
        var verify = f.Calls.Single(x => x.Path == "/auth/v1/verify"); using var body = JsonDocument.Parse(verify.Body);
        Check(body.RootElement.GetProperty("token").GetString() == code && body.RootElement.GetProperty("type").GetString() == "recovery");
        Check(verify.Bearer is null && f.Client.Stage == PasswordRecoveryStage.Verified);
    });
await Test("Malformed OTP input does not reach the verification endpoint", async () =>
{
    using var f = new Fixture(); await f.Request();
    foreach (string code in new[] { "12345", "12345678901", "１２３４５６７８", "1234 678", "not-code" }) await Reject("RECOVERY_CODE_INVALID", () => f.Client.VerifyCodeAsync(code));
    Check(f.Calls.Count == 1);
});
await Test("Verification is unavailable before requesting an email", async () =>
{
    using var f = new Fixture(); await Reject("RECOVERY_RESTART", () => f.Client.VerifyCodeAsync(f.ExpectedCode)); Check(f.Calls.Count == 0);
});
await Test("A rejected or expired code stays in the code-entry stage", async () =>
{
    using var f = new Fixture(); await f.Request(); await Reject("RECOVERY_CODE_INVALID", () => f.Client.VerifyCodeAsync("87654321"));
    Check(f.Client.Stage == PasswordRecoveryStage.AwaitingCode && f.Calls.Count == 2);
});
await Test("Verification is not automatically repeated after a transport failure", async () =>
{
    using var f = new Fixture(); await f.Request(); f.Handle = (_, _) => throw new HttpRequestException("fixture failure");
    await Reject("NETWORK", () => f.Client.VerifyCodeAsync(f.ExpectedCode)); Check(f.Calls.Count(x => x.Path.EndsWith("/verify")) == 1);
});
foreach (string mode in new[] { "wrong-email", "wrong-user", "wrong-sub", "wrong-issuer", "wrong-audience", "service-role", "no-otp-proof", "expired-proof", "opaque-token", "empty-refresh", "bad-expiry" })
    await Test("Invalid recovery-session response is rejected: " + mode, async () =>
    {
        using var f = new Fixture { ProofMode = mode }; await f.Request();
        await Reject("RECOVERY_UNAVAILABLE", () => f.Client.VerifyCodeAsync(f.ExpectedCode)); Check(f.Client.Stage == PasswordRecoveryStage.AwaitingCode);
        await Reject("RECOVERY_VERIFY_FIRST", () => f.Change()); Check(f.PasswordWrites == 0);
    });
await Test("Password mutation requires a verified recovery session", async () =>
{
    using var f = new Fixture(); await Reject("RECOVERY_VERIFY_FIRST", () => f.Change()); Check(f.PasswordWrites == 0);
});
await Test("Blank or mismatching new passwords are rejected without mutation", async () =>
{
    using var f = new Fixture(); await f.Verify();
    await Reject("RECOVERY_PASSWORD_INVALID", () => f.Client.ChangePasswordAsync(" ", " "));
    await Reject("RECOVERY_PASSWORD_MISMATCH", () => f.Client.ChangePasswordAsync(Fixture.NewPassword, "different")); Check(f.PasswordWrites == 0);
});
await Test("The update sends only a password, using the recovered user's token", async () =>
{
    using var f = new Fixture(); await f.Verify(); var result = await f.Change();
    var call = f.Calls.Single(x => x.Method == "PUT"); using var body = JsonDocument.Parse(call.Body);
    Check(body.RootElement.EnumerateObject().Count() == 1 && body.RootElement.GetProperty("password").GetString() == Fixture.NewPassword);
    Check(call.Bearer == f.LowToken && call.Key == "sb_publishable_fixture" && result.PasswordChanged && result.GlobalSignOutConfirmed);
    Check(f.Client.Stage == PasswordRecoveryStage.Completed && f.GlobalLogouts == 1 && f.LocalLogouts == 1);
});
await Test("A completed flow cannot change the password a second time", async () =>
{
    using var f = new Fixture(); await f.Verify(); await f.Change(); await Reject("RECOVERY_VERIFY_FIRST", () => f.Change()); Check(f.PasswordWrites == 1);
});
await Test("Accounts with verified MFA cannot change a password at AAL1", async () =>
{
    using var f = new Fixture { HasMfa = true }; await f.Verify(); await Reject("RECOVERY_MFA_REQUIRED", () => f.Change()); Check(f.PasswordWrites == 0);
});
await Test("Email recovery plus the existing TOTP permits the password change at AAL2", async () =>
{
    using var f = new Fixture { HasMfa = true }; await f.Verify();
    var challenge = await f.Client.SecondFactor.ChallengeTotpAsync(Fixture.Factor);
    await f.Client.SecondFactor.VerifyTotpAsync(challenge, "123456");
    var result = await f.Change(); Check(result.PasswordChanged && f.Calls.Single(x => x.Method == "PUT").Bearer == f.HighToken);
});
await Test("Recovery cannot enroll or remove authenticator factors", async () =>
{
    using var f = new Fixture(); await f.Verify(); int before = f.Calls.Count;
    await Reject("RECOVERY_FACTOR_MANAGEMENT_DENIED", () => f.Client.SecondFactor.EnrollTotpAsync());
    await Reject("RECOVERY_FACTOR_MANAGEMENT_DENIED", () => f.Client.SecondFactor.RemoveUnverifiedTotpAsync(Fixture.Factor));
    Check(f.Calls.Count == before);
});
await Test("Recovery does not expose a normal login session or bearer-token API", () =>
{
    Check(!typeof(PasswordRecoveryClient).GetProperties().Any(p => p.PropertyType == typeof(SupabaseSession)));
    Check(!typeof(PasswordRecoveryClient).GetMethods().Any(m => m.Name == "AccessTokenAsync")); return Task.CompletedTask;
});
await Test("Expiring the short recovery window prevents mutation even with a longer JWT lifetime", async () =>
{
    using var f = new Fixture(); await f.Verify(); f.Clock.Now = f.Clock.Now.AddMinutes(11);
    await Reject("RECOVERY_SESSION_EXPIRED", () => f.Change()); Check(f.PasswordWrites == 0);
});
await Test("MFA reads fail closed before any password mutation on network failure", async () =>
{
    using var f = new Fixture(); await f.Verify(); f.Handle = (_, _) => throw new HttpRequestException("fixture failure");
    await Reject("NETWORK", () => f.Change()); Check(f.PasswordWrites == 0 && f.Client.Stage == PasswordRecoveryStage.Verified);
});
foreach (var pair in new[] { ("weak_password", "RECOVERY_PASSWORD_WEAK"), ("same_password", "RECOVERY_PASSWORD_SAME"), ("insufficient_aal", "RECOVERY_MFA_REQUIRED") })
    await Test("Explicit rejected updates preserve a controlled retry: " + pair.Item1, async () =>
    {
        using var f = new Fixture { UpdateError = pair.Item1 }; await f.Verify();
        await Reject(pair.Item2, () => f.Change()); Check(f.PasswordWrites == 1 && f.Client.Stage == PasswordRecoveryStage.Verified);
    });
await Test("A password rate limit prevents an immediate second PUT", async () =>
{
    using var f = new Fixture { UpdateError = "rate-limit" }; await f.Verify();
    await Reject("RECOVERY_TRY_LATER", () => f.Change()); await Reject("RECOVERY_TRY_LATER", () => f.Change()); Check(f.PasswordWrites == 1);
});
foreach (string mode in new[] { "network", "timeout", "server-error", "bad-json", "wrong-user", "missing-user" })
    await Test("An uncertain update is attempted once and cannot be blindly retried: " + mode, async () =>
    {
        using var f = new Fixture { UpdateError = mode }; await f.Verify();
        await Reject("RECOVERY_RESULT_UNCERTAIN", () => f.Change());
        Check(f.Client.Stage == PasswordRecoveryStage.Uncertain && f.PasswordWrites == 1);
        await Reject("RECOVERY_RESULT_UNCERTAIN", () => f.Change()); Check(f.PasswordWrites == 1);
    });
await Test("A logout failure cannot turn a confirmed password change into a failed password update", async () =>
{
    using var f = new Fixture { GlobalLogoutFails = true }; await f.Verify(); var result = await f.Change();
    Check(result.PasswordChanged && !result.GlobalSignOutConfirmed && f.Client.Stage == PasswordRecoveryStage.Completed && f.PasswordWrites == 1);
});
await Test("Concurrent change clicks result in one password mutation", async () =>
{
    using var f = new Fixture(); await f.Verify();
    var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ => { try { await f.Change(); return true; } catch (ConnectException) { return false; } }));
    Check(outcomes.Count(x => x) == 1 && f.PasswordWrites == 1);
});
await Test("Closing before any action prevents network requests", async () =>
{
    using var f = new Fixture(); await f.Client.CloseAsync(); bool cancelled = false;
    try { await f.Request(); } catch (OperationCanceledException) { cancelled = true; } catch (ConnectException) { cancelled = true; }
    Check(cancelled && f.Calls.Count == 0 && f.Client.Stage == PasswordRecoveryStage.Closed);
});
await Test("Closing during verification cannot recreate a recovery session", async () =>
{
    using var f = new Fixture(); await f.Request();
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Handle = async (_, _) => { entered.SetResult(); await release.Task; return Fixture.Json(f.Auth()); };
    var pending = f.Client.VerifyCodeAsync(f.ExpectedCode); await entered.Task; await f.Client.CloseAsync(); release.SetResult();
    try { await pending; } catch (ConnectException) { } catch (OperationCanceledException) { }
    Check(f.Client.Stage == PasswordRecoveryStage.Closed && f.PasswordWrites == 0);
});
await Test("Closing an in-flight update does not resurrect the flow or claim certainty", async () =>
{
    using var f = new Fixture(); await f.Verify();
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Handle = async (r, _) => { if (r.Method == HttpMethod.Put) { entered.SetResult(); await release.Task; return Fixture.Json(new AuthUser(Fixture.User, Fixture.Email)); } return f.Default(r); };
    var pending = f.Change(); await entered.Task; await f.Client.CloseAsync(); release.SetResult();
    await Reject("RECOVERY_RESULT_UNCERTAIN", () => pending); Check(f.Client.Stage == PasswordRecoveryStage.Closed && f.PasswordWrites == 1);
});
await Test("A second-factor read requires email verification first", async () =>
{
    using var f = new Fixture(); await Reject("RECOVERY_VERIFY_FIRST", () => f.Client.SecondFactor.MfaStatusAsync()); Check(f.Calls.Count == 0);
});
await Test("Provider messages and response credentials do not enter controlled errors or string formatting", async () =>
{
    using var f = new Fixture(); f.Handle = (_, _) => Task.FromResult(Fixture.Error("unexpected", 400));
    try { await f.Request(); } catch (ConnectException e) { Check(!e.ToString().Contains(Fixture.PrivateDetail)); }
    Check(!f.Client.ToString()!.Contains(Fixture.Email));
});

Console.WriteLine($"TOTAL {passed} passed; {failed} failed");
if (args is ["--report", var report])
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
    await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new { suite = "Email OTP recovery synthetic HTTP tests; not hosted or Windows acceptance", passed, failed, results }, new JsonSerializerOptions { WriteIndented = true }));
}
return failed == 0 ? 0 : 1;

sealed class Clock : TimeProvider
{
    public DateTimeOffset Now = DateTimeOffset.Parse("2026-11-01T00:00:00Z");
    public override DateTimeOffset GetUtcNow() => Now;
}
sealed record Call(string Path, string Method, string Body, string? Bearer, string? Key);
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
}
sealed class Fixture : IDisposable
{
    public const string Origin = "https://auth.example.invalid", Email = "recovery@example.invalid", NewPassword = "TEST_NEW_PASSWORD", PrivateDetail = "TEST_PRIVATE_PROVIDER_DETAIL";
    public static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111"), Other = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        Factor = Guid.Parse("33333333-3333-3333-3333-333333333333"), Challenge = Guid.Parse("44444444-4444-4444-4444-444444444444");
    public Clock Clock = new();
    public List<Call> Calls = [];
    public string ExpectedCode = "12345678", ProofMode = "", UpdateError = "";
    public bool HasMfa, GlobalLogoutFails;
    public int PasswordWrites, GlobalLogouts, LocalLogouts;
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Handle;
    public HttpClient Http { get; }
    public PasswordRecoveryClient Client { get; }
    public string LowToken { get; private set; } = "";
    public string HighToken { get; private set; } = "";
    public Fixture()
    {
        Http = new(new Handler(async (request, ct) =>
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
            Calls.Add(new(request.RequestUri!.AbsolutePath, request.Method.Method, body, request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("apikey", out var keys) ? keys.Single() : null));
            if (request.Method == HttpMethod.Put) PasswordWrites++;
            return Handle is not null ? await Handle(request, ct) : Default(request);
        }));
        Client = new(Http, new("fixture", Origin, "sb_publishable_fixture"), new DesktopNetworkOptions { RetryDelay = TimeSpan.Zero, AttemptTimeout = TimeSpan.FromSeconds(2) }, Clock);
    }
    public Task Request() => Client.RequestCodeAsync(Email);
    public async Task Verify() { await Request(); await Client.VerifyCodeAsync(ExpectedCode); }
    public Task<PasswordRecoveryResult> Change() => Client.ChangePasswordAsync(NewPassword, NewPassword);
    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public AuthResponse Auth(string aal = "aal1")
    {
        string proofMethod = "otp";
        if (ProofMode == "no-otp-proof") proofMethod = "password";
        var claims = new { iss = ProofMode == "wrong-issuer" ? "https://wrong.example.invalid/auth/v1" : Origin + "/auth/v1",
            sub = ProofMode == "wrong-sub" ? Other : User, aud = ProofMode == "wrong-audience" ? "other" : "authenticated",
            role = ProofMode == "service-role" ? "service_role" : "authenticated", exp = Clock.Now.AddHours(ProofMode == "expired-proof" ? -1 : 1).ToUnixTimeSeconds(), aal,
            amr = new[] { new { method = proofMethod } } };
        string access = ProofMode == "opaque-token" ? "fixture-access" : B64("{\"alg\":\"ES256\"}") + "." + B64(JsonSerializer.Serialize(claims)) + ".fixture-signature";
        if (aal == "aal1") LowToken = access; else HighToken = access;
        return new(access, ProofMode == "empty-refresh" ? "" : "fixture-refresh", ProofMode == "bad-expiry" ? 0 : 3600,
            new(ProofMode == "wrong-user" ? Other : User, ProofMode == "wrong-email" ? "other@example.invalid" : Email));
    }
    public HttpResponseMessage Default(HttpRequestMessage request)
    {
        string path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/recover")) return Json(new { });
        if (path.EndsWith("/logout"))
        {
            if (request.RequestUri.Query == "?scope=global") { GlobalLogouts++; return Json(new { }, GlobalLogoutFails ? 503 : 200); }
            if (request.RequestUri.Query == "?scope=local") { LocalLogouts++; return Json(new { }); }
            throw new Exception("Unexpected logout scope");
        }
        if (path.EndsWith("/verify") && !path.Contains("/factors/"))
        {
            using var body = JsonDocument.Parse(Calls[^1].Body);
            if (body.RootElement.GetProperty("type").GetString() != "recovery") throw new Exception("Incorrect verification type");
            return body.RootElement.GetProperty("token").GetString() == ExpectedCode ? Json(Auth()) : Error("otp_expired", 403);
        }
        if (path.Contains("/factors/"))
        {
            if (path.EndsWith("/challenge")) return Json(new { id = Challenge, type = "totp", expires_at = Clock.Now.AddMinutes(5).ToUnixTimeSeconds() });
            if (path.EndsWith("/verify")) return Json(Auth("aal2"));
            throw new Exception("Unexpected factor mutation");
        }
        if (path.EndsWith("/user") && request.Method == HttpMethod.Get)
            return Json(new { id = User, factors = HasMfa ? new[] { new MfaFactor(Factor, "totp", "verified", "NCS Connect") } : [] });
        if (path.EndsWith("/user") && request.Method == HttpMethod.Put)
        {
            if (UpdateError == "network") throw new HttpRequestException("fixture failure");
            if (UpdateError == "timeout") throw new TaskCanceledException("fixture deadline");
            if (UpdateError == "server-error") return Error("unexpected", 503);
            if (UpdateError == "bad-json") return new(HttpStatusCode.OK) { Content = new StringContent("{bad") };
            if (UpdateError == "wrong-user") return Json(new AuthUser(Other, Email));
            if (UpdateError == "missing-user") return Json(new { });
            if (UpdateError.Length > 0) return Error(UpdateError, UpdateError == "rate-limit" ? 429 : 422);
            return Json(new AuthUser(User, Email));
        }
        throw new Exception("Unexpected request");
    }
    public static HttpResponseMessage Json(object value, int status = 200) => new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(value, Wire.Json), Encoding.UTF8, "application/json") };
    public static HttpResponseMessage Error(string code, int status) => Json(new { error_code = code, message = PrivateDetail }, status);
    public void Dispose() => Http.Dispose();
}
