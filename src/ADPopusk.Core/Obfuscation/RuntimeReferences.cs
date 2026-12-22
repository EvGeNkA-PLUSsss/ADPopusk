using ADPopusk.Core.Runtime;
using Mono.Cecil;

namespace ADPopusk.Core.Obfuscation;

/// <summary>
/// Builds references to the support runtime that is shipped next to every protected assembly.
/// References are constructed by hand so that the target assembly never gains a dependency on
/// the protector's own target framework or on netstandard facades.
/// </summary>
internal sealed class RuntimeReferences
{
    private readonly ModuleDefinition _module;

    public RuntimeReferences(ModuleDefinition module, RuntimeSymbols symbols)
    {
        _module = module;

        var existing = module.AssemblyReferences.FirstOrDefault(r =>
            string.Equals(r.Name, symbols.AssemblyName, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            AssemblyReference = existing;
        }
        else
        {
            AssemblyReference = new AssemblyNameReference(symbols.AssemblyName, new Version(1, 0, 0, 0))
            {
                Culture = string.Empty
            };
            module.AssemblyReferences.Add(AssemblyReference);
        }

        var guardType = new TypeReference(symbols.GuardNamespace, symbols.GuardTypeName, module, AssemblyReference, false);
        var cipherType = new TypeReference(symbols.StringCipherNamespace, symbols.StringCipherTypeName, module, AssemblyReference, false);

        Initialize = CreateMethod(
            guardType,
            symbols.InitializeMethod,
            module.TypeSystem.Void,
            module.TypeSystem.String,
            module.TypeSystem.String,
            module.TypeSystem.Boolean);
        CheckDebugger = CreateMethod(guardType, symbols.CheckDebuggerMethod, module.TypeSystem.Void);
        OpaqueValue = CreateMethod(guardType, symbols.OpaqueValueMethod, module.TypeSystem.Int32);
        Decoy = CreateMethod(guardType, symbols.DecoyMethod, module.TypeSystem.Void);
        Decode = CreateMethod(cipherType, symbols.DecodeMethod, module.TypeSystem.String, module.TypeSystem.String);
    }

    public AssemblyNameReference AssemblyReference { get; }
    public MethodReference Initialize { get; }
    public MethodReference CheckDebugger { get; }
    public MethodReference OpaqueValue { get; }
    public MethodReference Decoy { get; }
    public MethodReference Decode { get; }

    private static MethodReference CreateMethod(TypeReference declaringType, string name, TypeReference returnType, params TypeReference[] parameterTypes)
    {
        var method = new MethodReference(name, returnType, declaringType)
        {
            HasThis = false,
            ExplicitThis = false,
            CallingConvention = MethodCallingConvention.Default
        };

        foreach (var parameterType in parameterTypes)
        {
            method.Parameters.Add(new ParameterDefinition(parameterType));
        }

        return method;
    }
}
