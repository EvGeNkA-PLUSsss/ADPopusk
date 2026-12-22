namespace ADPopusk.Core.Models;

public sealed class AnalysisReport
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string RequestedPath { get; set; } = string.Empty;
    public string HostPath { get; set; } = string.Empty;
    public bool IsAppHost { get; set; }
    public long FileSize { get; set; }
    public string Sha256 { get; set; } = string.Empty;

    public bool IsManagedAssembly { get; set; }
    public bool IsMixedMode { get; set; }
    public bool IsExecutable { get; set; }
    public bool IsStrongNameSigned { get; set; }
    public bool IsIlOnly { get; set; }

    public string AssemblyName { get; set; } = string.Empty;
    public string AssemblyVersion { get; set; } = string.Empty;
    public string TargetFramework { get; set; } = string.Empty;
    public string RuntimeFamily { get; set; } = "unknown";
    public string Architecture { get; set; } = string.Empty;
    public string ModuleKind { get; set; } = string.Empty;

    public bool ReferencesWpf { get; set; }
    public bool ReferencesWinForms { get; set; }
    public bool UsesReflection { get; set; }
    public bool UsesSerialization { get; set; }
    public bool HasInternalsVisibleTo { get; set; }
    public bool HasXamlResources { get; set; }

    public int TypeCount { get; set; }
    public int MethodCount { get; set; }
    public int FieldCount { get; set; }
    public int StringLiteralCount { get; set; }

    public List<string> Warnings { get; set; } = new();
    public List<string> Errors { get; set; } = new();

    public bool Supported => IsManagedAssembly && !IsMixedMode && Errors.Count == 0;

    public string Summary
    {
        get
        {
            if (!IsManagedAssembly)
            {
                return "Не управляемая .NET-сборка";
            }

            var kind = string.IsNullOrWhiteSpace(ModuleKind) ? "assembly" : ModuleKind;
            return $"{AssemblyName} {AssemblyVersion} · {TargetFramework} · {kind} · {Architecture}";
        }
    }
}
