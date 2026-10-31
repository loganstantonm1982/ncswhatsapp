using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;

namespace Ncs.Connect.Checks;

internal static class SelfTests
{
    internal static async Task<int> RunAsync()
    {
        int passed = 0, failed = 0;
        async Task Test(string name, Func<Task> work)
        {
            try { await work(); passed++; Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
        }
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        async Task<(IsolationReport Report, Backend Backend)> Run(string scenario)
        {
            var backend = new Backend(scenario);
            using var http = new HttpClient(backend) { Timeout = TimeSpan.FromSeconds(2) };
            var report = await new IsolationCheck(http).RunAsync(Backend.EmailA, Backend.PasswordA, Backend.EmailB, Backend.PasswordB, default);
            return (report, backend);
        }
        await Test("Successful controls and all read-isolation checks pass", async () =>
        {
            var (r, b) = await Run("ok");
            Check(r.Success && r.Completed && r.Passed == 9 && r.Failed == 0, "All nine checks must complete");
            Check(b.Logins == 2 && b.LocalLogouts == 2, "Only the two newly created sessions are signed out locally");
            Check(b.UnexpectedMutations == 0 && b.MetaRequests == 0, "No account mutation or Meta request is permitted");
        });
        await Test("Unexpected Supabase origin stops before credential submission", async () =>
        {
            var (r, b) = await Run("wrong-origin");
            Check(!r.Success && !r.Completed && b.Logins == 0 && r.Failed == 1, "Untrusted authentication origin was used");
        });
        await Test("The same user entered as A and B is not an isolation pass", async () =>
        {
            var (r, _) = await Run("same-user");
            Check(!r.Success && !r.Completed && r.Results.Any(x => x.Detail == "TWO_DISTINCT_USERS_REQUIRED"), "Same-user check was accepted");
        });
        await Test("Missing owner connection cannot produce a false cross-user pass", async () =>
        {
            var (r, _) = await Run("missing-target");
            Check(!r.Success && !r.Completed && r.Results.Any(x => x.Name == "OWNER_A_CONTROL" && !x.Passed), "Positive control was skipped");
        });
        await Test("Missing owner webhook cannot produce a false access-denial pass", async () =>
        {
            var (r, _) = await Run("missing-owner-webhook");
            Check(!r.Success && !r.Completed && r.Results.Any(x => x.Name == "OWNER_A_WEBHOOK_CONTROL" && !x.Passed), "Owner webhook control was skipped");
        });
        await Test("Unauthenticated B cannot masquerade as an isolated customer", async () =>
        {
            var (r, _) = await Run("b-unauthorized");
            Check(!r.Success && !r.Completed && r.Results.Any(x => x.Name == "B_CONNECTION_LIST" && !x.Passed), "HTTP 401 counted as an empty authenticated list");
        });
        foreach (var pair in new[]
        {
            ("list-leak", "B_CONNECTION_LIST"), ("webhook-leak", "B_KNOWN_ID_WEBHOOK"),
            ("database-leak", "B_DIRECT_SUPABASE_READ"), ("rpc-leak", "B_SERVICE_RPC_DENIED"),
            ("anonymous-leak", "ANONYMOUS_API_DENIED"), ("anonymous-database-leak", "ANONYMOUS_DIRECT_DATABASE_DENIED")
        })
            await Test("Detects exposure: " + pair.Item2, async () =>
            {
                var (r, _) = await Run(pair.Item1);
                Check(!r.Success && r.Results.Any(x => x.Name == pair.Item2 && !x.Passed), "An exposure was accepted");
            });
        await Test("A database outage is a failed check, not proof of isolation", async () =>
        {
            var (r, _) = await Run("database-outage");
            Check(!r.Success && !r.Completed && r.Results.Any(x => x.Name == "B_DIRECT_SUPABASE_READ" && !x.Passed), "HTTP 503 counted as isolation");
        });
        await Test("Reports omit credentials, emails, webhook secrets and response bodies", async () =>
        {
            foreach (string scenario in new[] { "ok", "webhook-leak", "rpc-leak" })
            {
                var (r, _) = await Run(scenario);
                string json = JsonSerializer.Serialize(r);
                foreach (string hidden in new[] { Backend.PasswordA, Backend.PasswordB, Backend.EmailA, Backend.EmailB, Backend.TokenA, Backend.TokenB, Backend.WebhookSecret, Backend.SecretCipher })
                    Check(!json.Contains(hidden, StringComparison.Ordinal), "Report contains sensitive fixture data");
            }
        });
        Console.WriteLine($"SELFTEST TOTAL {passed} passed; {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    private sealed class Backend(string scenario) : HttpMessageHandler
    {
        public const string EmailA = "email-a-do-not-log@example.invalid", EmailB = "email-b-do-not-log@example.invalid";
        public const string PasswordA = "password-a-do-not-log", PasswordB = "password-b-do-not-log";
        public const string TokenA = "token-a-do-not-log", TokenB = "token-b-do-not-log";
        public const string WebhookSecret = "webhook-secret-do-not-log", SecretCipher = "ciphertext-do-not-log";
        private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111"), B = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private const string Connection = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
        public int Logins, LocalLogouts, UnexpectedMutations, MetaRequests;
        private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(value, Wire.Json), Encoding.UTF8, "application/json") };
        private static object[] Connections() => [new { id = Connection, phone_number_id = IsolationCheck.TargetPhoneId }];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            string path = uri.AbsolutePath;
            string? token = request.Headers.Authorization?.Parameter;
            bool userA = token == TokenA, userB = token == TokenB;
            if (uri.Host == "graph.facebook.com") { MetaRequests++; throw new InvalidOperationException("Unexpected Meta request"); }
            if (path == "/api/config") return Json(new PublicConfiguration("NCS Connect", scenario == "wrong-origin" ? "https://attacker.example.invalid" : IsolationCheck.ExpectedSupabase, "sb_publishable_fixture"));
            if (path == "/auth/v1/token")
            {
                Logins++;
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                bool isA = body.RootElement.GetProperty("email").GetString() == EmailA;
                return Json(new { access_token = isA ? TokenA : TokenB, refresh_token = "fixture-refresh", expires_in = 3600,
                    user = new { id = isA || scenario == "same-user" ? A : B, email = isA ? EmailA : EmailB } });
            }
            if (path == "/auth/v1/logout")
            {
                if (uri.Query != "?scope=local") throw new InvalidOperationException("Logout must have local scope");
                LocalLogouts++;
                return Json(new { });
            }
            bool rpc = path == "/rest/v1/rpc/ncs_get_app_secrets";
            if (request.Method != HttpMethod.Get && !(rpc && request.Method == HttpMethod.Post))
            { UnexpectedMutations++; throw new InvalidOperationException("Unexpected mutation"); }
            if (path == "/api/connections")
            {
                if (!userA && !userB) return scenario == "anonymous-leak" ? Json(Connections()) : Json(new { code = "AUTH_REQUIRED" }, HttpStatusCode.Unauthorized);
                if (userA) return Json(scenario == "missing-target" ? [] : Connections());
                if (scenario == "b-unauthorized") return Json(new { code = "AUTH_REQUIRED" }, HttpStatusCode.Unauthorized);
                return Json(scenario == "list-leak" ? Connections() : []);
            }
            if (path == "/api/connections/" + Connection + "/webhook")
            {
                if ((userA && scenario != "missing-owner-webhook") || (userB && scenario == "webhook-leak"))
                    return Json(new WebhookConfiguration("https://localhost:5081/webhooks/whatsapp/1868453041008802", WebhookSecret));
                return Json(new { code = "CONNECTION_UNAVAILABLE" }, HttpStatusCode.NotFound);
            }
            if (path == "/rest/v1/ncs_connections")
            {
                if (request.Headers.GetValues("apikey").Single() != "sb_publishable_fixture") throw new InvalidOperationException("Invalid database key");
                if (!userA && !userB) return scenario == "anonymous-database-leak" ? Json(Connections()) : Json(new { code = "42501" }, HttpStatusCode.Unauthorized);
                if (!userB) throw new InvalidOperationException("Invalid database credentials");
                if (scenario == "database-outage") return Json(new { code = "SERVICE_UNAVAILABLE" }, HttpStatusCode.ServiceUnavailable);
                return Json(scenario == "database-leak" ? Connections() : []);
            }
            if (rpc) return scenario == "rpc-leak" ? Json(new { secret_cipher = SecretCipher }) : Json(new { code = "42501" }, HttpStatusCode.Forbidden);
            return Json(new { code = "NOT_FOUND" }, HttpStatusCode.NotFound);
        }
    }
}
