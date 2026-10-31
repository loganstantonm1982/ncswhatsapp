using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;
using Ncs.Connect.Desktop;

int passed = 0, failed = 0, skipped = 0; var results = new List<object>();
async Task Test(string name, Func<Task> test)
{
    try { await test(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception e) { failed++; results.Add(new { name, passed = false, error = e.Message }); Console.WriteLine("FAIL " + name + ": " + e.Message); }
}
static void Check(bool yes) { if (!yes) throw new Exception("Assertion failed"); }
static async Task Reject(Func<Task> work, string code)
{
    try { await work(); } catch (ConnectException e) { Check(e.Code == code); return; }
    throw new Exception("Expected rejection was not observed");
}
Guid actor = Guid.Parse("11111111-1111-1111-1111-111111111111"), buyer = Guid.Parse("22222222-2222-2222-2222-222222222222");
var issue = new IssueActivationKey(Guid.NewGuid(), ActivationKeyCode.Generate(), 3, "development", 30, buyer, "Fixture order");
var redeem = new RedeemActivationKey(Guid.NewGuid(), issue.Key);
async Task<(ActivationKeyClient Client, Backend Handler, HttpClient Http)> Client(string mode = "ok")
{
    var handler = new Backend(mode, issue); var http = new HttpClient(handler);
    var session = new SupabaseSession(http, new("fixture", "https://auth.example.invalid", "sb_publishable_fixture"));
    await session.SignInAsync("admin@example.invalid", "fixture-password", default);
    return (new(http, new("https://api.example.invalid/"), session), handler, http);
}
await Test("Generated codes contain 256 random bits, the correct alphabet and no duplicates in a fixture sample", () =>
{
    var values = Enumerable.Range(0, 256).Select(_ => ActivationKeyCode.Generate()).ToArray();
    Check(values.Distinct().Count() == values.Length && values.All(v => v.Length == 76 && ActivationKeyCode.Normalize(v).Length == 68)); return Task.CompletedTask;
});
await Test("Lower-case, hyphen and ASCII whitespace normalization preserves the code", () =>
{ Check(ActivationKeyCode.Normalize(" \t" + issue.Key.ToLowerInvariant() + "\r\n") == issue.Key.Replace("-", "")); return Task.CompletedTask; });
await Test("Malformed, oversized, nonhex and Unicode lookalike codes are rejected", async () =>
{
    foreach (var bad in new[] { "", "NCSC-test", new string('A', 201), "NCSC" + new string('G', 64), "ＮCSC" + new string('A', 64), "NCSC" + new string('A', 63) })
        await Reject(() => { ActivationKeyCode.Normalize(bad); return Task.CompletedTask; }, "KEY_INPUT_INVALID");
});
await Test("Invalid days, target identifiers, plans and reasons are rejected", async () =>
{
    foreach (var bad in new[] { issue with { Id = Guid.Empty }, issue with { Days = 0 }, issue with { Days = 3651 }, issue with { ClaimDays = 0 },
        issue with { ClaimDays = 3651 }, issue with { RestrictedCustomerId = Guid.Empty }, issue with { PlanCode = "Bad Plan" }, issue with { PlanCode = "1bad" },
        issue with { Note = "" }, issue with { Note = new string('x', 501) }, issue with { Note = " untrimmed" } })
        await Reject(() => { ActivationKeyCode.Validate(bad); return Task.CompletedTask; }, "KEY_INPUT_INVALID");
});
await Test("Secret-bearing request string formatting redacts the full code", () =>
{ Check(!issue.ToString().Contains(issue.Key) && !redeem.ToString().Contains(issue.Key) && issue.ToString().Contains("REDACTED")); return Task.CompletedTask; });
await Test("Issuance sends one immutable request with a user bearer token and no editable actor", async () =>
{
    var (c, h, http) = await Client(); using (http)
    {
        var result = await c.IssueAsync(issue); Check(result.Applied && result.Found && h.Posts == 1 && h.AuthChecked && !h.ApiKeySeen);
        using var body = JsonDocument.Parse(h.Bodies.Single()); Check(body.RootElement.GetProperty("id").GetGuid() == issue.Id && !body.RootElement.TryGetProperty("actor_id", out _));
    }
});
await Test("Read-only issuance recovery never issues a new key", async () =>
{
    var (c, h, http) = await Client(); using (http) { var r = await c.IssueAsync(issue, true); Check(r.Found && !r.Applied && h.LastPath!.EndsWith("/check")); }
});
await Test("An uncommitted issuance draft can be checked without claiming success", async () =>
{ var (c, _, http) = await Client("not-found"); using (http) { var r = await c.IssueAsync(issue, true); Check(!r.Found && !r.Applied && r.Key is null); } });
await Test("Issuance rejects mismatched target, issuer, suffix, terms and missing metadata", async () =>
{
    foreach (string mode in new[] { "wrong-target", "wrong-issuer", "wrong-suffix", "wrong-days", "wrong-plan", "missing-key" })
    { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.IssueAsync(issue), "SERVICE_UNAVAILABLE"); }
});
await Test("Contradictory read-only issuance responses fail closed", async () =>
{ var (c, _, http) = await Client("check-mutated"); using (http) await Reject(() => c.IssueAsync(issue, true), "SERVICE_UNAVAILABLE"); });
await Test("A timed-out issuance is attempted once; an explicit retry reuses exact bytes", async () =>
{
    var (c, h, http) = await Client("timeout-once"); using (http)
    {
        await Reject(() => c.IssueAsync(issue), "NETWORK"); Check(h.Posts == 1); var r = await c.IssueAsync(issue);
        Check(r.Found && !r.Applied && h.Posts == 2 && h.Bodies[0] == h.Bodies[1]);
    }
});
await Test("Issued-key pagination rejects missing items, duplicate IDs and inconsistent cursors", async () =>
{
    foreach (string mode in new[] { "missing-items", "duplicate-items", "wrong-cursor" })
    { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.ListAsync(), "SERVICE_UNAVAILABLE"); }
});
await Test("Valid issued-key metadata and paging use the declared GET endpoint", async () =>
{ var (c, h, http) = await Client(); using (http) { Check((await c.ListAsync(issue.Id)).Items.Length == 1 && h.LastPath!.Contains(issue.Id.ToString("D")) && h.Posts == 0); } });
await Test("Revocation is attempted once and must return the selected revoked key", async () =>
{
    var (c, h, http) = await Client(); using (http) { var r = await c.RevokeAsync(new(issue.Id, "Fixture revoke")); Check(r.Key.Status == "revoked" && h.Posts == 1); }
    var (bad, _, badHttp) = await Client("bad-revocation"); using (badHttp) await Reject(() => bad.RevokeAsync(new(issue.Id, "Fixture revoke")), "SERVICE_UNAVAILABLE");
});
await Test("Redemption uses a request ID, contains no supplied owner and is not automatically resent", async () =>
{
    var (c, h, http) = await Client("timeout-once"); using (http)
    {
        await Reject(() => c.RedeemAsync(redeem), "NETWORK"); Check(h.Posts == 1); var r = await c.RedeemAsync(redeem); Check(r.Succeeded && !r.Applied);
        Check(h.Bodies[0] == h.Bodies[1]); using var b = JsonDocument.Parse(h.Bodies[0]);
        Check(b.RootElement.GetProperty("client_request_id").GetGuid() == redeem.ClientRequestId && !b.RootElement.TryGetProperty("owner_id", out _));
    }
});
await Test("Successful redemption receipts must contain a valid server-derived subscription", async () =>
{ foreach (string mode in new[] { "missing-subscription", "bad-subscription" }) { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.RedeemAsync(redeem), "SERVICE_UNAVAILABLE"); } });
await Test("A terminal business rejection does not silently become another activation request", async () =>
{ var (c, h, http) = await Client("rejected"); using (http) { var r = await c.RedeemAsync(redeem); Check(!r.Succeeded && r.Code == "KEY_UNAVAILABLE" && h.Posts == 1); } });
await Test("Applied failures and unknown business result codes fail closed", async () =>
{ foreach (string mode in new[] { "applied-failure", "unknown-failure" }) { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.RedeemAsync(redeem), "SERVICE_UNAVAILABLE"); } });
await Test("Receipt lookup resolves completed work through a GET without another mutation", async () =>
{ var (c, h, http) = await Client(); using (http) { var r = await c.RedemptionStatusAsync(redeem.ClientRequestId); Check(r.Found && r.Result!.Succeeded && h.Posts == 0); } });
await Test("Inconsistent receipt lookup and a zero request ID are rejected", async () =>
{
    var (c, _, http) = await Client("bad-lookup"); using (http) { await Reject(() => c.RedemptionStatusAsync(redeem.ClientRequestId), "SERVICE_UNAVAILABLE"); await Reject(() => c.RedemptionStatusAsync(Guid.Empty), "KEY_INPUT_INVALID"); }
});
await Test("Cancellation uses the saved request and reports a terminal cancellation", async () =>
{ var (c, h, http) = await Client(); using (http) { var r = await c.RedeemAsync(redeem, true); Check(!r.Succeeded && r.Code == "KEY_REQUEST_CANCELLED" && h.Posts == 1 && h.LastPath!.EndsWith("/cancel")); } });
await Test("Authorization denial and rate-limit responses preserve their friendly error codes", async () =>
{ foreach (string mode in new[] { "denied", "rate" }) { var (c, h, http) = await Client(mode); using (http) { await Reject(() => c.IssueAsync(issue), mode == "denied" ? "ADMIN_REQUIRED" : "KEY_TRY_LATER"); Check(h.Posts == 1); } } });
await Test("Caller cancellation prevents network mutation", async () =>
{
    var (c, h, http) = await Client(); using (http) { using var stop = new CancellationTokenSource(); stop.Cancel(); try { await c.RedeemAsync(redeem, false, stop.Token); } catch (OperationCanceledException) { Check(h.Posts == 0); return; } throw new Exception("Caller cancellation ignored"); }
});
string temp = Path.Combine(Path.GetTempPath(), "ncs-key-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
using var protection = new FixtureProtection(); var server = new Uri("https://api.example.invalid/");
KeyOperationJournal<IssueActivationKey> IssueStore(string folder = "issue", Guid? user = null, Uri? host = null) => new(Path.Combine(temp, folder), host ?? server, user ?? actor, "key-issue", protection, x => x.Id, ActivationKeyCode.Validate);
KeyOperationJournal<RedeemActivationKey> RedeemStore(string folder = "redeem", Guid? user = null) => new(Path.Combine(temp, folder), server, user ?? buyer, "key-redeem", protection, x => x.ClientRequestId, ActivationKeyCode.Validate);
try
{
    await Test("An issuance draft survives reopen while the on-disk code remains encrypted", () =>
    {
        IssueStore().Save(issue); Check(IssueStore().Load() == issue); string path = Directory.GetFiles(Path.Combine(temp, "issue"), "*.bin").Single();
        string bytes = Encoding.UTF8.GetString(File.ReadAllBytes(path)); Check(!bytes.Contains(issue.Key) && !bytes.Contains(issue.Note)); return Task.CompletedTask;
    });
    await Test("A redemption draft survives reopen with the original request ID", () =>
    { RedeemStore().Save(redeem); Check(RedeemStore().Load() == redeem); return Task.CompletedTask; });
    await Test("A retry can save an identical draft but cannot overwrite a different outstanding operation", async () =>
    {
        IssueStore().Save(issue); await Reject(() => { IssueStore().Save(issue with { Id = Guid.NewGuid() }); return Task.CompletedTask; }, "KEY_PENDING");
        await Reject(() => { RedeemStore().Save(redeem with { Key = ActivationKeyCode.Generate() }); return Task.CompletedTask; }, "KEY_PENDING");
    });
    await Test("Clearing a draft requires its exact ID and never clears another operation", async () =>
    {
        await Reject(() => { RedeemStore().Clear(Guid.NewGuid()); return Task.CompletedTask; }, "KEY_PENDING"); Check(RedeemStore().Load() == redeem);
        RedeemStore().Clear(redeem.ClientRequestId); Check(RedeemStore().Load() is null);
    });
    await Test("Journals are partitioned by NCS account, origin and operation purpose", () =>
    {
        Check(IssueStore(user: buyer).Load() is null && IssueStore(host: new("https://other.example.invalid/")).Load() is null);
        Check(RedeemStore("issue", actor).Load() is null); return Task.CompletedTask;
    });
    await Test("Copying ciphertext into another account partition fails its envelope check", async () =>
    {
        IssueStore("copy-source").Save(issue); IssueStore("copy-target", buyer).Save(issue);
        File.Copy(Directory.GetFiles(Path.Combine(temp, "copy-source"), "*.bin").Single(), Directory.GetFiles(Path.Combine(temp, "copy-target"), "*.bin").Single(), true);
        await Reject(() => { IssueStore("copy-target", buyer).Load(); return Task.CompletedTask; }, "KEY_LOCAL_SAVE_FAILED");
    });
    await Test("Ciphertext corruption fails closed and is not silently overwritten", async () =>
    {
        IssueStore("corrupt").Save(issue); string path = Directory.GetFiles(Path.Combine(temp, "corrupt"), "*.bin").Single(); byte[] data = File.ReadAllBytes(path); data[^1] ^= 1; File.WriteAllBytes(path, data);
        await Reject(() => { IssueStore("corrupt").Load(); return Task.CompletedTask; }, "KEY_LOCAL_SAVE_FAILED");
        await Reject(() => { IssueStore("corrupt").Save(issue); return Task.CompletedTask; }, "KEY_LOCAL_SAVE_FAILED"); Check(data.SequenceEqual(File.ReadAllBytes(path)));
    });
    await Test("A process-style file lock prevents changes before modifying saved data", async () =>
    {
        IssueStore("locked").Save(issue); string path = Directory.GetFiles(Path.Combine(temp, "locked"), "*.lock").Single();
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Reject(() => { IssueStore("locked").Clear(issue.Id); return Task.CompletedTask; }, "KEY_LOCAL_SAVE_FAILED");
    });
    await Test("A protected-store write failure is reported before an operation can be sent", async () =>
    {
        string path = Path.Combine(temp, "not-a-directory"); File.WriteAllText(path, "fixture");
        await Reject(() => { new KeyOperationJournal<IssueActivationKey>(path, server, actor, "key-issue", protection, x => x.Id, ActivationKeyCode.Validate).Save(issue); return Task.CompletedTask; }, "KEY_LOCAL_SAVE_FAILED");
    });
    if (OperatingSystem.IsWindows())
    {
        await Test("Windows DPAPI actually protects and restores the saved operation", () =>
        {
            var native = new KeyOperationJournal<IssueActivationKey>(Path.Combine(temp, "native"), server, actor, "key-issue", new WindowsAdminJournalProtection(), x => x.Id, ActivationKeyCode.Validate);
            native.Save(issue); Check(native.Load() == issue); return Task.CompletedTask;
        });
        await Test("Windows DPAPI rejects damaged ciphertext", () =>
        {
            var native = new WindowsAdminJournalProtection(); byte[] blob = native.Protect(Encoding.UTF8.GetBytes("Fixture native key data")); blob[^1] ^= 1;
            try { native.Unprotect(blob); } catch (CryptographicException) { return Task.CompletedTask; } throw new Exception("DPAPI accepted damaged data");
        });
    }
    else { skipped = 2; Console.WriteLine("SKIP 2 native Windows DPAPI checks (requires Windows)"); }
}
finally { Directory.Delete(temp, true); }
string root = args.Length == 0 ? "." : args[0], output = Path.Combine(root, "validation", "activation-keys-20261030"); Directory.CreateDirectory(output);
await File.WriteAllTextAsync(Path.Combine(output, "client-journal-tests.json"), JsonSerializer.Serialize(new { passed, failed, skipped,
    nativeWindowsDpapiExecuted = OperatingSystem.IsWindows(), scope = "Actual .NET; controlled HTTP and real filesystem. AES-GCM fixture protects cross-platform journal tests; native DPAPI checks run only on Windows. WPF UI is separate.", results }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"TOTAL {passed} passed; {failed} failed"); return failed == 0 ? 0 : 1;

sealed class Backend(string mode, IssueActivationKey draft) : HttpMessageHandler
{
    public int Posts; public bool AuthChecked, ApiKeySeen; public string? LastPath; public List<string> Bodies = [];
    private static readonly SubscriptionView Active = new("active", "development", DateTimeOffset.Parse("2099-11-30T00:00:00Z"), DateTimeOffset.Parse("2026-10-30T00:00:00Z"), true, true);
    private ActivationKeyView Key(string status = "available") => new(draft.Id, ActivationKeyCode.Normalize(draft.Key)[^8..], draft.PlanCode, draft.Days, draft.ClaimDays,
        draft.RestrictedCustomerId, "buyer@example.invalid", draft.Note, Guid.Parse("11111111-1111-1111-1111-111111111111"), "admin@example.invalid",
        DateTimeOffset.Parse("2026-10-30T00:00:00Z"), DateTimeOffset.Parse("2026-11-29T00:00:00Z"), status, null, null, null,
        status == "revoked" ? "admin@example.invalid" : null, status == "revoked" ? DateTimeOffset.Parse("2026-10-30T01:00:00Z") : null,
        status == "revoked" ? "Fixture revoke" : null, DateTimeOffset.Parse("2026-10-30T01:00:00Z"));
    private static HttpResponseMessage Json(object value, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(JsonSerializer.Serialize(value, Wire.Json), Encoding.UTF8, "application/json") };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var uri = request.RequestUri!;
        if (uri.Host == "auth.example.invalid") return Json(new { access_token = "fixture-access", refresh_token = "fixture-refresh", expires_in = 3600, user = new { id = "11111111-1111-1111-1111-111111111111", email = "admin@example.invalid" } });
        if (uri.Host != "api.example.invalid") throw new Exception("Unexpected HTTP destination");
        LastPath = uri.PathAndQuery; AuthChecked = request.Headers.Authorization?.ToString() == "Bearer fixture-access"; ApiKeySeen = request.Headers.Contains("apikey"); CheckAuth();
        if (request.Method == HttpMethod.Get)
        {
            if (uri.AbsolutePath.Contains("/redemptions/")) return Json(mode == "bad-lookup" ? new KeyRedemptionLookup(true, null) : new(true, new(false, true, null, Active)));
            if (mode == "missing-items") return Json(new { next_cursor = (Guid?)null });
            return Json(new ActivationKeyPage(mode == "duplicate-items" ? [Key(), Key()] : [Key()], mode == "wrong-cursor" ? Guid.NewGuid() : null));
        }
        Posts++; Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
        if (mode == "timeout-once" && Posts == 1) throw new OperationCanceledException();
        if (mode == "denied") return Json(new { code = "ADMIN_REQUIRED" }, HttpStatusCode.Forbidden);
        if (mode == "rate") return Json(new { code = "KEY_TRY_LATER" }, HttpStatusCode.TooManyRequests);
        if (uri.AbsolutePath.EndsWith("/revoke")) return Json(new KeyRevocationResult(true, Key(mode == "bad-revocation" ? "available" : "revoked")));
        if (uri.AbsolutePath.EndsWith("/redeem") || uri.AbsolutePath.EndsWith("/cancel"))
        {
            if (uri.AbsolutePath.EndsWith("/cancel")) return Json(new KeyRedemptionResult(false, false, "KEY_REQUEST_CANCELLED", null));
            if (mode == "rejected") return Json(new KeyRedemptionResult(false, false, "KEY_UNAVAILABLE", null));
            if (mode == "applied-failure") return Json(new KeyRedemptionResult(true, false, "KEY_UNAVAILABLE", null));
            if (mode == "unknown-failure") return Json(new KeyRedemptionResult(false, false, "UNKNOWN_PRIVATE_FAILURE", null));
            return Json(new KeyRedemptionResult(mode != "timeout-once", true, null, mode == "missing-subscription" ? null : mode == "bad-subscription" ? Active with { CanSend = false } : Active));
        }
        bool checking = uri.AbsolutePath.EndsWith("/check");
        if (checking && mode == "not-found") return Json(new KeyIssuanceResult(false, false, null));
        var value = Key();
        value = mode switch { "wrong-target" => value with { RestrictedCustomerId = Guid.NewGuid() }, "wrong-issuer" => value with { CreatedBy = Guid.NewGuid() },
            "wrong-suffix" => value with { Suffix = "GGGGGGGG" }, "wrong-days" => value with { Days = draft.Days + 1 }, "wrong-plan" => value with { PlanCode = "other" }, _ => value };
        return Json(new KeyIssuanceResult(true, mode == "check-mutated" || (!checking && mode != "timeout-once"), mode == "missing-key" ? null : value));
    }
    private void CheckAuth() { if (!AuthChecked) throw new Exception("NCS bearer token missing"); }
}
sealed class FixtureProtection : IAdminJournalProtection, IDisposable
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    public byte[] Protect(byte[] plain)
    { byte[] result = new byte[plain.Length + 28]; RandomNumberGenerator.Fill(result.AsSpan(0, 12)); using var aes = new AesGcm(_key, 16); aes.Encrypt(result.AsSpan(0, 12), plain, result.AsSpan(28), result.AsSpan(12, 16)); return result; }
    public byte[] Unprotect(byte[] blob)
    { if (blob.Length < 28) throw new CryptographicException(); byte[] plain = new byte[blob.Length - 28]; using var aes = new AesGcm(_key, 16); aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain); return plain; }
    public void Dispose() => CryptographicOperations.ZeroMemory(_key);
}
