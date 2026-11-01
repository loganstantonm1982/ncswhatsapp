using System.Net;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

namespace Ncs.Connect.Checks;

internal static class MfaLiveSelfTests
{
    internal static async Task<int> RunAsync()
    {
        int passed = 0, failed = 0; var results = new List<object>();
        void Check(bool ok) { if (!ok) throw new Exception("Control assertion failed"); }
        async Task Test(string name, Func<Task> work)
        {
            try { await work(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
            catch (Exception error) { failed++; results.Add(new { name, passed = false }); Console.WriteLine("FAIL " + name + ": " + error.GetType().Name); }
        }
        async Task<(MfaLiveReport Report, Backend Backend)> Run(string mode = "ok", string code = "123456", bool cancel = false)
        {
            var backend = new Backend(mode);
            using var http = new HttpClient(backend) { Timeout = TimeSpan.FromSeconds(2) };
            using var stop = new CancellationTokenSource();
            var report = await new MfaLiveCheck(http).RunAsync(Backend.EmailA, Backend.PasswordA, Backend.EmailB, Backend.PasswordB, ct =>
            {
                backend.Prompts++;
                backend.NegativeReadsAtPrompt = backend.NegativeReads;
                if (cancel) { stop.Cancel(); ct.ThrowIfCancellationRequested(); }
                return Task.FromResult(code);
            }, stop.Token);
            return (report, backend);
        }
        await Test("All 22 live controls complete with no business writes or Meta requests", async () =>
        {
            var (r, b) = await Run(); Check(r.Success && r.Completed && r.Passed == 22 && r.Failed == 0);
            Check(b.Logins == 2 && b.Logouts == 2 && b.Challenges == 1 && b.Verifications == 1 && b.UnexpectedWrites == 0);
            Check(b.Prompts == 1 && b.NegativeReadsAtPrompt == 6 && !r.CommercialAcceptanceComplete);
        });
        await Test("An unexpected authentication origin stops before passwords are submitted", async () =>
        { var (r, b) = await Run("wrong-origin"); Check(!r.Success && b.Logins == 0 && b.Prompts == 0); });
        await Test("A server secret masquerading as a publishable key stops before login", async () =>
        { var (r, b) = await Run("secret-key-config"); Check(!r.Success && b.Logins == 0); });
        await Test("The same account entered twice is not A/B evidence", async () =>
        { var (r, b) = await Run("same-user"); Check(!r.Success && r.Failed == 1 && b.Prompts == 0); });
        await Test("Missing A admin role fails the positive identity control", async () =>
        { var (r, b) = await Run("not-admin"); Check(r.Results.Any(x => x.Name == "A_ADMIN_ROLE_AAL1" && !x.Passed) && b.Prompts == 0); });
        await Test("An administrator entered as B fails the non-admin control", async () =>
        { var (r, b) = await Run("b-admin"); Check(r.Results.Any(x => x.Name == "B_NOT_ADMIN" && !x.Passed) && b.Prompts == 0); });
        await Test("An already-elevated password response cannot stand in for an AAL1 test", async () =>
        { var (r, b) = await Run("password-aal2"); Check(r.Results.Any(x => x.Name == "A_VERIFIED_TOTP_AAL1" && !x.Passed) && b.Prompts == 0); });
        await Test("An unverified TOTP cannot be enrolled or verified by the checker", async () =>
        { var (r, b) = await Run("unverified"); Check(!r.Success && b.Prompts == 0 && b.Challenges == 0 && b.UnexpectedWrites == 0); });
        await Test("Ambiguous TOTP selection stops without challenging an arbitrary factor", async () =>
        { var (r, b) = await Run("ambiguous"); Check(!r.Success && b.Prompts == 0 && b.Challenges == 0); });
        await Test("An existing uniquely named NCS factor is selected among other factors", async () =>
        { var (r, b) = await Run("preferred"); Check(r.Success && b.LastFactor == Backend.SecondFactor); });
        foreach (var target in new[] { "api-customer", "api-keys", "api-orders", "db-customer", "db-keys", "db-orders" })
            await Test("Detects password-only privilege exposure: " + target, async () =>
            { var (r, b) = await Run("low-" + target); Check(!r.Success && !r.Completed && r.Failed == 1 && b.Prompts == 0); });
        await Test("An HTTP 401 cannot masquerade as the installed MFA gate", async () =>
        { var (r, b) = await Run("low-unauthorized"); Check(!r.Success && b.Prompts == 0); });
        await Test("An outage is not evidence that MFA authorization works", async () =>
        { var (r, b) = await Run("low-outage"); Check(!r.Success && b.Prompts == 0); });
        await Test("A generic database permission failure cannot masquerade as ADMIN_MFA_REQUIRED", async () =>
        { var (r, b) = await Run("wrong-db-code"); Check(!r.Success && b.Prompts == 0); });
        foreach (var target in new[] { "api-customer", "api-keys", "api-orders", "db-customer", "db-keys", "db-orders" })
            await Test("Requires the matching positive AAL2 control: " + target, async () =>
            { var (r, b) = await Run("high-" + target); Check(!r.Success && !r.Completed && r.Failed == 1 && b.Verifications == 1); });
        await Test("A customer response with the wrong ID is rejected even with HTTP 200", async () =>
        { var (r, _) = await Run("wrong-customer-id"); Check(!r.Success && r.Results.Any(x => x.Name == "AAL2_API_CUSTOMER_ALLOWED" && !x.Passed)); });
        await Test("A malformed HTTP 200 page does not pass a successful-read control", async () =>
        { var (r, _) = await Run("malformed-page"); Check(!r.Success && r.Results.Any(x => x.Name == "AAL2_API_KEYS_ALLOWED" && !x.Passed)); });
        await Test("An old password token remains blocked after a different token is elevated", async () =>
        { var (r, _) = await Run("old-low-leak"); Check(!r.Success && r.Results.Any(x => x.Name == "OLD_AAL1_API_DENIED" && !x.Passed)); });
        await Test("A revoked old password token is also a valid denied-access result", async () =>
        { var (r, _) = await Run("old-low-revoked"); Check(r.Success); });
        foreach (var target in new[] { "b-api", "b-db", "anon-api", "anon-db" })
            await Test("Detects non-admin or anonymous exposure: " + target, async () =>
            { var (r, _) = await Run(target + "-leak"); Check(!r.Success && !r.Completed && r.Failed == 1); });
        await Test("Invalid OTP input is rejected before creating a challenge", async () =>
        { var (r, b) = await Run(code: "１２３４５６"); Check(!r.Success && b.Challenges == 0 && b.Verifications == 0); });
        await Test("A wrong six-digit code fails once without automatic resubmission", async () =>
        { var (r, b) = await Run(code: "654321"); Check(!r.Success && b.Challenges == 1 && b.Verifications == 1 && r.Results.Any(x => x.Detail == "MFA_CODE_INVALID")); });
        await Test("A verification rate limit fails without resubmission", async () =>
        { var (r, b) = await Run("verify-rate-limit"); Check(!r.Success && b.Verifications == 1 && r.Results.Any(x => x.Detail == "MFA_TRY_LATER")); });
        await Test("A lost verification response is not blindly replayed", async () =>
        { var (r, b) = await Run("verify-network"); Check(!r.Success && b.Verifications == 1 && b.Logouts == 2); });
        await Test("A verification response still at AAL1 does not count as success", async () =>
        { var (r, b) = await Run("verify-low"); Check(!r.Success && b.Verifications == 1); });
        await Test("Cancellation at the OTP prompt produces incomplete evidence and closes only local sessions", async () =>
        { var (r, b) = await Run(cancel: true); Check(!r.Success && !r.Completed && b.Verifications == 0 && b.Logouts == 2 && r.Results.Any(x => x.Detail == "CANCELLED")); });
        await Test("Response bodies, credentials, IDs and factor secrets never enter a report", async () =>
        {
            foreach (string mode in new[] { "ok", "wrong-db-code", "provider-secret-error", "cleanup-provider-secret" })
            {
                var (r, _) = await Run(mode); string json = JsonSerializer.Serialize(r);
                foreach (string hidden in new[] { Backend.EmailA, Backend.EmailB, Backend.PasswordA, Backend.PasswordB,
                    Backend.TokenA1, Backend.TokenA2, Backend.TokenB, Backend.PrivateBody, Backend.A.ToString("D") }) Check(!json.Contains(hidden, StringComparison.Ordinal));
                Check(!JsonSerializer.Serialize(r.Results).Contains("123456", StringComparison.Ordinal));
            }
        });
        await Test("Unexpected cleanup errors are sanitized and cannot escape as a successful result", async () =>
        { var (r, b) = await Run("cleanup-provider-secret"); Check(!r.Success && !r.Completed && r.Failed == 2 && b.Logouts == 2); });
        await Test("Missing or duplicate evidence cannot be marked successful", () =>
        {
            var r = new MfaLiveReport { Completed = true }; Check(!r.Success);
            for (int i = 0; i < 22; i++) r.Add("same", true, "fixture"); Check(!r.Success); return Task.CompletedTask;
        });
        await Test("Empty credentials stop before any HTTP login", async () =>
        {
            using var b = new Backend("ok"); using var http = new HttpClient(b);
            var r = await new MfaLiveCheck(http).RunAsync(Backend.EmailA, "", Backend.EmailB, Backend.PasswordB, _ => Task.FromResult("123456"));
            Check(!r.Success && b.Logins == 0 && b.Challenges == 0);
        });
        Console.WriteLine($"MFA SELFTEST TOTAL {passed} passed; {failed} failed");
        string folder = Path.Combine(Directory.GetCurrentDirectory(), "validation", "mfa-api-check-20261101");
        try
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "self-tests.json"), JsonSerializer.Serialize(new
            { suite = "MFA checker self-tests using synthetic HttpMessageHandler responses; not live Supabase evidence", passed, failed, results }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine("Chua luu duoc bao cao self-test."); }
        return failed == 0 ? 0 : 1;
    }

    private sealed class Backend(string mode) : HttpMessageHandler
    {
        internal const string EmailA = "admin-mfa@example.invalid", EmailB = "buyer-mfa@example.invalid";
        internal const string PasswordA = "TEST_PASSWORD_A", PasswordB = "TEST_PASSWORD_B", PrivateBody = "TEST_PRIVATE_PROVIDER_VALUE";
        internal static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111"), B = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Factor = Guid.Parse("33333333-3333-3333-3333-333333333333"), SecondFactor = Guid.Parse("55555555-5555-5555-5555-555555555555"),
            Challenge = Guid.Parse("44444444-4444-4444-4444-444444444444");
        private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        private static string Token(Guid user, string aal) => B64("{\"alg\":\"ES256\"}") + "." + B64(JsonSerializer.Serialize(new { sub = user, aal })) + ".fixture-signature";
        internal static readonly string TokenA1 = Token(A, "aal1"), TokenA2 = Token(A, "aal2"), TokenB = Token(B, "aal1");
        internal int Logins, Logouts, Challenges, Verifications, UnexpectedWrites, Prompts, NegativeReads, NegativeReadsAtPrompt;
        internal Guid LastFactor;
        private bool elevated;
        private static HttpResponseMessage Json(object body, int status = 200) => new((HttpStatusCode)status)
        { Content = new StringContent(JsonSerializer.Serialize(body, Wire.Json), Encoding.UTF8, "application/json") };
        private static HttpResponseMessage Deny(string code, bool database, int status = 403) => database ? Json(new { message = code, code = "42501", details = PrivateBody }, status) : Json(new { code, details = PrivateBody }, status);
        private static HttpResponseMessage Positive(string kind, bool wrongId = false, bool malformed = false) => kind == "customer" ? Json(new { id = wrongId ? B : A, private_data = PrivateBody }) :
            malformed ? Json(new { unexpected = true }) : Json(new { items = Array.Empty<object>(), next_cursor = (Guid?)null, private_data = PrivateBody });
        private MfaFactor[] Factors() => mode switch
        {
            "ambiguous" => [new(Factor, "totp", "verified", "Other one"), new(SecondFactor, "totp", "verified", "Other two")],
            "preferred" => [new(Factor, "totp", "verified", "Other"), new(SecondFactor, "totp", "verified", "NCS Connect")],
            _ => [new(Factor, "totp", mode == "unverified" ? "unverified" : "verified", "NCS Connect")]
        };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); var uri = request.RequestUri!; string path = uri.AbsolutePath;
            if (!(uri.Host == "localhost" && uri.Port == 5081) && !(uri.Host == new Uri(IsolationCheck.ExpectedSupabase).Host && uri.Port == 443))
            { UnexpectedWrites++; throw new InvalidOperationException("Unexpected origin"); }
            string? token = request.Headers.Authorization?.Parameter;
            if (path == "/api/config") return Json(new PublicConfiguration("NCS Connect", mode == "wrong-origin" ? "https://wrong.example.invalid" : IsolationCheck.ExpectedSupabase,
                mode == "secret-key-config" ? "sb_secret_fixture" : "sb_publishable_fixture"));
            if (path == "/auth/v1/token")
            {
                CheckMethod(HttpMethod.Post); Logins++;
                if (uri.Query != "?grant_type=password") throw new InvalidOperationException("Unexpected refresh");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                bool isA = body.RootElement.GetProperty("email").GetString() == EmailA;
                return Json(new AuthResponse(isA ? mode == "password-aal2" ? TokenA2 : TokenA1 : TokenB, "fixture-refresh", 3600,
                    new(isA || mode == "same-user" ? A : B, isA ? EmailA : EmailB)));
            }
            if (path == "/auth/v1/logout")
            { CheckMethod(HttpMethod.Post); if (uri.Query != "?scope=local") throw new InvalidOperationException("Non-local logout"); Logouts++; if (mode == "cleanup-provider-secret") throw new InvalidOperationException(PrivateBody); return Json(new { }); }
            if (path == "/auth/v1/user")
            { CheckMethod(HttpMethod.Get); return Json(new { id = A, factors = Factors() }); }
            if (path.StartsWith("/auth/v1/factors/", StringComparison.Ordinal))
            {
                CheckMethod(HttpMethod.Post); LastFactor = Guid.Parse(path.Split('/')[4]);
                if (path.EndsWith("/challenge"))
                { Challenges++; return Json(new { id = Challenge, type = "totp", expires_at = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds() }); }
                if (path.EndsWith("/verify"))
                {
                    Verifications++;
                    if (mode == "verify-network") throw new HttpRequestException("fixture network failure");
                    if (mode == "verify-rate-limit") return Json(new { error_code = "over_request_rate_limit" }, 429);
                    if (mode == "provider-secret-error") return Json(new { error_code = PrivateBody, message = PrivateBody }, 400);
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                    if (body.RootElement.GetProperty("code").GetString() != "123456") return Json(new { error_code = "mfa_verification_failed", message = PrivateBody }, 422);
                    elevated = true;
                    return Json(new AuthResponse(mode == "verify-low" ? TokenA1 : TokenA2, "new-refresh", 3600, new(A, EmailA)));
                }
                UnexpectedWrites++; throw new InvalidOperationException("Unexpected factor mutation");
            }
            bool database = path.StartsWith("/rest/v1/rpc/", StringComparison.Ordinal);
            if (database)
            {
                CheckMethod(HttpMethod.Post);
                if (request.Headers.GetValues("apikey").Single() != "sb_publishable_fixture") throw new InvalidOperationException("Invalid database key");
                if (path is not ("/rest/v1/rpc/ncs_platform_customer" or "/rest/v1/rpc/ncs_platform_activation_keys" or "/rest/v1/rpc/ncs_platform_orders"))
                { UnexpectedWrites++; throw new InvalidOperationException("Unexpected RPC"); }
            }
            else CheckMethod(HttpMethod.Get);
            if (path == "/api/admin/access")
                return token == TokenB ? Json(new AdminAccess(mode == "b-admin")) : Json(new AdminAccess(mode != "not-admin"));
            string kind = path.Contains("activation-keys", StringComparison.Ordinal) || path.Contains("activation_keys", StringComparison.Ordinal) ? "keys" : path.Contains("orders", StringComparison.Ordinal) ? "orders" : "customer";
            string channel = database ? "db" : "api";
            if (token == TokenA1)
            {
                NegativeReads++;
                if (elevated && mode == "old-low-leak") return Positive(kind);
                if (elevated && mode == "old-low-revoked") return Deny("AUTH_REQUIRED", database, 401);
                if (mode == "low-" + channel + "-" + kind) return Positive(kind);
                if (!database && mode == "low-unauthorized") return Deny("AUTH_REQUIRED", false, 401);
                if (!database && mode == "low-outage") return Deny("DATA_SERVICE_UNAVAILABLE", false, 503);
                return Deny(database && mode == "wrong-db-code" ? PrivateBody : "ADMIN_MFA_REQUIRED", database);
            }
            if (token == TokenA2)
            {
                if (mode == "high-" + channel + "-" + kind) return Deny("DATA_SERVICE_UNAVAILABLE", database, 503);
                return Positive(kind, mode == "wrong-customer-id", mode == "malformed-page" && !database && kind == "keys");
            }
            if (token == TokenB) return mode == "b-" + channel + "-leak" ? Positive(kind) : Deny("ADMIN_REQUIRED", database);
            return mode == "anon-" + channel + "-leak" ? Positive(kind) : database ? Deny("42501", true) : new HttpResponseMessage(HttpStatusCode.Unauthorized);

            void CheckMethod(HttpMethod expected)
            { if (request.Method != expected) { UnexpectedWrites++; throw new InvalidOperationException("Unexpected method"); } }
        }
    }
}
