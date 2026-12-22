using System.Security.Cryptography;
using System.Text;

namespace ADPopusk.Core.Signing;

/// <summary>
/// Wraps the per-build AES key with a KEK derived from the final target file hash.
/// A patched target produces a different hash and therefore cannot unwrap the string key.
/// </summary>
internal static class IntegrityKeyWrap
{
    private const string Context = "ADPOPUSK-KEYWRAP-V1:";

    public static string Wrap(byte[] key, string targetHashHex)
    {
        if (key == null || key.Length != 32)
        {
            throw new ArgumentException("AES-256 key expected.", nameof(key));
        }

        byte[] kek;
        using (SHA256 sha = SHA256.Create())
        {
            kek = sha.ComputeHash(Encoding.UTF8.GetBytes(Context + targetHashHex));
        }

        using Aes aes = Aes.Create();
        aes.Key = kek;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();
        byte[] iv = aes.IV;

        using ICryptoTransform encryptor = aes.CreateEncryptor();
        byte[] cipher = encryptor.TransformFinalBlock(key, 0, key.Length);
        byte[] blob = new byte[iv.Length + cipher.Length];
        Buffer.BlockCopy(iv, 0, blob, 0, iv.Length);
        Buffer.BlockCopy(cipher, 0, blob, iv.Length, cipher.Length);
        return Convert.ToBase64String(blob);
    }
}
