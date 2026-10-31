using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

return await SourceCheck.RunAsync(args);

internal sealed record Finding(string File, string Rule);
internal sealed record Candidate(string File, string Sha256, long Bytes);
internal sealed record Audit(Candidate[] Files, Finding[] Findings);

internal static class SourceCheck
{
    internal const string IgnoreBlock = """
        # BEGIN NCS SOURCE CONTROL V1
        **/bin/
        **/obj/
        **/node_modules/
        .vs/
        .idea/
        .env
        .env.*
        **/secrets.json
        **/secrets.*.json
        **/appsettings.*.json
        **/launchSettings.json
        *.user
        *.suo
        *.pfx
        *.p12
        *.pem
        *.key
        *.har
        *.db
        *.db-*
        *.sqlite
        *.sqlite3
        *.log
        *.zip
        *.7z
        *.rar
        *.exe
        *.dll
        *.pdb
        /Data/
        /Portable/
        /publish/
        /artifacts/
        /secrets/
        **/backups/
        /validation/live-isolation/
        /validation/source-control/
        # END NCS SOURCE CONTROL V1
        """;
    private static Regex Pattern(string value) => new(value, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly (string Rule, Regex Regex)[] Known =
    [
        ("SUPABASE_SECRET", Pattern(@"\bsb_secret_[a-z0-9_-]{10,}")),
        ("META_ACCESS_TOKEN", Pattern(@"\bEAA[a-z0-9]{24,}")),
        ("GITHUB_TOKEN", Pattern(@"\b(?:gh[pousr]_[a-z0-9_]{15,}|github_pat_[a-z0-9_]{20,})")),
        ("GOOGLE_API_KEY", Pattern(@"\b(?:AIza[a-z0-9_-]{20,}|AQ\.[a-z0-9_-]{20,})")),
        ("PRIVATE_KEY", Pattern(@"-----BEGIN\s+(?:(?:RSA|EC|DSA|OPENSSH|ENCRYPTED)\s+)?PRIVATE\s+KEY-----")),
        ("JWT_LITERAL", Pattern(@"\beyJ[a-z0-9_-]{12,}\.[a-z0-9_-]{12,}\.[a-z0-9_-]{12,}"))
    ];
    private static readonly Regex Assignment = Pattern("""["']?(?:app_?secret|client_?secret|secret_?key|service_?role_?key|access_?token|refresh_?token|api_?key|password|passwd|key_?base64|connection_?string)["']?\s*[:=]\s*["'](?<value>[^"'\r\n]*)["']""");
    private static readonly Regex Placeholder = Pattern(@"^(?:test|fake|dummy|sample|example|placeholder|demo|access|refresh|new-access|new-refresh|secret|token|pw|p)$|^(?:YOUR_|REPLACE_|TEST_|FAKE_|EXAMPLE_|DEMO_|SAMPLE_|<[^>]*>|\$\{|%)");
    // Exact, deterministic strings used by the reviewed local HTTP fixtures. No directory-wide test exemption.
    private static readonly HashSet<string> SyntheticValues = new(StringComparer.Ordinal)
    {
        "fixture-access", "fixture-refresh", "sb_" + "secret_fixture", "sb_" + "secret_smoke_test_only"
    };
    private static readonly HashSet<string> Assets = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".woff", ".woff2", ".ttf" };
    private static readonly HashSet<string> RuntimeExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".pdb", ".pfx", ".p12", ".pem", ".key", ".har", ".db", ".sqlite", ".sqlite3", ".log", ".zip", ".7z", ".rar" };
    internal static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args is ["--self-test"]) return await SelfTests.RunAsync();
            bool prepare = args is ["--prepare", _];
            if (!prepare && args.Length != 1) { Console.WriteLine("Usage: SourceCheck --prepare PROJECT_ROOT | PROJECT_ROOT | --self-test"); return 2; }
            string root = Path.GetFullPath(args[^1]);
            if (!File.Exists(Path.Combine(root, "NCS.Connect.sln")) || !File.Exists(Path.Combine(root, "src", "Ncs.Connect.Core", "Orders.cs")))
                throw new InvalidOperationException("PROJECT_ROOT_INVALID");
            string gitRoot = (await GitAsync(root, "rev-parse", "--show-toplevel")).Trim();
            if (!string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(Path.GetFullPath(gitRoot)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidOperationException("GIT_ROOT_MISMATCH");
            if (prepare) Prepare(root);
            else if (!File.Exists(Path.Combine(root, ".gitignore")) || !ReadText(Path.Combine(root, ".gitignore")).Replace("\r\n", "\n").Contains(IgnoreBlock.Replace("\r\n", "\n"), StringComparison.Ordinal))
                throw new InvalidOperationException("RUN_PREPARE_FIRST");
            Audit audit = await InspectAsync(root);
            string directory = Path.Combine(root, "validation", "source-control");
            Directory.CreateDirectory(directory);
            string fileName = "preflight-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json";
            await File.WriteAllTextAsync(Path.Combine(directory, fileName), JsonSerializer.Serialize(new
            {
                created_at = DateTimeOffset.UtcNow, candidate_files = audit.Files, findings = audit.Findings,
                result = audit.Findings.Length == 0 ? "PASS" : "BLOCKED", staged = false, committed = false, pushed = false,
                scope = "Prospective Git files, known secret patterns, runtime paths, encoding and file limits. Not an exhaustive secret audit."
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            foreach (var finding in audit.Findings) Console.WriteLine("BLOCK " + JsonSerializer.Serialize(finding.File) + " : " + finding.Rule);
            Console.WriteLine("CANDIDATE_FILES=" + audit.Files.Length);
            Console.WriteLine("FINDINGS=" + audit.Findings.Length);
            Console.WriteLine("PREFLIGHT=" + (audit.Findings.Length == 0 ? "PASS" : "BLOCKED"));
            Console.WriteLine("STAGED=False; COMMITTED=False; PUSHED=False");
            Console.WriteLine("REPORT=validation/source-control/" + fileName);
            return audit.Findings.Length == 0 ? 0 : 1;
        }
        catch (Exception)
        {
            // Do not print exception messages: Git/configuration errors may contain credentials.
            Console.WriteLine("PREFLIGHT=BLOCKED; CHECK_INCOMPLETE");
            Console.WriteLine("Check the project path, Git installation, file permissions and .gitignore. No commit or push was performed.");
            return 2;
        }
    }
    internal static void Prepare(string root)
    {
        string path = Path.Combine(root, ".gitignore");
        if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("IGNORE_LINK");
        string original = File.Exists(path) ? ReadText(path) : "";
        string normalized = original.Replace("\r\n", "\n");
        string block = IgnoreBlock.Replace("\r\n", "\n");
        if (normalized.Contains(block, StringComparison.Ordinal)) return;
        if (normalized.Contains("# BEGIN NCS SOURCE CONTROL V1", StringComparison.Ordinal)) throw new IOException("IGNORE_BLOCK_CHANGED");
        if (File.Exists(path))
        {
            string directory = Path.Combine(root, "validation", "backups", "source-ignore-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory); File.Copy(path, Path.Combine(directory, "gitignore.backup"));
        }
        string combined = original + (original.EndsWith('\n') || original.Length == 0 ? "" : Environment.NewLine) + Environment.NewLine + IgnoreBlock + Environment.NewLine;
        string temporary = path + ".ncs-" + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, combined, new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal static bool Forbidden(string path)
    {
        string p = "/" + path.Replace('\\', '/').ToLowerInvariant();
        string name = Path.GetFileName(p);
        return new[] { "/bin/", "/obj/", "/node_modules/", "/backups/", "/secrets/", "/.vs/", "/.idea/" }.Any(p.Contains)
            || p.StartsWith("/data/", StringComparison.Ordinal) || p.StartsWith("/portable/", StringComparison.Ordinal)
            || p.StartsWith("/validation/live-isolation/", StringComparison.Ordinal) || p.StartsWith("/validation/source-control/", StringComparison.Ordinal)
            || name.StartsWith(".env", StringComparison.Ordinal) || name is "secrets.json" or "launchsettings.json"
            || name.StartsWith("secrets.", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal)
            || name != "appsettings.json" && name.StartsWith("appsettings.", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal)
            || name.EndsWith(".user", StringComparison.Ordinal) || name.EndsWith(".suo", StringComparison.Ordinal)
            || name.Contains(".db-", StringComparison.Ordinal) || RuntimeExtensions.Contains(Path.GetExtension(name));
    }
    internal static string[] ContentFindings(string value)
    {
        var rules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Known)
            foreach (Match match in item.Regex.Matches(value))
                if (!SyntheticValues.Contains(match.Value)) rules.Add(item.Rule);
        foreach (Match match in Assignment.Matches(value))
        {
            string secret = match.Groups["value"].Value.Trim();
            if (secret.Length > 0 && !Placeholder.IsMatch(secret) && !SyntheticValues.Contains(secret)) rules.Add("CREDENTIAL_LITERAL");
        }
        return rules.Order(StringComparer.Ordinal).ToArray();
    }
    internal static async Task<Audit> InspectAsync(string root)
    {
        string output = await GitAsync(root, "ls-files", "--cached", "--others", "--exclude-standard", "-z");
        string[] paths = output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (paths.Length > 30000) throw new IOException("TOO_MANY_FILES");
        var files = new List<Candidate>(); var findings = new List<Finding>();
        foreach (string relative in paths)
        {
            if (Forbidden(relative)) { findings.Add(new(relative, "PRIVATE_OR_RUNTIME_PATH")); continue; }
            if (Path.IsPathRooted(relative) || relative.Split('/').Any(x => x is ".." or ".")) { findings.Add(new(relative, "PATH_INVALID")); continue; }
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) { findings.Add(new(relative, "PATH_INVALID")); continue; }
            if (!File.Exists(path))
            {
                // A staged file deleted from disk must not be skipped: its index bytes can still be committed.
                findings.Add(new(relative, "MISSING_OR_DELETED_TRACKED_FILE")); continue;
            }
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) { findings.Add(new(relative, "LINK_REQUIRES_REVIEW")); continue; }
            if (new FileInfo(path).Length > 5 * 1024 * 1024) { findings.Add(new(relative, "FILE_OVER_5_MIB")); continue; }
            byte[] bytes = await File.ReadAllBytesAsync(path);
            files.Add(new(relative, Convert.ToHexString(SHA256.HashData(bytes)), bytes.LongLength));
            try
            {
                string text;
                if (Assets.Contains(Path.GetExtension(path))) text = Encoding.Latin1.GetString(bytes);
                else
                {
                    using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
                    text = await reader.ReadToEndAsync();
                    if (text.Contains('\0')) { findings.Add(new(relative, "BINARY_REQUIRES_REVIEW")); continue; }
                }
                foreach (string rule in ContentFindings(text)) findings.Add(new(relative, rule));
            }
            catch (Exception e) when (e is DecoderFallbackException or RegexMatchTimeoutException)
            { findings.Add(new(relative, "CONTENT_CHECK_INCOMPLETE")); }
        }
        // This tool does not inspect the index's separate blob contents. Require an empty index before first staging.
        string staged = await GitAsync(root, "diff", "--cached", "--name-only", "-z");
        if (staged.Length != 0) findings.Add(new("[git index]", "ALREADY_STAGED_REQUIRES_REVIEW"));
        return new(files.ToArray(), findings.ToArray());
    }
    private static string ReadText(string path)
    { using var reader = new StreamReader(path, new UTF8Encoding(false, true), true); return reader.ReadToEnd(); }
    internal static async Task<string> GitAsync(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("GIT_START");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { try { process.Kill(true); } catch (InvalidOperationException) { } throw; }
        string result = await stdout; _ = await stderr;
        if (process.ExitCode != 0 || result.Length > 16 * 1024 * 1024) throw new IOException("GIT_COMMAND_FAILED");
        return result;
    }
}

internal static class SelfTests
{
    internal static async Task<int> RunAsync()
    {
        int passed = 0, failed = 0;
        void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (ok) passed++; else failed++; }
        Check("Detects a Supabase secret", SourceCheck.ContentFindings("sb_" + "secret_" + new string('z', 30)).Contains("SUPABASE_SECRET"));
        Check("Detects a Meta access token", SourceCheck.ContentFindings("EAA" + new string('a', 40)).Contains("META_ACCESS_TOKEN"));
        Check("Detects a GitHub token", SourceCheck.ContentFindings("gh" + "p_" + new string('a', 30)).Contains("GITHUB_TOKEN"));
        Check("Detects a GitHub fine-grained token", SourceCheck.ContentFindings("github_" + "pat_" + new string('a', 30)).Contains("GITHUB_TOKEN"));
        Check("Detects both Google key formats", SourceCheck.ContentFindings("AI" + "za" + new string('a', 30)).Contains("GOOGLE_API_KEY") && SourceCheck.ContentFindings("AQ" + "." + new string('a', 30)).Contains("GOOGLE_API_KEY"));
        Check("Detects private-key headers", SourceCheck.ContentFindings("-----BEGIN " + "PRIVATE KEY-----").Contains("PRIVATE_KEY"));
        Check("Detects JWT literals", SourceCheck.ContentFindings("eyJ" + new string('a', 20) + "." + new string('a', 20) + "." + new string('a', 20)).Contains("JWT_LITERAL"));
        Check("Detects configured app secrets", SourceCheck.ContentFindings("{\"AppSecret\":\"" + new string('c', 32) + "\"}").Contains("CREDENTIAL_LITERAL"));
        Check("Detects configured passwords", SourceCheck.ContentFindings("password = \"" + "sensitive-value-42" + "\"").Contains("CREDENTIAL_LITERAL"));
        Check("Allows empty/default configuration", SourceCheck.ContentFindings("{\"SecretKey\":\"\",\"KeyBase64\":\"\"}").Length == 0);
        Check("Allows a publishable key", SourceCheck.ContentFindings("sb_" + "publishable_" + new string('a', 30)).Length == 0);
        Check("Allows explicit placeholders", SourceCheck.ContentFindings("{\"ApiKey\":\"YOUR_API_KEY\"}").Length == 0);
        string synthetic = "sb_" + "secret_smoke_test_only";
        Check("Allows the exact reviewed synthetic HTTP fixture", SourceCheck.ContentFindings("{\"SecretKey\":\"" + synthetic + "\"}").Length == 0);
        Check("A token extending a synthetic prefix is still blocked", SourceCheck.ContentFindings(synthetic + new string('z', 32)).Contains("SUPABASE_SECRET"));
        Check("Fixture-like unknown credentials remain blocked", SourceCheck.ContentFindings("{\"SecretKey\":\"fixture-private-value-123\"}").Contains("CREDENTIAL_LITERAL"));
        Check("Rejects nested runtime and secret paths", SourceCheck.Forbidden("src/Api/bin/a.dll") && SourceCheck.Forbidden("local/secrets.json") && SourceCheck.Forbidden("validation/backups/x/file.cs"));
        Check("Allows source and base configuration paths", !SourceCheck.Forbidden("src/Core/Orders.cs") && !SourceCheck.Forbidden("src/Api/appsettings.json"));
        string root = Path.Combine(Path.GetTempPath(), "ncs-sourcecheck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await SourceCheck.GitAsync(root, "init", "--quiet", "-b", "main");
            await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"), "Console.WriteLine(42);\n");
            await File.WriteAllTextAsync(Path.Combine(root, ".gitignore"), "custom-local/\n");
            SourceCheck.Prepare(root);
            byte[] once = await File.ReadAllBytesAsync(Path.Combine(root, ".gitignore")); SourceCheck.Prepare(root);
            byte[] twice = await File.ReadAllBytesAsync(Path.Combine(root, ".gitignore"));
            Check("Prepare appends once and preserves existing ignores", once.SequenceEqual(twice) && Encoding.UTF8.GetString(once).StartsWith("custom-local/", StringComparison.Ordinal));
            Check("Prepare backs up the original ignore", Directory.GetFiles(Path.Combine(root, "validation", "backups"), "gitignore.backup", SearchOption.AllDirectories).Length == 1);
            string key = "sb_" + "secret_" + new string('t', 30);
            await File.WriteAllTextAsync(Path.Combine(root, ".env"), key);
            Audit clean = await SourceCheck.InspectAsync(root);
            Check("Ignored runtime secrets are not candidates", clean.Findings.Length == 0 && clean.Files.All(x => x.File != ".env"));
            Check("Records the exact candidate hash", clean.Files.Single(x => x.File == "Program.cs").Sha256 == Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root, "Program.cs")))));
            await File.WriteAllTextAsync(Path.Combine(root, "accidental.txt"), key);
            Check("Detects a secret in an untracked text file", (await SourceCheck.InspectAsync(root)).Findings.Any(x => x.File == "accidental.txt" && x.Rule == "SUPABASE_SECRET"));
            File.Delete(Path.Combine(root, "accidental.txt"));
            await SourceCheck.GitAsync(root, "add", "--force", "--", ".env");
            Check("Already tracked ignored files cannot escape the check", (await SourceCheck.InspectAsync(root)).Findings.Any(x => x.File == ".env" && x.Rule == "PRIVATE_OR_RUNTIME_PATH"));
            await SourceCheck.GitAsync(root, "rm", "--cached", "--force", "--", ".env");
            await SourceCheck.GitAsync(root, "add", "--", "Program.cs");
            await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"), "Console.WriteLine(43);\n");
            Check("An existing staged blob requires explicit review", (await SourceCheck.InspectAsync(root)).Findings.Any(x => x.Rule == "ALREADY_STAGED_REQUIRES_REVIEW"));
            File.Delete(Path.Combine(root, "Program.cs"));
            Check("A deleted staged file is not silently skipped", (await SourceCheck.InspectAsync(root)).Findings.Any(x => x.Rule == "MISSING_OR_DELETED_TRACKED_FILE"));
            await SourceCheck.GitAsync(root, "rm", "--cached", "--force", "--", "Program.cs");
            await File.WriteAllBytesAsync(Path.Combine(root, "unknown.bin"), [0, 255, 1, 0]);
            Check("Unknown binary files require review", (await SourceCheck.InspectAsync(root)).Findings.Any(x => x.File == "unknown.bin"));
        }
        finally
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
                Directory.Delete(root, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Console.WriteLine($"TOTAL {passed} passed; {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
