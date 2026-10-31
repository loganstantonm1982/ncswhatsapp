using System.Net;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Api;
using Ncs.Connect.Core;

int passed = 0, failed = 0;
var results = new List<object>();
void Check(bool ok) { if (!ok) throw new Exception("Assertion failed"); }
async Task Reject(string code, Func<Task> work, int? status = null)
{
    try { await work(); }
    catch (ConnectException ex) { Check(ex.Code == code && (status is null || ex.Status == status)); return; }
    throw new Exception("Expected rejection: " + code);
}
async Task Test(string name, Func<Task> work)
{
    try { await work(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; results.Add(new { name, passed = false }); Console.WriteLine("FAIL " + name + ": " + ex.GetType().Name); }
}

await Test("Factor listing uses the authenticated user endpoint and only public credentials", async () =>
{
    using var f = await Fixture.Create();
    var status = await f.Session.MfaStatusAsync();
    Check(status.Factors.Length == 1 && !status.IsAal2 && status.HasVerifiedFactor);
    Check(f.Calls.Single().Path == "/auth/v1/user" && f.Calls[0].Method == "GET");
    Check(f.Calls[0].Auth == Fixture.Token(Fixture.User, "aal1") && f.Calls[0].ApiKey == "sb_publishable_fixture");
});
await Test("AAL2 is recognized only for the current session identity", async () =>
{
    using var f = await Fixture.Create(aal: "aal2"); Check((await f.Session.MfaStatusAsync()).IsAal2);
    using var other = await Fixture.Create(access: Fixture.Token(Fixture.Other, "aal2"));
    Check(!(await other.Session.MfaStatusAsync()).IsAal2);
});
await Test("Absent factors and missing AAL remain unenrolled and low assurance", async () =>
{
    using var f = await Fixture.Create(access: Fixture.Token(Fixture.User, null));
    f.Handle = (_, _) => Task.FromResult(Fixture.Json(new { id = Fixture.User }));
    var s = await f.Session.MfaStatusAsync(); Check(s.Factors.Length == 0 && !s.HasVerifiedFactor && !s.IsAal2);
});
await Test("Malformed and oversized token hints fail closed without changing authentication", async () =>
{
    foreach (string token in new[] { "fixture-access", "a.!.c", "a." + Fixture.B64("null") + ".c", new string('a', 32769) })
    {
        using var f = await Fixture.Create(access: token);
        Check(!(await f.Session.MfaStatusAsync()).IsAal2 && await f.Session.AccessTokenAsync() == token);
    }
});
await Test("Factor responses cannot substitute another user's identity", async () =>
{
    using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(new { id = Fixture.Other, factors = Array.Empty<object>() }));
    await Reject("MFA_UNAVAILABLE", () => f.Session.MfaStatusAsync());
});
await Test("Duplicate, malformed and null factors are rejected", async () =>
{
    foreach (object[] factors in new[] { new object[] { Fixture.Factor(), Fixture.Factor() },
        new object[] { Fixture.Factor(status: "unexpected") }, new object[] { null! },
        new object[] { Fixture.Factor(id: Guid.Empty) } })
    {
        using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(new { id = Fixture.User, factors }));
        await Reject("MFA_UNAVAILABLE", () => f.Session.MfaStatusAsync());
    }
});
await Test("TOTP enrollment uses one explicit POST and returns a redacted setup object", async () =>
{
    using var f = await Fixture.Create(); var enrollment = await f.Session.EnrollTotpAsync();
    Check(enrollment.Id == Fixture.FactorId && enrollment.Secret == Fixture.SetupValue);
    Check(!enrollment.ToString().Contains(Fixture.SetupValue));
    var call = f.Calls.Single(); using var body = JsonDocument.Parse(call.Body);
    Check(call.Path == "/auth/v1/factors" && call.Method == "POST" && body.RootElement.GetProperty("factor_type").GetString() == "totp");
    Check(body.RootElement.GetProperty("issuer").GetString() == "NCS Connect");
});
await Test("Enrollment rejects missing secrets, wrong types and invalid factor IDs", async () =>
{
    foreach (object response in new object[] { new { id = Fixture.FactorId, type = "phone" },
        new { id = Guid.Empty, type = "totp", totp = new { secret = Fixture.SetupValue } },
        new { id = Fixture.FactorId, type = "totp", totp = new { secret = "invalid" } },
        new { id = Fixture.FactorId, type = "totp" } })
    {
        using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(response));
        await Reject("MFA_UNAVAILABLE", () => f.Session.EnrollTotpAsync());
    }
});
await Test("A challenge binds its factor ID and parses the UNIX-second expiry", async () =>
{
    using var f = await Fixture.Create(); var challenge = await f.Session.ChallengeTotpAsync(Fixture.FactorId);
    Check(challenge.FactorId == Fixture.FactorId && challenge.Id == Fixture.ChallengeId && challenge.ExpiresAt == f.Clock.Now.AddMinutes(5));
    Check(f.Calls.Single().Path.EndsWith("/challenge") && f.Calls[0].Method == "POST");
});
await Test("Expired or malformed challenges cannot be used", async () =>
{
    foreach (var response in new[] { new { id = Fixture.ChallengeId, type = "totp", expires_at = 1L },
        new { id = Guid.Empty, type = "totp", expires_at = 4102444800L },
        new { id = Fixture.ChallengeId, type = "phone", expires_at = 4102444800L },
        new { id = Fixture.ChallengeId, type = "totp", expires_at = long.MaxValue } })
    {
        using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(response));
        await Reject("MFA_UNAVAILABLE", () => f.Session.ChallengeTotpAsync(Fixture.FactorId));
    }
});
await Test("Only six ASCII digits reach the verification endpoint", async () =>
{
    using var f = await Fixture.Create();
    foreach (string code in new[] { "", "12345", "1234567", "１２３４５６", "12 456", "abcdef" })
        await Reject("MFA_CODE_INVALID", () => f.Session.VerifyTotpAsync(f.Challenge, code));
    Check(f.Calls.Count == 0);
});
await Test("Empty IDs and expired local challenges cause no HTTP request", async () =>
{
    using var f = await Fixture.Create();
    await Reject("MFA_FACTOR_UNAVAILABLE", () => f.Session.ChallengeTotpAsync(Guid.Empty));
    await Reject("MFA_FACTOR_UNAVAILABLE", () => f.Session.RemoveUnverifiedTotpAsync(Guid.Empty));
    await Reject("MFA_CHALLENGE_EXPIRED", () => f.Session.VerifyTotpAsync(f.Challenge with { ExpiresAt = f.Clock.Now }, "123456"));
    await Reject("MFA_CHALLENGE_EXPIRED", () => f.Session.VerifyTotpAsync(f.Challenge with { Id = Guid.Empty }, "123456"));
    Check(f.Calls.Count == 0);
});
await Test("Successful verification replaces both tokens and the next API call uses AAL2", async () =>
{
    using var f = await Fixture.Create(); await f.Session.VerifyTotpAsync(f.Challenge, "123456");
    Check(await f.Session.AccessTokenAsync() == Fixture.Token(Fixture.User, "aal2"));
    f.Handle = (_, _) => Task.FromResult(Fixture.Json(new AdminAccess(true)));
    Check((await new AdministrationClient(f.Http, new Uri("https://ncs.example.invalid/"), f.Session).AccessAsync()).IsAdmin);
    Check(f.Calls[^1].Auth == Fixture.Token(Fixture.User, "aal2") && f.Calls[^1].ApiKey is null);
});
await Test("The next refresh uses the rotated MFA refresh token", async () =>
{
    using var f = await Fixture.Create(); await f.Session.VerifyTotpAsync(f.Challenge, "123456"); f.Calls.Clear();
    f.Clock.Now = f.Clock.Now.AddHours(2);
    await f.Session.AccessTokenAsync();
    using var body = JsonDocument.Parse(f.Calls.Single().Body);
    Check(body.RootElement.GetProperty("refresh_token").GetString() == "new-refresh");
});
await Test("Wrong-user, low-assurance and incomplete verification responses preserve the old session", async () =>
{
    foreach (var result in new[] { Fixture.Auth(Fixture.Other, "aal2"), Fixture.Auth(Fixture.User, "aal1"),
        Fixture.Auth(Fixture.User, "aal2") with { AccessToken = Fixture.Token(Fixture.Other, "aal2") },
        Fixture.Auth(Fixture.User, "aal2") with { RefreshToken = "" }, Fixture.Auth(Fixture.User, "aal2") with { ExpiresIn = 0 } })
    {
        using var f = await Fixture.Create(); string before = await f.Session.AccessTokenAsync();
        f.Handle = (_, _) => Task.FromResult(Fixture.Json(result));
        await Reject("MFA_UNAVAILABLE", () => f.Session.VerifyTotpAsync(f.Challenge, "123456"));
        Check(await f.Session.AccessTokenAsync() == before);
    }
});
await Test("A rejected code maps to a safe error and keeps the password-authenticated session", async () =>
{
    using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Error("mfa_verification_failed", 422));
    await Reject("MFA_CODE_INVALID", () => f.Session.VerifyTotpAsync(f.Challenge, "123456"), 422);
    Check(f.Session.User?.Id == Fixture.User && f.Calls.Count == 1);
});
await Test("Rate limits are reported without automatic OTP resubmission", async () =>
{
    using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Error("over_request_rate_limit", 429));
    await Reject("MFA_TRY_LATER", () => f.Session.VerifyTotpAsync(f.Challenge, "123456"), 429); Check(f.Calls.Count == 1);
});
await Test("Enrollment, challenge and verify are attempted once after transport failures", async () =>
{
    foreach (int mode in Enumerable.Range(0, 3))
    {
        using var f = await Fixture.Create(); f.Handle = (_, _) => throw new HttpRequestException(HttpRequestError.NameResolutionError, "fixture failure");
        await Reject("NETWORK", () => mode == 0 ? f.Session.EnrollTotpAsync() : mode == 1 ?
            f.Session.ChallengeTotpAsync(Fixture.FactorId) : f.Session.VerifyTotpAsync(f.Challenge, "123456"));
        Check(f.Calls.Count == 1 && f.Session.User is not null);
    }
});
await Test("A safe factor-list GET recovers from a bounded transient failure", async () =>
{
    using var f = await Fixture.Create(); int reads = 0;
    f.Handle = (_, _) => { if (++reads < 3) throw new HttpRequestException(HttpRequestError.NameResolutionError, "fixture failure"); return Task.FromResult(f.UserResponse()); };
    Check((await f.Session.MfaStatusAsync()).Factors.Length == 1 && reads == 3);
});
await Test("A cancelled verification is not converted to a network error or retried", async () =>
{
    using var f = await Fixture.Create(); using var cancel = new CancellationTokenSource(); cancel.Cancel();
    bool rejected = false; try { await f.Session.VerifyTotpAsync(f.Challenge, "123456", cancel.Token); } catch (OperationCanceledException) { rejected = true; }
    Check(rejected && f.Calls.Count == 0);
});
await Test("A late successful verification cannot recreate a signed-out session", async () =>
{
    using var f = await Fixture.Create(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Handle = async (r, _) => { if (r.RequestUri!.AbsolutePath.EndsWith("/verify")) { entered.SetResult(); await release.Task; return Fixture.Json(Fixture.Auth(Fixture.User, "aal2")); } return Fixture.Json(new { }); };
    var verify = f.Session.VerifyTotpAsync(f.Challenge, "123456"); await entered.Task;
    await f.Session.SignOutAsync(); release.SetResult(); await Reject("AUTH_REQUIRED", () => verify);
    Check(f.Session.User is null); await Reject("AUTH_REQUIRED", () => f.Session.AccessTokenAsync());
});
await Test("Concurrent access waits for MFA rotation instead of returning the old token", async () =>
{
    using var f = await Fixture.Create(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    f.Handle = async (_, _) => { entered.SetResult(); await release.Task; return Fixture.Json(Fixture.Auth(Fixture.User, "aal2")); };
    var verify = f.Session.VerifyTotpAsync(f.Challenge, "123456"); await entered.Task;
    var accesses = Enumerable.Range(0, 12).Select(_ => f.Session.AccessTokenAsync()).ToArray();
    Check(accesses.All(t => !t.IsCompleted)); release.SetResult(); await verify;
    Check((await Task.WhenAll(accesses)).All(t => t == Fixture.Token(Fixture.User, "aal2")) && f.Calls.Count == 1);
});
await Test("Unverified cleanup rechecks the account before issuing one DELETE", async () =>
{
    using var f = await Fixture.Create(); f.Unverified = true;
    await f.Session.RemoveUnverifiedTotpAsync(Fixture.FactorId);
    Check(f.Calls.Count == 2 && f.Calls[0].Method == "GET" && f.Calls[1].Method == "DELETE");
});
await Test("Verified factors cannot be removed by the abandoned-setup cleanup", async () =>
{
    using var f = await Fixture.Create(); await Reject("MFA_FACTOR_UNAVAILABLE", () => f.Session.RemoveUnverifiedTotpAsync(Fixture.FactorId));
    Check(f.Calls.Count == 1 && f.Calls[0].Method == "GET");
});
await Test("Cleanup DELETE failures are not automatically retried", async () =>
{
    using var f = await Fixture.Create(); f.Unverified = true;
    f.Handle = (r, _) => r.Method == HttpMethod.Get ? Task.FromResult(f.UserResponse()) : throw new HttpRequestException("fixture failure");
    await Reject("NETWORK", () => f.Session.RemoveUnverifiedTotpAsync(Fixture.FactorId));
    Check(f.Calls.Count(c => c.Method == "DELETE") == 1);
});
await Test("Signed-out sessions cannot list, enroll, challenge, verify or discard factors", async () =>
{
    using var f = await Fixture.Create(); await f.Session.SignOutAsync(); f.Calls.Clear();
    await Reject("AUTH_REQUIRED", () => f.Session.MfaStatusAsync()); await Reject("AUTH_REQUIRED", () => f.Session.EnrollTotpAsync());
    await Reject("AUTH_REQUIRED", () => f.Session.ChallengeTotpAsync(Fixture.FactorId));
    await Reject("AUTH_REQUIRED", () => f.Session.VerifyTotpAsync(f.Challenge, "123456"));
    await Reject("AUTH_REQUIRED", () => f.Session.RemoveUnverifiedTotpAsync(Fixture.FactorId)); Check(f.Calls.Count == 0);
});
await Test("Disabled TOTP and insufficient assurance have distinct user-action errors", async () =>
{
    foreach (var pair in new[] { ("mfa_totp_enroll_not_enabled", "MFA_DISABLED"), ("insufficient_aal", "ADMIN_MFA_REQUIRED"),
        ("mfa_challenge_expired", "MFA_CHALLENGE_EXPIRED"), ("mfa_factor_name_conflict", "MFA_SETUP_PENDING") })
    {
        using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Error(pair.Item1, 403));
        await Reject(pair.Item2, () => f.Session.EnrollTotpAsync());
    }
});
await Test("Authentication response string formatting does not expose either token", () =>
{
    var response = Fixture.Auth(Fixture.User, "aal2");
    Check(!response.ToString().Contains(response.AccessToken) && !response.ToString().Contains(response.RefreshToken)); return Task.CompletedTask;
});
await Test("Database maps the real MFA gate error to 403 while forwarding only the operator JWT", async () =>
{
    using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(new { message = "ADMIN_MFA_REQUIRED", code = "42501" }, 403));
    var db = new Database(f.Http, new("https://auth.example.invalid", "sb_publishable_fixture", "sb_secret_fixture"));
    await Reject("ADMIN_MFA_REQUIRED", () => db.UserRpcAsync<object>("ncs_platform_customers", new { }, "fixture-access", default), 403);
    Check(f.Calls.Single().Auth == "fixture-access" && f.Calls[0].ApiKey == "sb_publishable_fixture");
});
await Test("Administration preserves the MFA-required code for a caller with a password-only session", async () =>
{
    using var f = await Fixture.Create(); f.Handle = (_, _) => Task.FromResult(Fixture.Json(new { code = "ADMIN_MFA_REQUIRED" }, 403));
    var client = new AdministrationClient(f.Http, new Uri("https://ncs.example.invalid"), f.Session);
    await Reject("ADMIN_MFA_REQUIRED", () => client.CustomersAsync(), 403); Check(f.Calls.Count == 1);
});

Console.WriteLine($"TOTAL {passed} passed; {failed} failed");
if (args is ["--report", var report])
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
    await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new { suite = "account-security-client-and-database-mapping", passed, failed,
        environment = System.Runtime.InteropServices.RuntimeInformation.OSDescription, results }, new JsonSerializerOptions { WriteIndented = true }));
}
return failed == 0 ? 0 : 1;

sealed class Clock : TimeProvider
{
    public DateTimeOffset Now = DateTimeOffset.Parse("2026-10-31T00:00:00Z");
    public override DateTimeOffset GetUtcNow() => Now;
}
sealed record Call(string Path, string Method, string Body, string? Auth, string? ApiKey);
sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
}
sealed class Fixture : IDisposable
{
    public static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Other = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid FactorId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid ChallengeId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    // Synthetic deterministic TOTP material, never a live account enrollment.
    public const string SetupValue = "JBSWY3DPEHPK3PXP";
    public Clock Clock = new();
    public List<Call> Calls = [];
    public bool Unverified;
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? Handle;
    public HttpClient Http { get; }
    public SupabaseSession Session { get; }
    public TotpChallenge Challenge => new(ChallengeId, FactorId, Clock.Now.AddMinutes(5));
    private Fixture(string aal, string? access)
    {
        Http = new(new Handler(async (request, ct) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add(new(path, request.Method.Method, body, request.Headers.Authorization?.Parameter,
                request.Headers.TryGetValues("apikey", out var keys) ? keys.Single() : null));
            if (Handle is not null) return await Handle(request, ct);
            if (path.EndsWith("/token")) return Json(request.RequestUri.Query.Contains("refresh_token") ?
                Auth(User, "aal2") : Auth(User, aal) with { AccessToken = access ?? Token(User, aal) });
            if (path.EndsWith("/user")) return UserResponse();
            if (path.EndsWith("/challenge")) return Json(new { id = ChallengeId, type = "totp", expires_at = Clock.Now.AddMinutes(5).ToUnixTimeSeconds() });
            if (path.EndsWith("/verify")) return Json(Auth(User, "aal2"));
            if (request.Method == HttpMethod.Delete) return Json(new { id = FactorId });
            return Json(new { id = FactorId, type = "totp", totp = new { secret = SetupValue } });
        }));
        Session = new(Http, new("fixture", "https://auth.example.invalid", "sb_publishable_fixture"),
            new DesktopNetworkOptions { RetryDelay = TimeSpan.Zero, AttemptTimeout = TimeSpan.FromSeconds(2) }, Clock);
    }
    public HttpResponseMessage UserResponse() => Json(new { id = User, factors = new[] { Factor(status: Unverified ? "unverified" : "verified") } });
    public static MfaFactor Factor(Guid? id = null, string status = "verified") => new(id ?? FactorId, "totp", status, "NCS Connect");
    public static AuthResponse Auth(Guid user, string aal) => new(Token(user, aal), aal == "aal2" ? "new-refresh" : "fixture-refresh", 3600, new(user, "fixture@example.invalid"));
    public static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    // Fixture shape only; these tokens are not accepted by real JWT verification.
    public static string Token(Guid user, string? aal) => B64("{\"alg\":\"ES256\"}") + "." + B64(JsonSerializer.Serialize(new { sub = user, aal })) + ".fixture-signature";
    public static HttpResponseMessage Json(object body, int status = 200) => new((HttpStatusCode)status) { Content = new StringContent(JsonSerializer.Serialize(body, Wire.Json), Encoding.UTF8, "application/json") };
    public static HttpResponseMessage Error(string code, int status) => Json(new { error_code = code, message = "fixture provider detail must not reach UI" }, status);
    public static async Task<Fixture> Create(string aal = "aal1", string? access = null)
    {
        var fixture = new Fixture(aal, access); await fixture.Session.SignInAsync("fixture@example.invalid", "fixture-password", default);
        fixture.Calls.Clear(); return fixture;
    }
    public void Dispose() => Http.Dispose();
}
