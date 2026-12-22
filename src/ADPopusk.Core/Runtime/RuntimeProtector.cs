using Mono.Cecil;
using ObfuscationOptions = ADPopusk.Core.Models.ProtectionOptions;
using ADPopusk.Core.Obfuscation;

namespace ADPopusk.Core.Runtime;

internal sealed class RuntimeSymbols
{
    public string AssemblyName { get; set; } = string.Empty;
    public string GuardNamespace { get; set; } = string.Empty;
    public string GuardTypeName { get; set; } = string.Empty;
    public string StringCipherNamespace { get; set; } = string.Empty;
    public string StringCipherTypeName { get; set; } = string.Empty;
    public string InitializeMethod { get; set; } = string.Empty;
    public string CheckDebuggerMethod { get; set; } = string.Empty;
    public string OpaqueValueMethod { get; set; } = string.Empty;
    public string DecoyMethod { get; set; } = string.Empty;
    public string DecodeMethod { get; set; } = string.Empty;
}

internal sealed class PreparedRuntime
{
    public RuntimeSymbols Symbols { get; set; } = new();
    public byte[] Template { get; set; } = Array.Empty<byte>();
}

/// <summary>
/// Renames the support runtime before it is patched with build-specific values. The target
/// assembly is then linked against the generated names, so the shipped runtime does not expose
/// recognizable Guard/StringCipher entry points to a decompiler.
/// </summary>
internal static class RuntimeProtector
{
    public static PreparedRuntime Prepare(byte[] template, string assemblyName, string fileName, int seed, bool obfuscate)
    {
        using var input = new MemoryStream(template, writable: false);
        var resolver = new DefaultAssemblyResolver();
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters
        {
            InMemory = true,
            ReadSymbols = false,
            ReadingMode = ReadingMode.Immediate,
            AssemblyResolver = resolver
        });

        ModuleDefinition module = assembly.MainModule;
        assembly.Name.Name = assemblyName;
        assembly.Name.Version = new Version(1, 0, 0, 0);
        module.Name = fileName;
        module.Mvid = Guid.NewGuid();

        TypeDefinition guardType = module.Types.First(t => t.FullName == "ADPopusk.Runtime.Guard");
        TypeDefinition cipherType = module.Types.First(t => t.FullName == "ADPopusk.Runtime.StringCipher");

        MethodDefinition initialize = guardType.Methods.First(m => m.Name == "Initialize");
        MethodDefinition checkDebugger = guardType.Methods.First(m => m.Name == "CheckDebugger");
        MethodDefinition opaqueValue = guardType.Methods.First(m => m.Name == "OpaqueValue");
        MethodDefinition decoy = guardType.Methods.First(m => m.Name == "Decoy");
        MethodDefinition decode = cipherType.Methods.First(m => m.Name == "Decode");

        if (obfuscate)
        {
            var options = new ObfuscationOptions
            {
                RenameSymbols = true,
                RenamePublic = true
            };
            SymbolRenamer.Rename(assembly, options, report: null, seed: seed);

            string hiddenNamespace = "N" + Guid.NewGuid().ToString("N").Substring(0, 10);
            guardType.Namespace = hiddenNamespace;
            cipherType.Namespace = hiddenNamespace;
        }

        var symbols = new RuntimeSymbols
        {
            AssemblyName = assemblyName,
            GuardNamespace = guardType.Namespace,
            GuardTypeName = guardType.Name,
            StringCipherNamespace = cipherType.Namespace,
            StringCipherTypeName = cipherType.Name,
            InitializeMethod = initialize.Name,
            CheckDebuggerMethod = checkDebugger.Name,
            OpaqueValueMethod = opaqueValue.Name,
            DecoyMethod = decoy.Name,
            DecodeMethod = decode.Name
        };

        using var output = new MemoryStream();
        assembly.Write(output, new WriterParameters { WriteSymbols = false });
        return new PreparedRuntime
        {
            Symbols = symbols,
            Template = output.ToArray()
        };
    }
}
