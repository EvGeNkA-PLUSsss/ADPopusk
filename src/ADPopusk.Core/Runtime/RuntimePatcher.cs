using System.Globalization;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Runtime;

internal sealed class RuntimePatchOptions
{
    public string AssemblyName { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string RawKeyBase64 { get; set; } = string.Empty;
    public string WrappedKeyBase64 { get; set; } = string.Empty;
    public int OpaqueValue { get; set; }
    public string RawKeyPlaceholderPrefix { get; set; } = "ADPOPUSK_KEY_PLACEHOLDER";
    public string WrappedKeyPlaceholderPrefix { get; set; } = "ADPOPUSK_WRAPPED_KEY_PLACEHOLDER";
    public string OpaquePlaceholderPrefix { get; set; } = "ADPOPUSK_OPAQUE_PLACEHOLDER";
}

internal static class RuntimePatcher
{
    public const string ResourceName = "ADPopusk.Runtime.netstandard2.0.dll";

    public static byte[] LoadTemplate()
    {
        using Stream? stream = typeof(RuntimePatcher).Assembly.GetManifestResourceStream(ResourceName);
        if (stream == null)
        {
            throw new InvalidOperationException($"Embedded runtime resource '{ResourceName}' was not found.");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    public static byte[] Patch(byte[] template, RuntimePatchOptions options)
    {
        using var input = new MemoryStream(template, writable: false);
        var resolver = new DefaultAssemblyResolver();
        var readerParameters = new ReaderParameters
        {
            InMemory = true,
            ReadSymbols = false,
            ReadingMode = ReadingMode.Immediate,
            AssemblyResolver = resolver
        };

        using var assembly = AssemblyDefinition.ReadAssembly(input, readerParameters);
        ModuleDefinition module = assembly.MainModule;

        bool rawKeyPatched = false;
        bool wrappedKeyPatched = false;
        bool opaquePatched = false;

        foreach (var type in module.Types)
        {
            PatchType(type, options, ref rawKeyPatched, ref wrappedKeyPatched, ref opaquePatched);
        }

        if (!rawKeyPatched || !wrappedKeyPatched || !opaquePatched)
        {
            throw new InvalidOperationException(
                $"Runtime placeholders were not found (rawKey={rawKeyPatched}, wrappedKey={wrappedKeyPatched}, opaque={opaquePatched}).");
        }

        assembly.Name.Name = options.AssemblyName;
        assembly.Name.Version = new Version(1, 0, 0, 0);
        module.Name = options.FileName;
        module.Mvid = Guid.NewGuid();

        using var output = new MemoryStream();
        assembly.Write(output, new WriterParameters { WriteSymbols = false });
        return output.ToArray();
    }

    private static void PatchType(
        TypeDefinition type,
        RuntimePatchOptions options,
        ref bool rawKeyPatched,
        ref bool wrappedKeyPatched,
        ref bool opaquePatched)
    {
        foreach (var method in type.Methods)
        {
            if (!method.HasBody)
            {
                continue;
            }

            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.Code != Code.Ldstr || instruction.Operand is not string value)
                {
                    continue;
                }

                if (value.StartsWith(options.WrappedKeyPlaceholderPrefix, StringComparison.Ordinal))
                {
                    instruction.Operand = options.WrappedKeyBase64 ?? string.Empty;
                    wrappedKeyPatched = true;
                    continue;
                }

                if (value.StartsWith(options.RawKeyPlaceholderPrefix, StringComparison.Ordinal))
                {
                    instruction.Operand = options.RawKeyBase64 ?? string.Empty;
                    rawKeyPatched = true;
                    continue;
                }

                if (value.StartsWith(options.OpaquePlaceholderPrefix, StringComparison.Ordinal))
                {
                    instruction.Operand = options.OpaqueValue.ToString(CultureInfo.InvariantCulture);
                    opaquePatched = true;
                }
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            PatchType(nested, options, ref rawKeyPatched, ref wrappedKeyPatched, ref opaquePatched);
        }
    }
}
