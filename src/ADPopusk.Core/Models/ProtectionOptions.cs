using System.Text.Json.Serialization;

namespace ADPopusk.Core.Models;

public sealed class ProtectionOptions
{
    public string InputPath { get; set; } = string.Empty;
    public string OutputDirectory { get; set; } = string.Empty;

    public bool RenameSymbols { get; set; } = true;
    public bool RenamePublic { get; set; } = true;
    public bool EncryptStrings { get; set; } = true;
    public bool ControlFlow { get; set; } = true;
    public bool AntiTamper { get; set; } = true;
    public bool AntiDebug { get; set; } = true;
    public bool StripMetadata { get; set; } = true;
    public bool Watermark { get; set; } = true;
    public bool CopyInputDirectory { get; set; } = true;
    public bool ObfuscateRuntime { get; set; } = true;
    public bool Decoys { get; set; } = true;
    public bool MetadataPadding { get; set; } = true;
    public bool UnreadableNames { get; set; } = true;

    public string Customer { get; set; } = string.Empty;
    public int? Seed { get; set; }

    public string? PfxPath { get; set; }
    public string? PfxPassword { get; set; }
    public string? TimestampUrl { get; set; }
    public string? KeyDirectory { get; set; }
}

public sealed class ProtectionStats
{
    public int TypesRenamed { get; set; }
    public int MethodsRenamed { get; set; }
    public int FieldsRenamed { get; set; }
    public int PropertiesRenamed { get; set; }
    public int EventsRenamed { get; set; }
    public int ParametersRenamed { get; set; }
    public int GenericParametersRenamed { get; set; }
    public int NamespacesRenamed { get; set; }
    public int StringsEncrypted { get; set; }
    public int ControlFlowSites { get; set; }
    public int ControlFlowDeadInstructions { get; set; }
    public int FlattenedMethods { get; set; }
    public int FlattenedBlocks { get; set; }
    public int ResourcesRemoved { get; set; }
    public int MetadataItemsRemoved { get; set; }
    public int DecoyTypes { get; set; }
    public int DecoyMethods { get; set; }
    public int DecoyResources { get; set; }
    public int PaddingBytes { get; set; }
}

public sealed class ProtectionResult
{
    public bool Success { get; set; }
    public string BuildId { get; set; } = string.Empty;
    public string OutputDirectory { get; set; } = string.Empty;
    public string OutputAssemblyPath { get; set; } = string.Empty;
    public string OutputLauncherPath { get; set; } = string.Empty;
    public string ManifestPath { get; set; } = string.Empty;
    public string IntegrityMode { get; set; } = "none";
    public string ManagedInputPath { get; set; } = string.Empty;
    public string RuntimeAssemblyName { get; set; } = string.Empty;
    public string RuntimeAssemblyPath { get; set; } = string.Empty;
    public string Sha256Before { get; set; } = string.Empty;
    public string Sha256After { get; set; } = string.Empty;
    public long SizeBefore { get; set; }
    public long SizeAfter { get; set; }
    public string InputPath { get; set; } = string.Empty;
    public string AssemblyName { get; set; } = string.Empty;
    public string AssemblyVersion { get; set; } = string.Empty;
    public string TargetFramework { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public bool Signed { get; set; }
    public bool DepsJsonPatched { get; set; }
    public string SigningStatus { get; set; } = string.Empty;
    [JsonIgnore]
    public string EncryptionKeyBase64 { get; set; } = string.Empty;
    public string ExpectedHash { get; set; } = string.Empty;
    public List<string> Log { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public ProtectionStats Stats { get; set; } = new();
}
