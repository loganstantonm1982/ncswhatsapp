using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ncs.Connect.Core;

/// <summary>Encrypted immutable local operation, scoped to server, NCS user and purpose.</summary>
public sealed class KeyOperationJournal<T> where T : class
{
    private sealed record Envelope(int Version, string Server, Guid UserId, string Purpose, T Value);
    private readonly string _path, _server, _purpose;
    private readonly Guid _user;
    private readonly IAdminJournalProtection _protection;
    private readonly Func<T, Guid> _id;
    private readonly Action<T> _validate;
    private readonly string _storageError, _pendingError;
    public KeyOperationJournal(string directory, Uri server, Guid user, string purpose, IAdminJournalProtection protection,
        Func<T, Guid> id, Action<T> validate, string storageError = "KEY_LOCAL_SAVE_FAILED", string pendingError = "KEY_PENDING")
    {
        if (user == Guid.Empty) throw new ConnectException("AUTH_REQUIRED", 401);
        if (purpose is not ("key-issue" or "key-redeem" or "billing-command")) throw new ArgumentOutOfRangeException(nameof(purpose));
        _server = InboxClient.ValidateServer(server.AbsoluteUri).AbsoluteUri; _user = user; _purpose = purpose;
        _protection = protection; _id = id; _validate = validate; _storageError = storageError; _pendingError = pendingError;
        string partition = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_server + "|" + user.ToString("D") + "|" + purpose)));
        _path = Path.Combine(Path.GetFullPath(directory), partition + ".bin");
    }
    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    private T? Read()
    {
        if (!File.Exists(_path)) return null;
        if (new FileInfo(_path).Length > 131072) throw new ConnectException(_storageError);
        byte[] plain = _protection.Unprotect(File.ReadAllBytes(_path));
        try
        {
            var e = JsonSerializer.Deserialize<Envelope>(plain, Wire.Json);
            if (e is null || e.Version != 1 || e.Server != _server || e.UserId != _user || e.Purpose != _purpose || e.Value is null)
                throw new ConnectException(_storageError);
            try { _validate(e.Value); }
            catch (ConnectException) { throw new ConnectException(_storageError); }
            return e.Value;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    private static bool StorageFailure(Exception e) => e is IOException or UnauthorizedAccessException or CryptographicException or JsonException;
    public T? Load()
    {
        try { using var held = Lock(); return Read(); }
        catch (Exception e) when (StorageFailure(e)) { throw new ConnectException(_storageError); }
    }
    public void Save(T value)
    {
        _validate(value);
        try
        {
            using var held = Lock(); var existing = Read();
            if (existing is not null)
            {
                if (!EqualityComparer<T>.Default.Equals(existing, value)) throw new ConnectException(_pendingError);
                return;
            }
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, _server, _user, _purpose, value), Wire.Json);
            byte[] encrypted;
            try { encrypted = _protection.Protect(plain); } finally { CryptographicOperations.ZeroMemory(plain); }
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                { file.Write(encrypted); file.Flush(true); }
                File.Move(temp, _path);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (StorageFailure(e)) { throw new ConnectException(_storageError); }
    }
    public void Clear(Guid expectedId)
    {
        try
        {
            using var held = Lock(); var existing = Read();
            if (existing is null) return;
            if (_id(existing) != expectedId) throw new ConnectException(_pendingError);
            File.Delete(_path);
        }
        catch (Exception e) when (StorageFailure(e)) { throw new ConnectException(_storageError); }
    }
}
