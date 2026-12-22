using ADPopusk.Core.Models;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

internal static class RuntimeInjector
{
    public static void Inject(
        AssemblyDefinition assembly,
        RuntimeReferences runtime,
        ProtectionOptions options,
        string modulusBase64,
        string exponentBase64,
        DecoyResult? decoys)
    {
        ModuleDefinition module = assembly.MainModule;
        InjectModuleInitializer(module, BuildInit(runtime, modulusBase64, exponentBase64, options.AntiDebug, decoys));

        MethodDefinition? entryPoint = assembly.EntryPoint;
        if (entryPoint != null && entryPoint.HasBody && entryPoint.Body.Instructions.Count > 0)
        {
            List<Instruction> entryInit = BuildInit(runtime, modulusBase64, exponentBase64, options.AntiDebug, decoys);
            var instructions = entryPoint.Body.Instructions;
            for (int i = 0; i < entryInit.Count; i++)
            {
                instructions.Insert(i, entryInit[i]);
            }
        }
    }

    private static List<Instruction> BuildInit(
        RuntimeReferences runtime,
        string modulusBase64,
        string exponentBase64,
        bool antiDebug,
        DecoyResult? decoys)
    {
        List<Instruction> init = CreateInitInstructions(runtime, modulusBase64, exponentBase64, antiDebug);
        AddDecoyCheck(init, decoys);
        return init;
    }

    private static void AddDecoyCheck(List<Instruction> init, DecoyResult? decoys)
    {
        if (decoys?.CheckMethod == null || decoys.FailMethod == null)
        {
            return;
        }

        Instruction ok = Instruction.Create(OpCodes.Nop);
        init.Add(Instruction.Create(OpCodes.Call, decoys.CheckMethod));
        init.Add(Instruction.Create(OpCodes.Brtrue, ok));
        init.Add(Instruction.Create(OpCodes.Call, decoys.FailMethod));
        init.Add(ok);
    }

    private static List<Instruction> CreateInitInstructions(
        RuntimeReferences runtime,
        string modulusBase64,
        string exponentBase64,
        bool antiDebug)
    {
        return new List<Instruction>
        {
            Instruction.Create(OpCodes.Ldstr, modulusBase64 ?? string.Empty),
            Instruction.Create(OpCodes.Ldstr, exponentBase64 ?? string.Empty),
            Instruction.Create(antiDebug ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0),
            Instruction.Create(OpCodes.Call, runtime.Initialize)
        };
    }

    private static void InjectModuleInitializer(ModuleDefinition module, List<Instruction> init)
    {
        TypeDefinition moduleType = module.Types.First(t => t.Name == "<Module>");
        MethodDefinition? initializer = moduleType.Methods.FirstOrDefault(m => m.IsConstructor && m.IsStatic);

        if (initializer == null)
        {
            initializer = new MethodDefinition(
                ".cctor",
                MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig |
                MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                module.TypeSystem.Void)
            {
                ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed
            };
            initializer.Body = new MethodBody(initializer);
            initializer.Body.MaxStackSize = 8;
            foreach (Instruction instruction in init)
            {
                initializer.Body.Instructions.Add(instruction);
            }

            initializer.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            moduleType.Methods.Add(initializer);
            return;
        }

        if (!initializer.HasBody)
        {
            initializer.Body = new MethodBody(initializer);
            initializer.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        }

        var instructions = initializer.Body.Instructions;
        for (int i = 0; i < init.Count; i++)
        {
            instructions.Insert(i, init[i]);
        }
    }
}
