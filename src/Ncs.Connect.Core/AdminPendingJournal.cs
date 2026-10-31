using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ncs.Connect.Core;

public interface IAdminJournalProtection
{
    byte[] Protect(byte[] bytes);
    byte[] Unprotect(byte[] bytes);
}

/// <summary>One unresolved command per server/operator; immutable until resolved.</summary>
public sealed class AdminPendingJournal
{
    private sealed record Envelope(int Version, string Server, Guid ActorId, AdminSubscriptionChange Change);
    private readonly string _directory, _path, _server;
    private readonly Guid _actor;
    private readonly IAdminJournalProtection _protection;
    public AdminPendingJournal(string directory, Uri server, Guid actorId, IAdminJournalProtection protection)
    {
        if (actorId == Guid.Empty) throw new ConnectException("AUTH_REQUIRED", 401);
        _directory = Path.GetFullPath(directory); _server = InboxClient.ValidateServer(server.AbsoluteUri).AbsoluteUri;
        _actor = actorId; _protection = protection;
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_server + "|" + actorId.ToString("D"))));
        _path = Path.Combine(_directory, key + ".bin");
    }
    private FileStream Lock()
    {
        Directory.CreateDirectory(_directory);
        return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    private AdminSubscriptionChange? Read()
    {
        if (!File.Exists(_path)) return null;
        if (new FileInfo(_path).Length > 131072) throw new ConnectException("ADMIN_JOURNAL_UNAVAILABLE");
        byte[] plain = _protection.Unprotect(File.ReadAllBytes(_path));
        try
        {
            var item = JsonSerializer.Deserialize<Envelope>(plain, Wire.Json);
            if (item is null || item.Version != 1 || item.Server != _server || item.ActorId != _actor || item.Change is null)
                throw new ConnectException("ADMIN_JOURNAL_UNAVAILABLE");
            AdminInput.Validate(item.Change); return item.Change;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public AdminSubscriptionChange? Load()
    {
        try { using var held = Lock(); return Read(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { throw new ConnectException("ADMIN_JOURNAL_UNAVAILABLE"); }
    }
    public void Save(AdminSubscriptionChange change)
    {
        AdminInput.Validate(change);
        try
        {
            using var held = Lock();
            var current = Read();
            if (current is not null)
            {
                if (current != change) throw new ConnectException("ADMIN_CHANGE_PENDING");
                return;
            }
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, _server, _actor, change), Wire.Json);
            byte[] encrypted;
            try { encrypted = _protection.Protect(plain); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                { file.Write(encrypted); file.Flush(true); }
                File.Move(temporary, _path);
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { throw new ConnectException("ADMIN_JOURNAL_UNAVAILABLE"); }
    }
    public void Clear(Guid expectedRequestId)
    {
        try
        {
            using var held = Lock();
            var current = Read();
            if (current is null) return;
            if (current.ClientRequestId != expectedRequestId) throw new ConnectException("ADMIN_CHANGE_PENDING");
            File.Delete(_path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { throw new ConnectException("ADMIN_JOURNAL_UNAVAILABLE"); }
    }
}
