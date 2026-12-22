using System.Diagnostics;

namespace ADPopusk.Core.Signing;

internal sealed class SigningResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
}

internal static class AuthenticodeSigner
{
    public static SigningResult Sign(string filePath, string pfxPath, string? password, string? timestampUrl)
    {
        string? signtool = FindSignTool();
        if (signtool == null)
        {
            return new SigningResult
            {
                Success = false,
                Message = "signtool.exe не найден. Установите Windows SDK или уберите PFX из настроек."
            };
        }

        var arguments = new List<string>
        {
            "sign",
            "/fd", "SHA256",
            "/f", pfxPath
        };

        if (!string.IsNullOrEmpty(password))
        {
            arguments.Add("/p");
            arguments.Add(password);
        }

        if (!string.IsNullOrWhiteSpace(timestampUrl))
        {
            arguments.Add("/tr");
            arguments.Add(timestampUrl);
            arguments.Add("/td");
            arguments.Add("SHA256");
        }

        arguments.Add(filePath);

        var startInfo = new ProcessStartInfo
        {
            FileName = signtool,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process == null)
            {
                return new SigningResult { Success = false, Message = "Не удалось запустить signtool." };
            }

            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode == 0)
            {
                return new SigningResult { Success = true, Message = "Подпись Authenticode добавлена." };
            }

            string detail = string.IsNullOrWhiteSpace(error) ? output : error;
            return new SigningResult
            {
                Success = false,
                Message = $"signtool завершился с кодом {process.ExitCode}: {detail.Trim()}"
            };
        }
        catch (Exception ex)
        {
            return new SigningResult { Success = false, Message = $"Ошибка запуска signtool: {ex.Message}" };
        }
    }

    private static string? FindSignTool()
    {
        string? onPath = FindOnPath("signtool.exe");
        if (onPath != null)
        {
            return onPath;
        }

        string kitsRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits", "10", "bin");
        if (!Directory.Exists(kitsRoot))
        {
            return null;
        }

        foreach (string versionDir in Directory.EnumerateDirectories(kitsRoot).OrderByDescending(d => d))
        {
            foreach (string arch in new[] { "x64", "x86", "arm64" })
            {
                string candidate = Path.Combine(versionDir, arch, "signtool.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static string? FindOnPath(string executable)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(directory.Trim(), executable);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }
}
