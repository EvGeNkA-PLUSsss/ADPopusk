using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ADPopusk.Runtime
{
    /// <summary>
    /// Runtime guard injected into protected assemblies by ADPopusk.
    /// Public members are referenced from the protected assembly's IL, so their names are part of the contract.
    /// </summary>
    public static class Guard
    {
        // Replaced by the protector at build time. Do not change without updating RuntimePatcher.
        private const string RawKeyPlaceholder = "ADPOPUSK_KEY_PLACEHOLDER_0000000000000000000000000000000000000000000000";
        private const string WrappedKeyPlaceholder = "ADPOPUSK_WRAPPED_KEY_PLACEHOLDER_0000000000000000000000000000000000000000";
        private const string OpaquePlaceholder = "ADPOPUSK_OPAQUE_PLACEHOLDER";

        private static int _initialized;
        private static int _decodeCounter;
        private static int _antiDebug;
        private static byte[] _stringKey;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern bool IsDebuggerPresent();

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern bool CheckRemoteDebuggerPresent(IntPtr hProcess, ref bool isDebuggerPresent);

        [DllImport("kernel32.dll", SetLastError = false)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")]
        private static extern int NtQueryInformationProcessPtr(IntPtr process, int infoClass, ref IntPtr info, int length, out int returnLength);

        [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")]
        private static extern int NtQueryInformationProcessInt(IntPtr process, int infoClass, ref int info, int length, out int returnLength);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Initialize(string modulusBase64, string exponentBase64, bool antiDebug)
        {
            if (Volatile.Read(ref _initialized) == 1)
            {
                return;
            }

            try
            {
                Assembly target = Assembly.GetCallingAssembly();
                Volatile.Write(ref _antiDebug, antiDebug ? 1 : 0);

                bool verifyIntegrity = !string.IsNullOrEmpty(modulusBase64) && !string.IsNullOrEmpty(exponentBase64);
                if (verifyIntegrity)
                {
                    VerifyManifestAndDeriveKey(target, modulusBase64, exponentBase64);
                }
                else
                {
                    _stringKey = Convert.FromBase64String(RawKeyPlaceholder);
                }

                if (antiDebug)
                {
                    CheckDebugger();
                }

                Interlocked.Exchange(ref _initialized, 1);
                Trace("init completed");
            }
            catch
            {
                Fail("\u0426\u0435\u043b\u043e\u0441\u0442\u043d\u043e\u0441\u0442\u044c \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f \u043d\u0430\u0440\u0443\u0448\u0435\u043d\u0430. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void CheckDebugger()
        {
            try
            {
                if (Debugger.IsAttached)
                {
                    Fail("\u041e\u0431\u043d\u0430\u0440\u0443\u0436\u0435\u043d\u0430 \u043e\u0442\u043b\u0430\u0434\u043a\u0430 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                }

                IntPtr process = GetCurrentProcess();
                if (IsDebuggerPresent())
                {
                    Fail("\u041e\u0431\u043d\u0430\u0440\u0443\u0436\u0435\u043d\u0430 \u043e\u0442\u043b\u0430\u0434\u043a\u0430 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                }

                bool remote = false;
                if (CheckRemoteDebuggerPresent(process, ref remote) && remote)
                {
                    Fail("\u041e\u0431\u043d\u0430\u0440\u0443\u0436\u0435\u043d\u0430 \u043e\u0442\u043b\u0430\u0434\u043a\u0430 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                }

                IntPtr debugPort = IntPtr.Zero;
                int status = NtQueryInformationProcessPtr(process, 7, ref debugPort, IntPtr.Size, out _);
                if (status == 0 && debugPort != IntPtr.Zero)
                {
                    Fail("\u041e\u0431\u043d\u0430\u0440\u0443\u0436\u0435\u043d\u0430 \u043e\u0442\u043b\u0430\u0434\u043a\u0430 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                }

                IntPtr debugObject = IntPtr.Zero;
                status = NtQueryInformationProcessPtr(process, 0x1E, ref debugObject, IntPtr.Size, out _);
                if (status == 0 && debugObject != IntPtr.Zero)
                {
                    Fail("\u041e\u0431\u043d\u0430\u0440\u0443\u0436\u0435\u043d\u0430 \u043e\u0442\u043b\u0430\u0434\u043a\u0430 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                }

                int debugFlags = 1;
                status = NtQueryInformationProcessInt(process, 0x1F, ref debugFlags, sizeof(int), out _);
                if (status == 0 && debugFlags == 0)
                {
                    Fail("\u041e\u0431\u043d\u0430\u0440\u0443\u0436\u0435\u043d\u0430 \u043e\u0442\u043b\u0430\u0434\u043a\u0430 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                }
            }
            catch
            {
                // If an anti-debug API is unavailable, keep running rather than breaking the app.
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static byte[] GetStringKey()
        {
            if (Volatile.Read(ref _initialized) != 1 || _stringKey == null)
            {
                Fail("\u0421\u043b\u0443\u0436\u0435\u0431\u043d\u044b\u0435 \u0434\u0430\u043d\u043d\u044b\u0435 \u043f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u044f \u043f\u043e\u0432\u0440\u0435\u0436\u0434\u0435\u043d\u044b. \u0417\u0430\u043f\u0443\u0441\u043a \u043f\u0440\u0435\u043a\u0440\u0430\u0449\u0451\u043d.");
                return new byte[0];
            }

            if (Volatile.Read(ref _antiDebug) == 1)
            {
                int counter = Interlocked.Increment(ref _decodeCounter);
                if ((counter & 63) == 0)
                {
                    CheckDebugger();
                }
            }

            return _stringKey;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int OpaqueValue()
        {
            return Opaque;
        }

        private static readonly int Opaque = int.Parse(OpaquePlaceholder, NumberStyles.Integer, CultureInfo.InvariantCulture);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Decoy()
        {
            // Dead path target for opaque predicates. Intentionally does nothing.
            Thread.SpinWait(1);
        }

        private static void VerifyManifestAndDeriveKey(Assembly target, string modulusBase64, string exponentBase64)
        {
            string targetPath = target == null ? null : target.Location;
            if (string.IsNullOrEmpty(targetPath) || !File.Exists(targetPath))
            {
                throw new InvalidOperationException("Target assembly location is unavailable.");
            }

            string runtimePath = typeof(Guard).Assembly.Location;
            if (string.IsNullOrEmpty(runtimePath) || !File.Exists(runtimePath))
            {
                throw new InvalidOperationException("Runtime assembly location is unavailable.");
            }

            string manifestPath = targetPath + ".adp";
            if (!File.Exists(manifestPath))
            {
                throw new InvalidOperationException("Integrity manifest is missing.");
            }

            string[] lines = File.ReadAllLines(manifestPath, Encoding.UTF8);
            if (lines.Length < 7)
            {
                throw new InvalidOperationException("Integrity manifest is malformed.");
            }

            if (!string.Equals(lines[0], "ADPOPUSK-MANIFEST-1", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Integrity manifest version is unsupported.");
            }

            string targetFile = lines[2];
            string expectedTargetHash = lines[3];
            string runtimeFile = lines[4];
            string expectedRuntimeHash = lines[5];

            if (!string.Equals(Path.GetFileName(targetPath), targetFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Integrity manifest target does not match.");
            }

            if (!string.Equals(Path.GetFileName(runtimePath), runtimeFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Integrity manifest runtime does not match.");
            }

            string payload = string.Join("\n", lines, 0, 6);
            byte[] signature = Convert.FromBase64String(lines[6]);

            using (RSA rsa = RSA.Create())
            {
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = Convert.FromBase64String(modulusBase64),
                    Exponent = Convert.FromBase64String(exponentBase64)
                });

                if (!rsa.VerifyData(Encoding.UTF8.GetBytes(payload), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    throw new InvalidOperationException("Integrity manifest signature is invalid.");
                }
            }

            string actualTargetHash = HashFile(targetPath);
            if (!string.Equals(actualTargetHash, expectedTargetHash, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(actualTargetHash, lines[3], StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Target hash mismatch.");
            }

            string actualRuntimeHash = HashFile(runtimePath);
            if (!string.Equals(actualRuntimeHash, expectedRuntimeHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Runtime hash mismatch.");
            }

            string wrapped = WrappedKeyPlaceholder;
            if (string.IsNullOrEmpty(wrapped))
            {
                throw new InvalidOperationException("Wrapped string key is missing.");
            }

            byte[] blob = Convert.FromBase64String(wrapped);
            if (blob.Length <= 16)
            {
                throw new InvalidOperationException("Wrapped string key is malformed.");
            }

            byte[] iv = new byte[16];
            byte[] cipher = new byte[blob.Length - 16];
            Buffer.BlockCopy(blob, 0, iv, 0, 16);
            Buffer.BlockCopy(blob, 16, cipher, 0, cipher.Length);

            byte[] kek;
            using (SHA256 sha = SHA256.Create())
            {
                kek = sha.ComputeHash(Encoding.UTF8.GetBytes("ADPOPUSK-KEYWRAP-V1:" + actualTargetHash));
            }

            using (Aes aes = Aes.Create())
            {
                aes.Key = kek;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (ICryptoTransform decryptor = aes.CreateDecryptor())
                {
                    byte[] key = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
                    if (key.Length != 32)
                    {
                        throw new InvalidOperationException("Wrapped string key has an invalid length.");
                    }

                    _stringKey = key;
                }
            }
        }

        internal static string HashFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        internal static string ToHex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
            {
                sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        private static void Trace(string message)
        {
            if (string.Equals(Environment.GetEnvironmentVariable("ADPOPUSK_TRACE"), "1", StringComparison.Ordinal))
            {
                try
                {
                    Console.Error.WriteLine("[ADPopusk] " + message);
                }
                catch
                {
                    // ignore
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Fail(string message)
        {
            try
            {
                Console.Error.WriteLine(message);
            }
            catch
            {
                // ignore
            }

            if (!string.Equals(Environment.GetEnvironmentVariable("ADPOPUSK_SILENT"), "1", StringComparison.Ordinal))
            {
                try
                {
                    MessageBoxW(IntPtr.Zero, message, "ADPopusk", 0x10);
                }
                catch
                {
                    // ignore
                }
            }

            Environment.Exit(13);
        }
    }

    /// <summary>
    /// String literal decoder called from injected IL.
    /// </summary>
    public static class StringCipher
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, string> Cache = new Dictionary<string, string>(StringComparer.Ordinal);

        public static string Decode(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            lock (Sync)
            {
                string cached;
                if (Cache.TryGetValue(value, out cached))
                {
                    return cached;
                }
            }

            byte[] data = Convert.FromBase64String(value);
            if (data.Length <= 16)
            {
                throw new InvalidOperationException("Invalid protected string payload.");
            }

            byte[] iv = new byte[16];
            byte[] cipher = new byte[data.Length - 16];
            Buffer.BlockCopy(data, 0, iv, 0, 16);
            Buffer.BlockCopy(data, 16, cipher, 0, cipher.Length);

            using (Aes aes = Aes.Create())
            {
                aes.Key = Guard.GetStringKey();
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                using (ICryptoTransform decryptor = aes.CreateDecryptor())
                {
                    byte[] plain = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
                    string result = Encoding.UTF8.GetString(plain);
                    lock (Sync)
                    {
                        Cache[value] = result;
                    }

                    return result;
                }
            }
        }
    }
}
