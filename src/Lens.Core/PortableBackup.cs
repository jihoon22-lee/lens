using System.Security.Cryptography;
using System.Text;

namespace Lens.Core;

// Cross-PC passphrase-protected backup container (PBKDF2-SHA256 + AES-256-GCM).
public static class PortableBackup
{
    static ReadOnlySpan<byte> Magic => "LENSBK2\0"u8;
    const int SaltLength = 16;
    const int NonceLength = 12;
    const int TagLength = 16;
    const int KeyLength = 32;
    const int Iterations = 600_000;
    const int HeaderLength = 8 + SaltLength + NonceLength + TagLength;

    public static bool IsPortable(byte[] bytes) =>
        bytes is { Length: > HeaderLength } && bytes.AsSpan(0, 8).SequenceEqual(Magic);

    public static byte[] Seal(byte[] plaintext, string passphrase)
    {
        if (string.IsNullOrEmpty(passphrase) || passphrase.Length < 8 || passphrase.Length > 256)
            throw new InvalidDataException("백업 암호는 8자 이상 256자 이하로 입력하세요.");
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var key = DeriveKey(passphrase, salt);
        var output = new byte[HeaderLength + plaintext.Length];
        Magic.CopyTo(output.AsSpan(0, 8));
        salt.CopyTo(output.AsSpan(8, SaltLength));
        nonce.CopyTo(output.AsSpan(8 + SaltLength, NonceLength));
        var aad = output.AsSpan(0, 8 + SaltLength + NonceLength);
        var tag = output.AsSpan(8 + SaltLength + NonceLength, TagLength);
        var cipher = output.AsSpan(HeaderLength);
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Encrypt(nonce, plaintext, cipher, tag, aad);
            return output;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static byte[] Open(byte[] container, string passphrase)
    {
        if (!IsPortable(container) || string.IsNullOrEmpty(passphrase))
            throw new InvalidDataException("암호가 일치하지 않거나 손상된 백업입니다.");
        var salt = container.AsSpan(8, SaltLength);
        var nonce = container.AsSpan(8 + SaltLength, NonceLength);
        var aad = container.AsSpan(0, 8 + SaltLength + NonceLength);
        var tag = container.AsSpan(8 + SaltLength + NonceLength, TagLength);
        var cipher = container.AsSpan(HeaderLength);
        var key = DeriveKey(passphrase, salt);
        var plaintext = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagLength);
            aes.Decrypt(nonce, cipher, tag, plaintext, aad);
            return plaintext;
        }
        catch (CryptographicException)
        {
            throw new InvalidDataException("암호가 일치하지 않거나 손상된 백업입니다.");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    static byte[] DeriveKey(string passphrase, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, Iterations, HashAlgorithmName.SHA256, KeyLength);
}
