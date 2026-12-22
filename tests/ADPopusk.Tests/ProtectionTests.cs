using System.Text.Json;
using ADPopusk.Core.Models;
using ADPopusk.Core.Protection;
using Mono.Cecil;

namespace ADPopusk.Tests;

public sealed class ProtectionTests
{
    private static ProtectionResult Protect(
        string samplePath,
        string outputDirectory,
        string customer,
        Action<ProtectionOptions>? configure = null)
    {
        var options = new ProtectionOptions
        {
            InputPath = samplePath,
            OutputDirectory = outputDirectory,
            Customer = customer,
            KeyDirectory = Path.Combine(
                Path.GetDirectoryName(Path.GetFullPath(outputDirectory)) ?? Path.GetTempPath(),
                "test-keys")
        };
        configure?.Invoke(options);
        return new ProtectionPipeline().Protect(options);
    }

    [Fact]
    public void Protect_SampleApp_Runs_AndHidesStrings()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");
        const string customer = "ACME-SELFTEST-001";

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, customer);

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(customer, result.Customer);
        Assert.True(File.Exists(result.OutputAssemblyPath));
        Assert.True(File.Exists(result.OutputLauncherPath));
        Assert.True(File.Exists(result.RuntimeAssemblyPath));
        Assert.True(result.DepsJsonPatched);
        Assert.False(string.IsNullOrWhiteSpace(result.ExpectedHash));
        Assert.False(string.IsNullOrWhiteSpace(result.BuildId));
        Assert.Equal("rsa-manifest", result.IntegrityMode);
        Assert.True(File.Exists(result.ManifestPath));
        Assert.EndsWith("SampleApp.dll.adp", result.ManifestPath, StringComparison.OrdinalIgnoreCase);
        string manifest = File.ReadAllText(result.ManifestPath);
        Assert.Contains("ADPOPUSK-MANIFEST-1", manifest, StringComparison.Ordinal);
        Assert.Contains(result.ExpectedHash, manifest, StringComparison.Ordinal);
        Assert.Contains(result.RuntimeAssemblyName, manifest, StringComparison.Ordinal);
        Assert.True(result.Stats.TypesRenamed > 0);
        Assert.True(result.Stats.MethodsRenamed > 0);
        Assert.True(result.Stats.FieldsRenamed > 0);
        Assert.True(result.Stats.StringsEncrypted > 0);
        Assert.True(result.Stats.ControlFlowSites > 0);
        Assert.True(result.Stats.ControlFlowDeadInstructions > 0);
        Assert.True(result.Stats.FlattenedMethods > 0);
        Assert.True(result.Stats.FlattenedBlocks > 0);
        Assert.True(result.Stats.DecoyTypes >= 4);
        Assert.True(result.Stats.DecoyMethods >= 10);
        Assert.True(result.Stats.DecoyResources >= 4);
        Assert.True(result.Stats.PaddingBytes >= 64);

        using (AssemblyDefinition protectedAssembly = AssemblyDefinition.ReadAssembly(result.OutputAssemblyPath))
        {
            Assert.Contains(protectedAssembly.MainModule.Types, t =>
                t.Name == "LicenseValidator" && t.Namespace.EndsWith(".Licensing", StringComparison.Ordinal));
            Assert.Contains(protectedAssembly.MainModule.Resources, r =>
                r.Name.StartsWith("license", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(protectedAssembly.MainModule.Resources, r =>
                r.Name == "ADPopusk.BuildInfo.json");
        }

        byte[] protectedBytes = File.ReadAllBytes(result.OutputAssemblyPath);
        Assert.False(BinarySearch.ContainsUtf8(protectedBytes, "SELFTEST PASS"));
        Assert.False(BinarySearch.ContainsUtf8(protectedBytes, "hidden-message"));
        Assert.False(BinarySearch.ContainsUtf16(protectedBytes, "SELFTEST PASS"));
        Assert.False(Directory.EnumerateFiles(output, "*.pdb").Any());

        string deps = File.ReadAllText(Path.Combine(output, "SampleApp.deps.json"));
        Assert.Contains(result.RuntimeAssemblyName, deps, StringComparison.Ordinal);
        using (JsonDocument document = JsonDocument.Parse(deps))
        {
            Assert.True(document.RootElement.GetProperty("libraries").TryGetProperty($"{result.RuntimeAssemblyName}/1.0.0", out _));
        }

        using (AssemblyDefinition runtimeAssembly = AssemblyDefinition.ReadAssembly(result.RuntimeAssemblyPath))
        {
            Assert.DoesNotContain(runtimeAssembly.MainModule.Types, t =>
                t.FullName == "ADPopusk.Runtime.Guard" || t.FullName == "ADPopusk.Runtime.StringCipher");
            Assert.DoesNotContain(runtimeAssembly.MainModule.Types.SelectMany(t => t.Methods), m =>
                m.Name == "Initialize" || m.Name == "Decode");
        }

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_SafeMode_KeepsPublicAndReflectionNames_ButRenamesInternalTypes()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "SAFE-MODE", options =>
        {
            options.RenamePublic = false;
            options.UnreadableNames = false;
        });

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(result.OutputAssemblyPath);
        var names = assembly.MainModule.Types.Select(t => t.FullName).ToList();

        Assert.Contains("SampleApp.SecretBox", names);
        Assert.Contains(names, name => name.StartsWith("SampleApp.Box`1", StringComparison.Ordinal));
        Assert.Contains("SampleApp.GenericMethods", names);
        Assert.DoesNotContain("SampleApp.Config", names);
        Assert.DoesNotContain(names, name => name == "Aux" || name.StartsWith("Aux.", StringComparison.Ordinal));
        Assert.True(result.Stats.NamespacesRenamed > 0);
        Assert.NotEqual("Main", assembly.EntryPoint.Name);

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_AggressiveMode_RenamesPublicTypes_AndStillRuns()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "AGGRESSIVE", options =>
        {
            options.RenamePublic = true;
        });

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(result.OutputAssemblyPath);
        var names = assembly.MainModule.Types.Select(t => t.FullName).ToList();

        Assert.Contains("SampleApp.SecretBox", names);
        Assert.DoesNotContain(names, name => name.StartsWith("SampleApp.Box`1", StringComparison.Ordinal));
        Assert.DoesNotContain("SampleApp.GenericMethods", names);
        Assert.NotEqual("Main", assembly.EntryPoint.Name);
        Assert.DoesNotContain(
            assembly.MainModule.Types.SelectMany(t => t.GenericParameters.Concat(t.Methods.SelectMany(m => m.GenericParameters))),
            genericParameter => genericParameter.Name == "T");

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_WithUnreadableNames_StillRuns()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "UNREADABLE", options =>
        {
            options.RenamePublic = true;
            options.UnreadableNames = true;
        });

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(result.OutputAssemblyPath);
        char[] invisible = { '\u200B', '\u200C', '\u200D', '\u2060' };
        Assert.Contains(assembly.MainModule.Types, type => type.Name.IndexOfAny(invisible) >= 0);

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_TamperedAssembly_IsRejectedByGuard()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");
        const string customer = "TAMPER-TARGET-777";

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, customer);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        string tampered = workspace.PathOf("tampered");
        AppRunner.CopyDirectory(output, tampered);
        string target = Path.Combine(tampered, "SampleApp.dll");
        byte[] bytes = File.ReadAllBytes(target);
        int index = BinarySearch.IndexOfUtf8(bytes, customer);
        Assert.True(index >= 0, "Customer watermark was not found in the protected assembly.");
        bytes[index + customer.Length - 1] = (byte)'8';
        File.WriteAllBytes(target, bytes);

        ProcessResult run = AppRunner.Run(Path.Combine(tampered, "SampleApp.exe"));

        Assert.Equal(13, run.ExitCode);
        Assert.Contains("нарушена", run.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_TamperedRuntime_IsRejectedByGuard()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "TAMPER-RUNTIME");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        string tampered = workspace.PathOf("tampered");
        AppRunner.CopyDirectory(output, tampered);
        string runtime = Path.Combine(tampered, Path.GetFileName(result.RuntimeAssemblyPath));
        byte[] bytes = File.ReadAllBytes(runtime);
        int index = BinarySearch.IndexOfUtf16(bytes, "ADPopusk");
        Assert.True(index >= 0, "Runtime marker string was not found.");
        bytes[index + 14] = (byte)'X';
        File.WriteAllBytes(runtime, bytes);

        ProcessResult run = AppRunner.Run(Path.Combine(tampered, "SampleApp.exe"));

        Assert.Equal(13, run.ExitCode);
        Assert.DoesNotContain("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_TamperedManifest_IsRejectedByGuard()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "TAMPER-MANIFEST");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        string tampered = workspace.PathOf("tampered");
        AppRunner.CopyDirectory(output, tampered);
        string manifest = Path.Combine(tampered, Path.GetFileName(result.ManifestPath));
        string[] lines = File.ReadAllLines(manifest);
        char first = lines[6][0];
        lines[6] = (first == 'A' ? "B" : "A") + lines[6].Substring(1);
        File.WriteAllLines(manifest, lines);

        ProcessResult run = AppRunner.Run(Path.Combine(tampered, "SampleApp.exe"));

        Assert.Equal(13, run.ExitCode);
        Assert.DoesNotContain("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_MissingManifest_IsRejectedByGuard()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "MISSING-MANIFEST");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        string tampered = workspace.PathOf("tampered");
        AppRunner.CopyDirectory(output, tampered);
        File.Delete(Path.Combine(tampered, Path.GetFileName(result.ManifestPath)));

        ProcessResult run = AppRunner.Run(Path.Combine(tampered, "SampleApp.exe"));

        Assert.Equal(13, run.ExitCode);
        Assert.DoesNotContain("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_WithAntiTamperDisabled_AllowsWatermarkChange()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");
        const string customer = "NO-TAMPER-001";

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, customer, options =>
        {
            options.AntiTamper = false;
        });
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(string.Empty, result.ExpectedHash);
        Assert.Equal(string.Empty, result.ManifestPath);
        Assert.Equal("none", result.IntegrityMode);
        Assert.False(File.Exists(Path.Combine(output, "SampleApp.dll.adp")));

        string tampered = workspace.PathOf("tampered");
        AppRunner.CopyDirectory(output, tampered);
        string target = Path.Combine(tampered, "SampleApp.dll");
        byte[] bytes = File.ReadAllBytes(target);
        int index = BinarySearch.IndexOfUtf8(bytes, customer);
        Assert.True(index >= 0);
        bytes[index] = (byte)'X';
        File.WriteAllBytes(target, bytes);

        ProcessResult run = AppRunner.Run(Path.Combine(tampered, "SampleApp.exe"));
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_WithDecoysAndPaddingDisabled_LeavesNoDecoyArtifacts()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "NO-DECOYS", options =>
        {
            options.Decoys = false;
            options.MetadataPadding = false;
        });

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(0, result.Stats.DecoyTypes);
        Assert.Equal(0, result.Stats.DecoyResources);
        Assert.Equal(0, result.Stats.PaddingBytes);

        using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(result.OutputAssemblyPath))
        {
            Assert.DoesNotContain(assembly.MainModule.Types, type => type.Name == "LicenseValidator");
            Assert.DoesNotContain(assembly.MainModule.Resources, resource => resource.Name.StartsWith("license", StringComparison.OrdinalIgnoreCase));
        }

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_WithoutRuntimeFeatures_StillRuns()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "NO-RUNTIME", options =>
        {
            options.EncryptStrings = false;
            options.ControlFlow = false;
            options.AntiTamper = false;
            options.AntiDebug = false;
        });

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Equal(string.Empty, result.RuntimeAssemblyPath);
        Assert.False(result.DepsJsonPatched);

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_TwoBuilds_AreDistinct()
    {
        using var workspace = new TempWorkspace();
        string sample = TestPaths.Sample("SampleApp", "net9.0");

        ProtectionResult first = Protect(sample, workspace.PathOf("first"), "SAME-CUSTOMER");
        ProtectionResult second = Protect(sample, workspace.PathOf("second"), "SAME-CUSTOMER");

        Assert.True(first.Success, string.Join(Environment.NewLine, first.Errors));
        Assert.True(second.Success, string.Join(Environment.NewLine, second.Errors));
        Assert.NotEqual(first.BuildId, second.BuildId);
        Assert.NotEqual(first.RuntimeAssemblyName, second.RuntimeAssemblyName);
        Assert.NotEqual(first.Sha256After, second.Sha256After);
        Assert.NotEqual(first.EncryptionKeyBase64, second.EncryptionKeyBase64);
        Assert.NotEqual(first.OutputLauncherPath, second.OutputLauncherPath);
    }

    [Fact]
    public void Protect_WinFormsSample_Runs()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleWinForms", "net9.0-windows"), output, "WINFORMS");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath, "--selftest");
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public void Protect_WpfSample_Runs()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleWpf", "net9.0-windows"), output, "WPF");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath, "--selftest");
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public void Protect_NetFrameworkSample_Runs()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleNetFramework", "net48"), output, "NET48");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.Contains("NETFramework", result.TargetFramework, StringComparison.OrdinalIgnoreCase);
        Assert.False(result.DepsJsonPatched);
        Assert.True(File.Exists(result.RuntimeAssemblyPath));

        ProcessResult run = AppRunner.Run(result.OutputLauncherPath);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("SELFTEST PASS", run.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Protect_AntiDebug_StopsWhenDebuggerIsAttached()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "ANTI-DEBUG");
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        string probe = TestPaths.Tool("DebugProbe", "net9.0");
        ProcessResult run = AppRunner.Run(probe, $"\"{result.OutputLauncherPath}\"");

        Assert.Equal(13, run.ExitCode);
    }

    [Fact]
    public void Protect_WithAntiDebugDisabled_RunsUnderDebugger()
    {
        using var workspace = new TempWorkspace();
        string output = workspace.PathOf("protected");

        ProtectionResult result = Protect(TestPaths.Sample("SampleApp", "net9.0"), output, "NO-ANTI-DEBUG", options =>
        {
            options.AntiDebug = false;
        });
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));

        string probe = TestPaths.Tool("DebugProbe", "net9.0");
        ProcessResult run = AppRunner.Run(probe, $"\"{result.OutputLauncherPath}\"");

        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public void Protect_OutputDirectorySameAsInput_IsRejected()
    {
        string sample = TestPaths.Sample("SampleApp", "net9.0");
        string? inputDirectory = Path.GetDirectoryName(sample);

        ProtectionResult result = Protect(sample, inputDirectory!, "BAD-OUTPUT");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("должна отличаться", StringComparison.OrdinalIgnoreCase));
    }
}
