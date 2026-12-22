using System.Diagnostics;
using System.Text;

namespace ADPopusk.Tests;

internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "ADPopusk.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(string name) => Path.Combine(Root, name);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}

internal static class TestPaths
{
    public static string SolutionRoot { get; } = FindSolutionRoot();

    public static string Sample(string project, string targetFramework)
    {
        return FindExecutable(Path.Combine("samples", project), project, targetFramework);
    }

    public static string Tool(string project, string targetFramework)
    {
        return FindExecutable(Path.Combine("tools", project), project, targetFramework);
    }

    private static string FindExecutable(string relativeProjectDirectory, string project, string targetFramework)
    {
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Debug";
        string projectDirectory = Path.Combine(SolutionRoot, relativeProjectDirectory);
        string candidate = Path.Combine(projectDirectory, "bin", configuration, targetFramework, project + ".exe");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        string binDirectory = Path.Combine(projectDirectory, "bin");
        if (Directory.Exists(binDirectory))
        {
            string? fallback = Directory.EnumerateFiles(binDirectory, project + ".exe", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (fallback != null)
            {
                return fallback;
            }
        }

        throw new FileNotFoundException($"{project} was not built. Expected {candidate}.");
    }

    private static string FindSolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ADPopusk.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("ADPopusk.sln was not found above the test output directory.");
    }
}

internal sealed class ProcessResult
{
    public ProcessResult(int exitCode, string standardOutput, string standardError)
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput;
        StandardError = standardError;
    }

    public int ExitCode { get; }
    public string StandardOutput { get; }
    public string StandardError { get; }
}

internal static class AppRunner
{
    public static ProcessResult Run(string exePath, string arguments = "", bool silent = true, int timeoutMs = 60000)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = arguments,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (silent)
        {
            startInfo.Environment["ADPOPUSK_SILENT"] = "1";
        }
        else
        {
            startInfo.Environment.Remove("ADPOPUSK_SILENT");
        }

        startInfo.Environment.Remove("ADPOPUSK_TRACE");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Process could not be started.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(timeoutMs))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // ignore
            }

            throw new TimeoutException($"Process {Path.GetFileName(exePath)} did not exit within {timeoutMs} ms.");
        }

        process.WaitForExit();
        return new ProcessResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    public static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        foreach (string source in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(sourceDirectory, source);
            string destination = Path.Combine(destinationDirectory, relative);
            string? parent = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(source, destination, overwrite: true);
        }
    }
}

internal static class BinarySearch
{
    public static bool ContainsUtf8(byte[] haystack, string needle)
    {
        return haystack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(needle)) >= 0;
    }

    public static bool ContainsUtf16(byte[] haystack, string needle)
    {
        return haystack.AsSpan().IndexOf(Encoding.Unicode.GetBytes(needle)) >= 0;
    }

    public static int IndexOfUtf8(byte[] haystack, string needle)
    {
        return haystack.AsSpan().IndexOf(Encoding.UTF8.GetBytes(needle));
    }

    public static int IndexOfUtf16(byte[] haystack, string needle)
    {
        return haystack.AsSpan().IndexOf(Encoding.Unicode.GetBytes(needle));
    }
}
