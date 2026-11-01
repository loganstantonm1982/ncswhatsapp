using System.Text;
using System.Text.Json;

namespace Ncs.Connect.Checks;

internal static class MfaLiveCli
{
    internal static async Task<int> RunAsync(bool showPassword)
    {
        if (Console.IsInputRedirected)
        {
            Console.WriteLine("Hay chay truc tiep trong CMD. Khong truyen mat khau hoac ma TOTP qua dong lenh/tep.");
            return 2;
        }
        Console.WriteLine("NCS Connect - KIEM TRA MFA API A/B (22 phep kiem tra)");
        Console.WriteLine("Giu API https://localhost:5081 dang chay. A la quan tri vien da thiet lap TOTP; B la khach hang thuong.");
        Console.WriteLine("Chi doc du lieu quan tri. Khong gui tin, doi webhook, cap ngay, tao key hay ghi thanh toan.");
        Console.WriteLine(showPassword ? "Hien thi mat khau: BAT. Khong gui cac dong nhap mat khau/ma xac thuc vao chat." : "Hien thi mat khau: TAT. Co the dung --live-mfa --show-password de bat.");
        Console.Write("Email A: "); string emailA = (Console.ReadLine() ?? "").Trim();
        string passwordA = Password("Mat khau A: ", showPassword);
        Console.Write("Email B: "); string emailB = (Console.ReadLine() ?? "").Trim();
        string passwordB = Password("Mat khau B: ", showPassword);
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        MfaLiveReport report;
        try
        {
            using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
            report = await new MfaLiveCheck(http, Console.WriteLine).RunAsync(emailA, passwordA, emailB, passwordB, ct =>
            {
                ct.ThrowIfCancellationRequested();
                Console.Write("Ma TOTP 6 so hien tai cua NCS Connect A (hien thi): ");
                return ReadCodeAsync(ct);
            }, stop.Token);
        }
        finally { passwordA = passwordB = ""; Console.CancelKeyPress -= cancel; }
        foreach (var result in report.Results)
            Console.WriteLine($"{(result.Passed ? "PASS" : "FAIL")} {result.Name}: {result.Detail}");
        Console.WriteLine($"TOTAL {report.Passed} passed; {report.Failed} failed; COMPLETE={report.Completed}");
        Console.WriteLine(report.Success ? "MFA API CHECK PASSED" : "CHUA DAT: kiem tra bo do hoac loi khong duoc tinh la thanh cong.");
        try
        {
            string folder = Path.Combine(Directory.GetCurrentDirectory(), "validation", "live-mfa"); Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "mfa-api-" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("Bao cao (khong chua email/mat khau/ma TOTP/token/noi dung du lieu): " + path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Console.WriteLine("Chua luu duoc bao cao. Hay giu cac dong PASS/FAIL va TOTAL, bo cac dong nhap thong tin dang nhap."); }
        return report.Success ? 0 : 1;
    }

    private static async Task<string> ReadCodeAsync(CancellationToken ct)
    {
        var value = new StringBuilder();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!Console.KeyAvailable) { await Task.Delay(40, ct); continue; }
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return value.ToString().Trim(); }
            if (key.Key == ConsoleKey.Escape) { Console.WriteLine(); return ""; }
            if (key.Key == ConsoleKey.Backspace)
            { if (value.Length > 0) { value.Length--; Console.Write("\b \b"); } continue; }
            if (!char.IsControl(key.KeyChar) && value.Length < 32) { value.Append(key.KeyChar); Console.Write(key.KeyChar); }
        }
    }

    private static string Password(string prompt, bool visible)
    {
        Console.Write(prompt);
        if (visible) return Console.ReadLine() ?? "";
        var buffer = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return buffer.ToString(); }
            if (key.Key == ConsoleKey.Escape) { Console.WriteLine(); return ""; }
            if (key.Key == ConsoleKey.Backspace) { if (buffer.Length > 0) buffer.Length--; continue; }
            if (!char.IsControl(key.KeyChar) && buffer.Length < 1024) buffer.Append(key.KeyChar);
        }
    }
}
