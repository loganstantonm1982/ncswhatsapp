using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ncs.Connect.Core;

namespace Ncs.Connect.Checks;

public sealed class MfaLiveReport
{
    public const int ExpectedChecks = 22;
    public string Scope { get; } = "Live administrator MFA read checks against NCS API and Supabase; no business mutations or Meta calls";
    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;
    public List<ProbeResult> Results { get; } = [];
    public int Passed => Results.Count(x => x.Passed);
    public int Failed => Results.Count(x => !x.Passed);
    public bool Completed { get; internal set; }
    public bool Success => Completed && Results.Count == ExpectedChecks && Results.Select(x => x.Name).Distinct().Count() == ExpectedChecks && Failed == 0;
    public bool CommercialAcceptanceComplete => false;
    internal void Add(string name, bool passed, string detail, int? status = null) => Results.Add(new(name, passed, detail, status));
}

public sealed class MfaLiveCheck(HttpClient http, Action<string>? progress = null)
{
    private static readonly Uri Server = new("https://localhost:5081/");
    private static readonly Uri Auth = new(IsolationCheck.ExpectedSupabase + "/");
    private static readonly DesktopNetworkOptions Network = new() { MaxAttempts = 1, AttemptTimeout = TimeSpan.FromSeconds(20), RetryDelay = TimeSpan.Zero };
    private static readonly string[] SafeErrors = ["AUTH_REQUIRED", "SIGN_IN_FAILED", "NETWORK", "SERVICE_UNAVAILABLE", "SERVER_CONFIG_INVALID", "CHECK_INPUT_INVALID",
        "RESPONSE_TOO_LARGE", "MFA_UNAVAILABLE", "MFA_CODE_INVALID", "MFA_CHALLENGE_EXPIRED", "MFA_TRY_LATER", "MFA_DISABLED", "MFA_FACTOR_UNAVAILABLE", "ADMIN_MFA_REQUIRED"];
    private sealed class Stop : Exception;
    private sealed record Reply(int Status, JsonElement Body);
    private static string Text(JsonElement body, string key) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static bool Bool(JsonElement body, string key, bool value) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(key, out var v) && v.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);
    private static bool Page(Reply reply) => reply.Status == 200 && reply.Body.ValueKind == JsonValueKind.Object && reply.Body.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array;
    private static bool Customer(Reply reply, Guid owner) => reply.Status == 200 && Guid.TryParse(Text(reply.Body, "id"), out var id) && id == owner;
    private static bool Denied(Reply reply, string code, bool database) => reply.Status == 403 && Text(reply.Body, database ? "message" : "code") == code;
    private static void Record(MfaLiveReport report, string name, bool ok, string success, int? status = null)
    {
        report.Add(name, ok, ok ? success : "EXPECTED_CONTROL_NOT_MET: response contents omitted", status);
        if (!ok) throw new Stop();
    }

    public async Task<MfaLiveReport> RunAsync(string emailA, string passwordA, string emailB, string passwordB,
        Func<CancellationToken, Task<string>> readCode, CancellationToken ct = default)
    {
        var report = new MfaLiveReport();
        SupabaseSession? a = null, b = null;
        string phase = "CONFIGURATION";
        try
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(emailA) || string.IsNullOrWhiteSpace(emailB) || string.IsNullOrEmpty(passwordA) || string.IsNullOrEmpty(passwordB) || readCode is null)
                throw new ConnectException("CHECK_INPUT_INVALID");
            progress?.Invoke("Dang kiem tra API va dung project Supabase truoc khi gui thong tin dang nhap...");
            var config = await InboxClient.ConfigurationAsync(http, Server, ct, Network).ConfigureAwait(false);
            if (!string.Equals(config.SupabaseUrl.TrimEnd('/'), IsolationCheck.ExpectedSupabase, StringComparison.OrdinalIgnoreCase))
            {
                report.Add(phase, false, "UNEXPECTED_AUTH_ORIGIN: no login credentials submitted");
                return report;
            }
            a = new(http, config, Network); b = new(http, config, Network);
            phase = "AUTH_DISTINCT_A_B";
            await a.SignInAsync(emailA, passwordA, ct).ConfigureAwait(false);
            await b.SignInAsync(emailB, passwordB, ct).ConfigureAwait(false);
            Record(report, phase, a.User is not null && b.User is not null && a.User.Id != b.User.Id, "Two distinct accounts authenticated");
            Guid owner = a.User!.Id;
            string low = await a.AccessTokenAsync(ct).ConfigureAwait(false), customerToken = await b.AccessTokenAsync(ct).ConfigureAwait(false);
            phase = "A_ADMIN_ROLE_AAL1";
            var reply = await Api("api/admin/access", low, ct).ConfigureAwait(false);
            Record(report, phase, reply.Status == 200 && Bool(reply.Body, "is_admin", true), "A has a trusted admin role before step-up", reply.Status);
            phase = "A_VERIFIED_TOTP_AAL1";
            var before = await a.MfaStatusAsync(ct).ConfigureAwait(false);
            var factors = before.Factors.Where(f => f.FactorType == "totp" && f.Status == "verified").ToArray();
            Record(report, phase, !before.IsAal2 && factors.Length > 0, "Fresh password session is low assurance and has an enrolled TOTP");
            var named = factors.Where(f => f.FriendlyName == "NCS Connect").ToArray();
            var factor = named.Length == 1 ? named[0] : factors.Length == 1 ? factors[0] : null;
            if (factor is null) { report.Add("MFA_FACTOR_SELECTION", false, "A unique NCS Connect TOTP factor is required"); return report; }
            phase = "B_NOT_ADMIN";
            reply = await Api("api/admin/access", customerToken, ct).ConfigureAwait(false);
            Record(report, phase, reply.Status == 200 && Bool(reply.Body, "is_admin", false), "B is an authenticated non-administrator", reply.Status);

            string[] labels = ["CUSTOMER", "KEYS", "ORDERS"];
            string[] paths = ["api/admin/customers/" + owner.ToString("D"), "api/admin/activation-keys", "api/admin/orders"];
            string[] rpcs = ["ncs_platform_customer", "ncs_platform_activation_keys", "ncs_platform_orders"];
            object[] bodies = [new { p_owner = owner }, new { }, new { }];
            progress?.Invoke("Dang thu A chi dang nhap bang mat khau: API va RPC phai tu choi quyen quan tri...");
            for (int i = 0; i < 3; i++)
            {
                phase = "AAL1_API_" + labels[i] + "_DENIED";
                reply = await Api(paths[i], low, ct).ConfigureAwait(false);
                Record(report, phase, Denied(reply, "ADMIN_MFA_REQUIRED", false), "Password-only API access is denied by the MFA gate", reply.Status);
            }
            for (int i = 0; i < 3; i++)
            {
                phase = "AAL1_DB_" + labels[i] + "_DENIED";
                reply = await Rpc(rpcs[i], bodies[i], low, config.PublishableKey, ct).ConfigureAwait(false);
                Record(report, phase, Denied(reply, "ADMIN_MFA_REQUIRED", true), "Direct database RPC also requires MFA", reply.Status);
            }
            phase = "MFA_SESSION_AAL2";
            progress?.Invoke("Cac kiem tra AAL1 da dat. Mo ung dung xac thuc tren dien thoai, chon NCS Connect A.");
            string code = await readCode(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (code is not { Length: 6 } || code.Any(c => !char.IsAsciiDigit(c))) throw new ConnectException("MFA_CODE_INVALID");
            var challenge = await a.ChallengeTotpAsync(factor.Id, ct).ConfigureAwait(false);
            try { await a.VerifyTotpAsync(challenge, code, ct).ConfigureAwait(false); }
            finally { code = ""; }
            var after = await a.MfaStatusAsync(ct).ConfigureAwait(false);
            Record(report, phase, after.IsAal2 && a.User?.Id == owner && after.Factors.Any(f => f.Id == factor.Id && f.Status == "verified"), "This same admin session completed TOTP verification");
            string high = await a.AccessTokenAsync(ct).ConfigureAwait(false);
            progress?.Invoke("Dang kiem tra AAL2 doc duoc du lieu, token cu van bi chan va B khong co quyen quan tri...");
            for (int i = 0; i < 3; i++)
            {
                phase = "AAL2_API_" + labels[i] + "_ALLOWED";
                reply = await Api(paths[i], high, ct).ConfigureAwait(false);
                Record(report, phase, i == 0 ? Customer(reply, owner) : Page(reply), "Verified admin can read the same API resource", reply.Status);
            }
            for (int i = 0; i < 3; i++)
            {
                phase = "AAL2_DB_" + labels[i] + "_ALLOWED";
                reply = await Rpc(rpcs[i], bodies[i], high, config.PublishableKey, ct).ConfigureAwait(false);
                Record(report, phase, i == 0 ? Customer(reply, owner) : Page(reply), "Verified admin can read the same database RPC", reply.Status);
            }
            phase = "OLD_AAL1_API_DENIED";
            reply = await Api(paths[0], low, ct).ConfigureAwait(false);
            Record(report, phase, reply.Status == 401 || Denied(reply, "ADMIN_MFA_REQUIRED", false), "Step-up did not unlock the original password-only token", reply.Status);
            phase = "B_KNOWN_ID_API_DENIED";
            reply = await Api(paths[0], customerToken, ct).ConfigureAwait(false);
            Record(report, phase, Denied(reply, "ADMIN_REQUIRED", false), "Knowing an admin/customer ID does not grant B administrative access", reply.Status);
            phase = "B_KNOWN_ID_DB_DENIED";
            reply = await Rpc(rpcs[0], bodies[0], customerToken, config.PublishableKey, ct).ConfigureAwait(false);
            Record(report, phase, Denied(reply, "ADMIN_REQUIRED", true), "Direct RPC rejects B's missing platform role", reply.Status);
            phase = "ANONYMOUS_API_DENIED";
            reply = await Api(paths[0], null, ct).ConfigureAwait(false);
            Record(report, phase, reply.Status == 401, "The API rejects anonymous access", reply.Status);
            phase = "ANONYMOUS_DB_DENIED";
            reply = await Rpc(rpcs[0], bodies[0], null, config.PublishableKey, ct).ConfigureAwait(false);
            Record(report, phase, reply.Status is 401 or 403, "The public key alone cannot call the administrative RPC", reply.Status);
            report.Completed = true;
        }
        catch (Stop) { }
        catch (OperationCanceledException) { report.Add(phase, false, ct.IsCancellationRequested ? "CANCELLED" : "REQUEST_TIMEOUT"); }
        catch (ConnectException error) { report.Add(phase, false, SafeErrors.Contains(error.Code, StringComparer.Ordinal) ? error.Code : "REQUEST_FAILED", error.Status); }
        catch (HttpRequestException) { report.Add(phase, false, "NETWORK_OR_TLS_FAILED"); }
        catch (JsonException) { report.Add(phase, false, "INVALID_JSON_RESPONSE"); }
        catch (IOException) { report.Add(phase, false, "RESPONSE_UNAVAILABLE"); }
        catch (Exception) { report.Add(phase, false, "CHECK_COULD_NOT_COMPLETE: details omitted"); }
        finally
        {
            // Only the sessions created by this run. Never global logout or factor removal.
            if (a is not null) await CloseSessionAsync(a, "A", report).ConfigureAwait(false);
            if (b is not null) await CloseSessionAsync(b, "B", report).ConfigureAwait(false);
        }
        return report;
    }

    private static async Task CloseSessionAsync(SupabaseSession session, string account, MfaLiveReport report)
    {
        try { await session.SignOutAsync().ConfigureAwait(false); }
        catch (Exception)
        {
            report.Completed = false;
            report.Add(account + "_LOCAL_SESSION_CLEANUP", false, "SESSION_CLEANUP_UNCONFIRMED: details omitted");
        }
    }

    private Task<Reply> Api(string path, string? token, CancellationToken ct) => ReadAsync(new Uri(Server, path), token, null, null, ct);
    private Task<Reply> Rpc(string name, object body, string? token, string key, CancellationToken ct)
    {
        if (name is not ("ncs_platform_customer" or "ncs_platform_activation_keys" or "ncs_platform_orders")) throw new ConnectException("CHECK_INPUT_INVALID");
        return ReadAsync(new Uri(Auth, "rest/v1/rpc/" + name), token, key, body, ct);
    }
    private async Task<Reply> ReadAsync(Uri uri, string? token, string? key, object? body, CancellationToken ct)
    {
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            !((uri.Host == Server.Host && uri.Port == Server.Port) || (uri.Host == Auth.Host && uri.Port == 443))) throw new ConnectException("CHECK_INPUT_INVALID");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, uri);
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        if (key is not null) request.Headers.Add("apikey", key);
        if (body is not null) request.Content = JsonContent.Create(body, options: Wire.Json);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        const int max = 1024 * 1024;
        if (response.Content.Headers.ContentLength is > max) throw new ConnectException("RESPONSE_TOO_LARGE");
        using var buffer = new MemoryStream();
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        byte[] block = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(block, deadline.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > max) throw new ConnectException("RESPONSE_TOO_LARGE");
            buffer.Write(block, 0, read);
        }
        using var json = JsonDocument.Parse(buffer.Length == 0 ? "{}"u8.ToArray() : buffer.ToArray());
        return new((int)response.StatusCode, json.RootElement.Clone());
    }
}
