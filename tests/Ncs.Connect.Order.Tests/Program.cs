using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ncs.Connect.Core;
using Ncs.Connect.Desktop;

int passed = 0, failed = 0, skipped = 0; var results = new List<object>();
async Task Test(string name, Func<Task> run)
{
    try { await run(); passed++; results.Add(new { name, passed = true }); Console.WriteLine("PASS " + name); }
    catch (Exception e) { failed++; results.Add(new { name, passed = false, error = e.Message }); Console.WriteLine("FAIL " + name + ": " + e.Message); }
}
static void Check(bool value) { if (!value) throw new Exception("Assertion failed"); }
static async Task Reject(Func<Task> run, string code)
{ try { await run(); } catch (ConnectException e) { Check(e.Code == code); return; } throw new Exception("Expected rejection was absent"); }
Guid actor = Guid.Parse("11111111-1111-1111-1111-111111111111"), buyer = Guid.Parse("22222222-2222-2222-2222-222222222222");
var create = new OrderCommand(Guid.NewGuid(), Guid.NewGuid(), "create", buyer, 1, "development", 199, "USD", "Fixture customer-visible quote", null, null, true);
var pay = new OrderCommand(Guid.NewGuid(), create.OrderId, "confirm_payment", null, null, null, 199, "USD", "Fixture private payment note", "BANK_MAIN", "TX-ONE", null);
var cancel = new OrderCommand(Guid.NewGuid(), create.OrderId, "cancel", null, null, null, null, null, "Fixture cancel", null, null, null);
async Task<(OrdersClient Client, Backend Handler, HttpClient Http)> Client(string mode = "ok")
{
    var h = new Backend(mode, create); var http = new HttpClient(h);
    var session = new SupabaseSession(http, new("fixture", "https://auth.example.invalid", "sb_publishable_fixture"));
    await session.SignInAsync("admin@example.invalid", "fixture-password", default);
    return (new(http, new("https://api.example.invalid/"), session), h, http);
}
await Test("Currency input becomes exact integer minor units without floating-point rounding", () =>
{ Check(OrderMoney.Parse("1.99", "USD") == 199 && OrderMoney.Parse("0.1", "CNY") == 10 && OrderMoney.Parse("12000", "VND") == 12000); return Task.CompletedTask; });
await Test("Money formatting is stable across English and Chinese cultures", () =>
{
    var saved = CultureInfo.CurrentCulture; try { foreach (var culture in new[] { "en-US", "zh-CN", "vi-VN" }) { CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture); Check(OrderMoney.Format(199, "USD") == "USD 1.99" && OrderMoney.Format(12000, "VND") == "VND 12000"); } }
    finally { CultureInfo.CurrentCulture = saved; } return Task.CompletedTask;
});
await Test("Excess precision, ambiguous separators, exponents, signs and out-of-range money are rejected", async () =>
{
    foreach (var (text, currency) in new[] { ("1.001", "USD"), ("1.99000000000000000000000000001", "USD"), ("1.1", "VND"), ("1,99", "USD"), ("1,000.00", "USD"), ("1e2", "USD"), ("-1", "USD"), ("+1", "USD"), ("0", "USD"), ("10000000000.01", "USD"), ("1", "XYZ") })
        await Reject(() => { OrderMoney.Parse(text, currency); return Task.CompletedTask; }, "ORDER_INPUT_INVALID");
});
await Test("Source and reference identifiers normalize without accepting invisible characters", async () =>
{
    Check(OrderInput.Source(" bank_main ") == "BANK_MAIN" && OrderInput.Reference(" tx - one ") == "TX-ONE");
    foreach (string bad in new[] { "bad\nref", "bad\tref", "", new string('A', 121) }) await Reject(() => { OrderInput.Reference(bad); return Task.CompletedTask; }, "ORDER_INPUT_INVALID");
});
await Test("Quote, payment, cancellation and fulfilment shapes are validated separately", () =>
{ OrderInput.Validate(create); OrderInput.Validate(pay); OrderInput.Validate(cancel); OrderInput.Validate(cancel with { Kind = "fulfill" }); return Task.CompletedTask; });
await Test("Invalid and mixed command fields cannot be submitted", async () =>
{
    foreach (var c in new[] { create with { CustomerId = null }, create with { Days = 0 }, create with { IsTest = null }, create with { PaymentSource = "BANK" },
        create with { AmountMinor = 0 }, create with { Note = " " }, create with { Currency = "XYZ" }, pay with { CustomerId = buyer }, pay with { PaymentReference = null }, cancel with { AmountMinor = 1 }, cancel with { Kind = "arbitrary" } })
        await Reject(() => { OrderInput.Validate(c); return Task.CompletedTask; }, "ORDER_INPUT_INVALID");
});
await Test("Command string formatting does not disclose payment reference or notes", () =>
{ Check(!pay.ToString().Contains(pay.PaymentReference!) && !pay.ToString().Contains(pay.Note) && pay.ToString().Contains("REDACTED")); return Task.CompletedTask; });
await Test("An order command sends the explicit immutable request exactly once without an editable actor", async () =>
{
    var (c, h, http) = await Client(); using (http) { var r = await c.CommandAsync(create); Check(r.Applied && r.Succeeded && h.Posts == 1 && h.AuthChecked && !h.ApiKeySeen); using var b = JsonDocument.Parse(h.Bodies.Single()); Check(b.RootElement.GetProperty("client_request_id").GetGuid() == create.ClientRequestId && !b.RootElement.TryGetProperty("actor_id", out _)); }
});
await Test("A creation response with changed customer, price or quote terms fails closed", async () =>
{ foreach (string mode in new[] { "wrong-target", "wrong-amount", "wrong-days" }) { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.CommandAsync(create), "SERVICE_UNAVAILABLE"); } });
await Test("A lost response is not automatically replayed; an explicit retry sends identical bytes", async () =>
{
    var (c, h, http) = await Client("timeout-once"); using (http) { await Reject(() => c.CommandAsync(create), "NETWORK"); Check(h.Posts == 1); var r = await c.CommandAsync(create); Check(r.Succeeded && !r.Applied && h.Posts == 2 && h.Bodies[0] == h.Bodies[1]); }
});
await Test("Verified payment returns paid and granted only when both server fields confirm it", async () =>
{ var (c, _, http) = await Client(); using (http) { var r = await c.CommandAsync(pay); Check(r.Succeeded && r.Order!.Status == "paid" && r.Order.FulfilledAt is not null); } });
await Test("A recorded payment blocked by suspension remains a successful financial receipt with pending activation", async () =>
{ var (c, _, http) = await Client("held"); using (http) { var r = await c.CommandAsync(pay); Check(r.Succeeded && r.Order!.PaidAt is not null && r.Order.FulfilledAt is null && r.Order.FulfillmentCode == "SUBSCRIPTION_SUSPENDED"); } });
await Test("A successful payment response with another transaction reference fails closed", async () =>
{ var (c, _, http) = await Client("wrong-reference"); using (http) await Reject(() => c.CommandAsync(pay), "SERVICE_UNAVAILABLE"); });
await Test("Known business rejections are terminal results and not automatic retries", async () =>
{ var (c, h, http) = await Client("rejected"); using (http) { var r = await c.CommandAsync(pay); Check(!r.Succeeded && r.Code == "PAYMENT_AMOUNT_MISMATCH" && h.Posts == 1); } });
await Test("Contradictory fulfilled states and unknown failure payloads fail closed", async () =>
{ foreach (string mode in new[] { "bad-state", "bad-failure", "missing-order" }) { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.CommandAsync(create), "SERVICE_UNAVAILABLE"); } });
await Test("Command lookup uses GET and resolves a receipt without another write", async () =>
{ var (c, h, http) = await Client(); using (http) { Check((await c.StatusAsync(create.ClientRequestId)).Result!.Succeeded && h.Posts == 0); } });
await Test("Malformed lookup and zero request IDs cannot clear a pending operation", async () =>
{ var (c, _, http) = await Client("bad-lookup"); using (http) { await Reject(() => c.StatusAsync(create.ClientRequestId), "SERVICE_UNAVAILABLE"); await Reject(() => c.StatusAsync(Guid.Empty), "ORDER_INPUT_INVALID"); } });
await Test("Cancel pending uses the original request and durable cancellation endpoint", async () =>
{ var (c, h, http) = await Client(); using (http) { var r = await c.CommandAsync(create, true); Check(!r.Succeeded && r.Code == "ORDER_COMMAND_CANCELLED" && h.LastPath!.EndsWith("/cancel-pending")); } });
await Test("Admin customer filters and cursors are encoded without passing a customer owner to own-list reads", async () =>
{
    var (c, h, http) = await Client(); using (http) { await c.AdminOrdersAsync(buyer, create.OrderId); Check(h.LastPath!.Contains("customerId=" + buyer.ToString("D")) && h.LastPath.Contains("after=")); await c.MyOrdersAsync(); Check(!h.LastPath!.Contains("customerId")); }
});
await Test("A customer's list validates identity and hides private payment/operator details", async () =>
{
    var (c, _, http) = await Client(); using (http) { var p = await c.MyOrdersAsync(); Check(p.Items.Length == 1 && p.Items[0].CustomerId == actor && p.Items[0].PaymentReference is null); }
    foreach (string mode in new[] { "wrong-owner", "private-leak" }) { var (bad, _, badHttp) = await Client(mode); using (badHttp) await Reject(() => bad.MyOrdersAsync(), "SERVICE_UNAVAILABLE"); }
});
await Test("Missing list items, duplicate IDs and inconsistent cursors fail closed", async () =>
{ foreach (string mode in new[] { "missing-items", "duplicate-items", "wrong-cursor" }) { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.AdminOrdersAsync(), "SERVICE_UNAVAILABLE"); } });
await Test("A missing test/real classification fails closed instead of becoming a real payment entry", async () =>
{ var (c, _, http) = await Client("missing-test-flag"); using (http) await Reject(() => c.GetAsync(create.OrderId, true), "SERVICE_UNAVAILABLE"); });
await Test("Known-ID own-order responses cannot substitute another owner or order ID", async () =>
{ foreach (string mode in new[] { "wrong-owner", "wrong-id" }) { var (c, _, http) = await Client(mode); using (http) await Reject(() => c.GetAsync(create.OrderId, false), "SERVICE_UNAVAILABLE"); } });
await Test("Permission denial preserves a friendly error and sends no extra mutation", async () =>
{ var (c, h, http) = await Client("denied"); using (http) { await Reject(() => c.CommandAsync(create), "ADMIN_REQUIRED"); Check(h.Posts == 1); } });
await Test("Caller cancellation prevents network mutation", async () =>
{
    var (c, h, http) = await Client(); using (http) { using var stop = new CancellationTokenSource(); stop.Cancel(); try { await c.CommandAsync(create, false, stop.Token); } catch (OperationCanceledException) { Check(h.Posts == 0); return; } throw new Exception("Cancellation was ignored"); }
});
string temp = Path.Combine(Path.GetTempPath(), "ncs-order-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
using var protector = new FixtureProtection(); var server = new Uri("https://api.example.invalid/");
KeyOperationJournal<OrderCommand> Store(string folder = "normal", Guid? who = null, Uri? host = null) => new(Path.Combine(temp, folder), host ?? server, who ?? actor, "billing-command", protector, c => c.ClientRequestId, OrderInput.Validate, "ORDER_LOCAL_SAVE_FAILED", "ORDER_PENDING");
try
{
    await Test("Protected financial drafts survive reopening without plaintext source or reference on disk", () =>
    {
        Store().Save(pay); Check(Store().Load() == pay); var bytes = File.ReadAllBytes(Directory.GetFiles(Path.Combine(temp, "normal"), "*.bin").Single());
        Check(!Encoding.UTF8.GetString(bytes).Contains(pay.PaymentReference!) && !Encoding.UTF8.GetString(bytes).Contains(pay.Note)); return Task.CompletedTask;
    });
    await Test("Identical draft saves are safe and another operation cannot overwrite the pending action", async () =>
    { Store().Save(pay); await Reject(() => { Store().Save(pay with { ClientRequestId = Guid.NewGuid() }); return Task.CompletedTask; }, "ORDER_PENDING"); });
    await Test("Only the saved exact request ID may clear a draft", async () =>
    { await Reject(() => { Store().Clear(Guid.NewGuid()); return Task.CompletedTask; }, "ORDER_PENDING"); Check(Store().Load() == pay); Store().Clear(pay.ClientRequestId); Check(Store().Load() is null); });
    await Test("Server and NCS operator partitions do not share financial drafts", () =>
    { Store("partition").Save(create); Check(Store("partition", buyer).Load() is null && Store("partition", host: new("https://other.example.invalid/")).Load() is null); return Task.CompletedTask; });
    await Test("Copying ciphertext to another actor fails the envelope check", async () =>
    {
        Store("source").Save(create); Store("target", buyer).Save(create); File.Copy(Directory.GetFiles(Path.Combine(temp, "source"), "*.bin").Single(), Directory.GetFiles(Path.Combine(temp, "target"), "*.bin").Single(), true);
        await Reject(() => { Store("target", buyer).Load(); return Task.CompletedTask; }, "ORDER_LOCAL_SAVE_FAILED");
    });
    await Test("Corrupted ciphertext is retained and fails closed rather than replaced", async () =>
    {
        Store("corrupt").Save(pay); string f = Directory.GetFiles(Path.Combine(temp, "corrupt"), "*.bin").Single(); byte[] bytes = File.ReadAllBytes(f); bytes[^1] ^= 1; File.WriteAllBytes(f, bytes);
        await Reject(() => { Store("corrupt").Load(); return Task.CompletedTask; }, "ORDER_LOCAL_SAVE_FAILED"); await Reject(() => { Store("corrupt").Save(create); return Task.CompletedTask; }, "ORDER_LOCAL_SAVE_FAILED"); Check(File.ReadAllBytes(f).SequenceEqual(bytes));
    });
    await Test("A process-style file lock blocks changes before altering the draft", async () =>
    {
        Store("lock").Save(create); using var held = new FileStream(Directory.GetFiles(Path.Combine(temp, "lock"), "*.lock").Single(), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Reject(() => { Store("lock").Clear(create.ClientRequestId); return Task.CompletedTask; }, "ORDER_LOCAL_SAVE_FAILED");
    });
    await Test("A protected-store write failure prevents starting an untracked order action", async () =>
    { string f = Path.Combine(temp, "file"); File.WriteAllText(f, "fixture"); await Reject(() => { new KeyOperationJournal<OrderCommand>(f, server, actor, "billing-command", protector, c => c.ClientRequestId, OrderInput.Validate, "ORDER_LOCAL_SAVE_FAILED", "ORDER_PENDING").Save(pay); return Task.CompletedTask; }, "ORDER_LOCAL_SAVE_FAILED"); });
    if (OperatingSystem.IsWindows())
    {
        await Test("Windows DPAPI actually saves and restores a financial request", () =>
        { var j = new KeyOperationJournal<OrderCommand>(Path.Combine(temp, "native"), server, actor, "billing-command", new WindowsAdminJournalProtection(), c => c.ClientRequestId, OrderInput.Validate, "ORDER_LOCAL_SAVE_FAILED", "ORDER_PENDING"); j.Save(pay); Check(j.Load() == pay); return Task.CompletedTask; });
        await Test("Windows DPAPI rejects damaged financial ciphertext", () =>
        { var p = new WindowsAdminJournalProtection(); byte[] b = p.Protect(Encoding.UTF8.GetBytes("Fixture financial data")); b[^1] ^= 1; try { p.Unprotect(b); } catch (CryptographicException) { return Task.CompletedTask; } throw new Exception("Damaged DPAPI data accepted"); });
    }
    else { skipped = 2; Console.WriteLine("SKIP 2 native Windows DPAPI checks (requires Windows)"); }
}
finally { Directory.Delete(temp, true); }
string root = args.Length == 0 ? "." : args[0], output = Path.Combine(root, "validation", "manual-orders-20261030"); Directory.CreateDirectory(output);
await File.WriteAllTextAsync(Path.Combine(output, "client-journal-tests.json"), JsonSerializer.Serialize(new { passed, failed, skipped, nativeWindowsDpapiExecuted = OperatingSystem.IsWindows(),
    scope = "Actual .NET, controlled HTTP and real filesystem/AES-GCM fixture; native DPAPI checks execute only on Windows. No banking, hosted Supabase or WPF UI acceptance.", results }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"TOTAL {passed} passed; {failed} failed"); return failed == 0 ? 0 : 1;

sealed class Backend(string mode, OrderCommand quote) : HttpMessageHandler
{
    public int Posts; public bool AuthChecked, ApiKeySeen; public string? LastPath; public List<string> Bodies = [];
    private static readonly Guid Actor = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-30T01:00:00Z");
    private OrderView View(bool own = false, string status = "pending") => new(quote.OrderId, own ? Actor : quote.CustomerId!.Value,
        own ? "admin@example.invalid" : "buyer@example.invalid", "NCS-" + quote.OrderId.ToString("N").ToUpperInvariant(), Now.AddHours(-1), own ? null : "admin@example.invalid",
        quote.PlanCode!, quote.Days!.Value, quote.AmountMinor!.Value, quote.Currency!, true, quote.Note, status, status == "paid" ? Now : null, status == "paid" && mode != "held" ? Now : null,
        mode == "held" ? "SUBSCRIPTION_SUSPENDED" : null, own ? null : "BANK_MAIN", own ? null : "TX-ONE", own ? null : "Fixture private payment note", own ? null : "admin@example.invalid",
        status == "cancelled" ? Now : null, own ? null : "admin@example.invalid", own ? null : "Fixture cancel", Now);
    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(JsonSerializer.Serialize(value, Wire.Json), Encoding.UTF8, "application/json") };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var uri = request.RequestUri!;
        if (uri.Host == "auth.example.invalid") return Json(new { access_token = "fixture-access", refresh_token = "fixture-refresh", expires_in = 3600, user = new { id = Actor, email = "admin@example.invalid" } });
        if (uri.Host != "api.example.invalid") throw new Exception("Unexpected destination");
        LastPath = uri.PathAndQuery; AuthChecked = request.Headers.Authorization?.ToString() == "Bearer fixture-access"; ApiKeySeen = request.Headers.Contains("apikey"); if (!AuthChecked) throw new Exception("Bearer token missing");
        bool own = uri.AbsolutePath.StartsWith("/api/orders", StringComparison.Ordinal);
        if (request.Method == HttpMethod.Get)
        {
            if (uri.AbsolutePath.Contains("/commands/")) return Json(mode == "bad-lookup" ? new OrderCommandLookup(true, null) : new(true, new(false, true, null, View())));
            if (uri.AbsolutePath.EndsWith("/history")) return Json(Array.Empty<OrderHistory>());
            var item = View(own); if (mode == "wrong-owner") item = item with { CustomerId = Guid.NewGuid() }; if (mode == "private-leak") item = item with { PaymentReference = "PRIVATE_FIXTURE" }; if (mode == "wrong-id") item = item with { Id = Guid.NewGuid() };
            if (uri.AbsolutePath is "/api/orders" or "/api/admin/orders")
            {
                if (mode == "missing-items") return Json(new { next_cursor = (Guid?)null });
                return Json(new OrderPage(mode == "duplicate-items" ? [item, item] : [item], mode == "wrong-cursor" ? Guid.NewGuid() : null));
            }
            if (mode == "missing-test-flag")
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(item, Wire.Json))!.AsObject(); node.Remove("is_test");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json") };
            }
            return Json(item);
        }
        Posts++; string body = await request.Content!.ReadAsStringAsync(ct); Bodies.Add(body);
        if (mode == "timeout-once" && Posts == 1) throw new OperationCanceledException();
        if (mode == "denied") return Json(new { code = "ADMIN_REQUIRED" }, HttpStatusCode.Forbidden);
        if (uri.AbsolutePath.EndsWith("/cancel-pending")) return Json(new OrderCommandResult(false, false, "ORDER_COMMAND_CANCELLED", null));
        if (mode == "rejected") return Json(new OrderCommandResult(false, false, "PAYMENT_AMOUNT_MISMATCH", null));
        if (mode == "bad-failure") return Json(new OrderCommandResult(false, false, "PRIVATE_UNKNOWN", null));
        var input = JsonSerializer.Deserialize<OrderCommand>(body, Wire.Json)!;
        var value = View(false, input.Kind == "confirm_payment" || input.Kind == "fulfill" ? "paid" : input.Kind == "cancel" ? "cancelled" : "pending");
        if (mode == "wrong-target") value = value with { CustomerId = Guid.NewGuid() };
        if (mode == "wrong-amount") value = value with { AmountMinor = value.AmountMinor + 1 };
        if (mode == "wrong-days") value = value with { Days = value.Days + 1 };
        if (mode == "wrong-reference") value = value with { PaymentReference = "DIFFERENT" };
        if (mode == "bad-state") value = value with { FulfilledAt = Now };
        return Json(new OrderCommandResult(mode != "timeout-once", true, null, mode == "missing-order" ? null : value));
    }
}
sealed class FixtureProtection : IAdminJournalProtection, IDisposable
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    public byte[] Protect(byte[] plain)
    { byte[] blob = new byte[plain.Length + 28]; RandomNumberGenerator.Fill(blob.AsSpan(0, 12)); using var aes = new AesGcm(_key, 16); aes.Encrypt(blob.AsSpan(0, 12), plain, blob.AsSpan(28), blob.AsSpan(12, 16)); return blob; }
    public byte[] Unprotect(byte[] blob)
    { if (blob.Length < 28) throw new CryptographicException(); byte[] plain = new byte[blob.Length - 28]; using var aes = new AesGcm(_key, 16); aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain); return plain; }
    public void Dispose() => CryptographicOperations.ZeroMemory(_key);
}
