using System.Security.Cryptography;
using System.Text;

namespace Ncs.Connect.Core;

public static class WebhookSignature
{
    public static bool Verify(ReadOnlySpan<byte> body, string? signature, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || signature is null || signature.Length != 71 ||
            !signature.StartsWith("sha256=", StringComparison.Ordinal)) return false;
        byte[] claimed;
        try { claimed = Convert.FromHexString(signature[7..]); }
        catch (FormatException) { return false; }
        byte[] expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        return CryptographicOperations.FixedTimeEquals(claimed, expected);
    }
    public static string Digest(ReadOnlySpan<byte> body) => Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
}

/// <summary>The master key belongs to server configuration, separate from the database.</summary>
public sealed class TokenVault
{
    private readonly byte[] _key;
    public TokenVault(string keyBase64)
    {
        _key = Convert.FromBase64String(keyBase64);
        if (_key.Length != 32) throw new ArgumentException("A 32-byte master key is required.");
    }
    private static byte[] Context(Guid id) => Encoding.UTF8.GetBytes("Ncs.Connect/channel/v1/" + id.ToString("D"));
    public string Encrypt(Guid connectionId, string value) => Encrypt(Context(connectionId), value);
    public string EncryptApp(string appId, string purpose, string value) => Encrypt(Encoding.UTF8.GetBytes("Ncs.Connect/meta-app/v1/"+appId+"/"+purpose),value);
    public string DecryptApp(string appId, string purpose, string envelope) => Decrypt(Encoding.UTF8.GetBytes("Ncs.Connect/meta-app/v1/"+appId+"/"+purpose),envelope);
    private string Encrypt(byte[] context, string value)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12), plaintext = Encoding.UTF8.GetBytes(value);
        byte[] cipher = new byte[plaintext.Length], tag = new byte[16];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plaintext, cipher, tag, context);
        CryptographicOperations.ZeroMemory(plaintext);
        return "v1." + Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }
    public string Decrypt(Guid connectionId, string envelope) => Decrypt(Context(connectionId),envelope);
    private string Decrypt(byte[] context, string envelope)
    {
        if (!envelope.StartsWith("v1.", StringComparison.Ordinal)) throw new CryptographicException("Unknown key envelope.");
        byte[] value = Convert.FromBase64String(envelope[3..]);
        if (value.Length < 28) throw new CryptographicException("Invalid key envelope.");
        byte[] plaintext = new byte[value.Length - 28];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(value.AsSpan(0, 12), value.AsSpan(28), value.AsSpan(12, 16), plaintext, context);
        try { return Encoding.UTF8.GetString(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
}
