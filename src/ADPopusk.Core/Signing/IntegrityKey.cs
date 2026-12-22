using System.Security.Cryptography;
using System.Text;

namespace ADPopusk.Core.Signing;

/// <summary>
/// RSA key pair used to sign the integrity manifest. The private key stays on the protector's
/// machine; only the public parameters are embedded into the protected assembly.
/// </summary>
internal sealed class IntegrityKey : IDisposable
{
    private const string KeyFileName = "integrity-private.pem";

    private IntegrityKey(RSA rsa)
    {
        Rsa = rsa;
        RSAParameters publicParameters = rsa.ExportParameters(false);
        ModulusBase64 = Convert.ToBase64String(publicParameters.Modulus ?? Array.Empty<byte>());
        ExponentBase64 = Convert.ToBase64String(publicParameters.Exponent ?? Array.Empty<byte>());
    }

    private RSA Rsa { get; }

    public string ModulusBase64 { get; }
    public string ExponentBase64 { get; }

    public byte[] Sign(string payload)
    {
        return Rsa.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public static IntegrityKey LoadOrCreate(string? keyDirectory = null)
    {
        string directory = string.IsNullOrWhiteSpace(keyDirectory)
            ? GetDefaultDirectory()
            : Path.GetFullPath(keyDirectory);
        Directory.CreateDirectory(directory);

        string path = Path.Combine(directory, KeyFileName);
        if (!File.Exists(path))
        {
            using RSA generated = RSA.Create(2048);
            string pem = generated.ExportPkcs8PrivateKeyPem();
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tempPath, pem, new UTF8Encoding(false));
            try
            {
                File.Move(tempPath, path);
            }
            catch (IOException)
            {
                // Another protector instance created the key first.
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // ignore
                }
            }
        }

        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(File.ReadAllText(path));
        }
        catch
        {
            rsa.Dispose();
            throw;
        }

        return new IntegrityKey(rsa);
    }

    public static string GetDefaultDirectory()
    {
        string baseDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            baseDirectory = AppContext.BaseDirectory;
        }

        return Path.Combine(baseDirectory, "ADPopusk", "keys");
    }

    public void Dispose()
    {
        Rsa.Dispose();
    }
}
