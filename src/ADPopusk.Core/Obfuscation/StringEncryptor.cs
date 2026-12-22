using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

internal sealed class StringEncryptionResult
{
    public int StringsEncrypted { get; set; }
}

internal static class StringEncryptor
{
    public static StringEncryptionResult Encrypt(AssemblyDefinition assembly, RuntimeReferences runtime, byte[] key)
    {
        if (key == null || key.Length != 32)
        {
            throw new ArgumentException("AES-256 requires a 32-byte key.", nameof(key));
        }

        var result = new StringEncryptionResult();
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                EncryptType(type, runtime, aes, cache, result);
            }
        }

        return result;
    }

    private static void EncryptType(
        TypeDefinition type,
        RuntimeReferences runtime,
        Aes aes,
        Dictionary<string, string> cache,
        StringEncryptionResult result)
    {
        foreach (var method in type.Methods)
        {
            if (!method.HasBody)
            {
                continue;
            }

            var sites = new List<(Instruction Instruction, string Ciphertext)>();
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.Code != Code.Ldstr || instruction.Operand is not string literal || literal.Length == 0)
                {
                    continue;
                }

                if (!cache.TryGetValue(literal, out string? ciphertext))
                {
                    ciphertext = EncryptValue(aes, literal);
                    cache[literal] = ciphertext;
                }

                sites.Add((instruction, ciphertext));
            }

            if (sites.Count == 0)
            {
                continue;
            }

            foreach (var site in sites)
            {
                site.Instruction.Operand = site.Ciphertext;
                var call = Instruction.Create(OpCodes.Call, runtime.Decode);
                int index = method.Body.Instructions.IndexOf(site.Instruction);
                method.Body.Instructions.Insert(index + 1, call);
                result.StringsEncrypted++;
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            EncryptType(nested, runtime, aes, cache, result);
        }
    }

    private static string EncryptValue(Aes aes, string plaintext)
    {
        aes.GenerateIV();
        byte[] iv = aes.IV;
        byte[] plain = Encoding.UTF8.GetBytes(plaintext);
        using var encryptor = aes.CreateEncryptor();
        byte[] cipher = encryptor.TransformFinalBlock(plain, 0, plain.Length);
        byte[] payload = new byte[iv.Length + cipher.Length];
        Buffer.BlockCopy(iv, 0, payload, 0, iv.Length);
        Buffer.BlockCopy(cipher, 0, payload, iv.Length, cipher.Length);
        return Convert.ToBase64String(payload);
    }
}
