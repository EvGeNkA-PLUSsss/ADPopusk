using ADPopusk.Core.Analysis;

namespace ADPopusk.Tests;

public sealed class AnalyzerTests
{
    [Fact]
    public void Analyze_AppHost_ResolvesManagedAssembly()
    {
        string sample = TestPaths.Sample("SampleApp", "net9.0");

        var report = AssemblyAnalyzer.Analyze(sample);

        Assert.True(report.IsManagedAssembly);
        Assert.True(report.IsAppHost);
        Assert.True(report.Supported);
        Assert.True(report.IsExecutable);
        Assert.Equal(Path.GetFullPath(sample), report.RequestedPath);
        Assert.EndsWith("SampleApp.dll", report.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(".NET", report.RuntimeFamily);
        Assert.Contains("SampleApp", report.AssemblyName, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_ManagedDllDirectly_DoesNotNeedAppHost()
    {
        string exe = TestPaths.Sample("SampleApp", "net9.0");
        string dll = Path.ChangeExtension(exe, ".dll");

        var report = AssemblyAnalyzer.Analyze(dll);

        Assert.True(report.IsManagedAssembly);
        Assert.False(report.IsAppHost);
        Assert.True(report.Supported);
    }

    [Fact]
    public void Analyze_SampleApp_DetectsReflectionAndSerialization()
    {
        var report = AssemblyAnalyzer.Analyze(TestPaths.Sample("SampleApp", "net9.0"));

        Assert.True(report.UsesReflection);
        Assert.True(report.UsesSerialization);
        Assert.True(report.StringLiteralCount > 10);
        Assert.True(report.TypeCount > 5);
    }

    [Fact]
    public void Analyze_NativeExe_IsRejected()
    {
        string nativeExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");

        var report = AssemblyAnalyzer.Analyze(nativeExe);

        Assert.False(report.IsManagedAssembly);
        Assert.False(report.Supported);
        Assert.NotEmpty(report.Errors);
    }

    [Fact]
    public void Analyze_MissingFile_ReturnsError()
    {
        var report = AssemblyAnalyzer.Analyze(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe"));

        Assert.False(report.IsManagedAssembly);
        Assert.NotEmpty(report.Errors);
    }
}
