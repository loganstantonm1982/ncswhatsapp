using System.Text;
using System.Text.Json;
using Ncs.Connect.Checks;

Console.OutputEncoding = Encoding.UTF8;
if (args is ["--self-test-mfa"]) return await MfaLiveSelfTests.RunAsync();
if (args is ["--live-mfa"] or ["--live-mfa", "--show-password"]) return await MfaLiveCli.RunAsync(args.Length == 2);
if (args.Length == 1 && args[0] == "--self-test") return await SelfTests.RunAsync();
bool showPassword = args is ["--live", "--show-password"];
if (args is not ["--live"] && !showPassword)
{
    Console.WriteLine("NCS Connect - kiem tra quyen doc A/B. Dung --live, --live --show-password hoac --self-test. MFA: --live-mfa [--show-password] hoac --self-test-mfa.");
    return 2;
}
if (Console.IsInputRedirected)
{
    Console.WriteLine("Hay chay truc tiep trong CMD de nhap tai khoan. Khong truyen mat khau qua dong lenh.");
    return 2;
}
Console.WriteLine("NCS Connect - KIEM TRA API A/B");
Console.WriteLine("Giu API https://localhost:5081 dang chay. A la tai khoan co Gabriela, B la tai khoan vua tao.");
Console.WriteLine("Chi kiem tra quyen doc; khong gui tin, khong doi webhook, khong ngat ket noi.");
Console.WriteLine(showPassword ? "Hien thi mat khau: BAT (nhap hoac dan, sua noi dung roi nhan Enter)." : "Hien thi mat khau: TAT. Dung --live --show-password de bat.");
Console.Write("Email A: "); string emailA = (Console.ReadLine() ?? "").Trim();
string passwordA = Password("Mat khau A: ", showPassword);
Console.Write("Email B: "); string emailB = (Console.ReadLine() ?? "").Trim();
string passwordB = Password("Mat khau B: ", showPassword);
if (string.IsNullOrWhiteSpace(emailA) || string.IsNullOrWhiteSpace(emailB) || string.IsNullOrEmpty(passwordA) || string.IsNullOrEmpty(passwordB))
{
    Console.WriteLine("Chua nhap du hai tai khoan. Chua thuc hien kiem tra.");
    return 2;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
var report = await new IsolationCheck(http, Console.WriteLine).RunAsync(emailA, passwordA, emailB, passwordB, stop.Token);
passwordA = passwordB = "";
foreach (var result in report.Results)
    Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")} {result.Name}: {result.Detail}");
Console.WriteLine($"TOTAL {report.Passed} passed; {report.Failed} failed; COMPLETE={report.Completed}");
if (report.Success) Console.WriteLine("READ ISOLATION CHECK PASSED");
else Console.WriteLine("CHUA DAT: cac muc chua chay khong duoc tinh la thanh cong.");
try
{
    string folder = Path.Combine(Directory.GetCurrentDirectory(), "validation", "live-isolation");
    Directory.CreateDirectory(folder);
    string path = Path.Combine(folder, "read-isolation-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json");
    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine("Bao cao (khong chua mat khau/token/noi dung hoi thoai): " + path);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{ Console.WriteLine("Chua luu duoc bao cao. Ket qua tren CMD van co gia tri; hay giu dong TOTAL."); }
return report.Success ? 0 : 1;

static string Password(string prompt, bool visible)
{
    Console.Write(prompt);
    if (visible) return Console.ReadLine() ?? "";
    var buffer = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return buffer.ToString(); }
        if (key.Key == ConsoleKey.Backspace) { if (buffer.Length > 0) buffer.Length--; continue; }
        if (key.Key == ConsoleKey.Escape) { Console.WriteLine(); return ""; }
        if (!char.IsControl(key.KeyChar) && buffer.Length < 1024) buffer.Append(key.KeyChar);
    }
}
