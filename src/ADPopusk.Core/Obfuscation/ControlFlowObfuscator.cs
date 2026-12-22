using System.Security.Cryptography;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

internal sealed class ControlFlowResult
{
    public int Sites { get; set; }
    public int DeadInstructions { get; set; }
}

/// <summary>
/// Inserts opaque predicates around selected branches/returns and at chosen method entries.
/// The predicate is computed by the support runtime from a per-build value, so the dead branch
/// cannot be folded from the IL alone. Dead branches contain harmless decoy strings and
/// arithmetic. Methods with exception handlers are skipped to keep boundaries intact.
/// </summary>
internal static class ControlFlowObfuscator
{
    private const int MaxSitesPerMethod = 7;

    private static readonly HashSet<Code> PrefixCodes = new()
    {
        Code.Tail,
        Code.Constrained,
        Code.Readonly,
        Code.Volatile,
        Code.Unaligned,
        Code.No
    };

    public static ControlFlowResult Obfuscate(AssemblyDefinition assembly, RuntimeReferences runtime, int opaqueValue, Random random)
    {
        var result = new ControlFlowResult();

        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                ObfuscateType(type, runtime, opaqueValue, random, result);
            }
        }

        return result;
    }

    private static void ObfuscateType(
        TypeDefinition type,
        RuntimeReferences runtime,
        int opaqueValue,
        Random random,
        ControlFlowResult result)
    {
        if (type.FullName != "<Module>")
        {
            foreach (var method in type.Methods)
            {
                if (method.HasBody && method.Body.Instructions.Count >= 3 && method.Body.ExceptionHandlers.Count == 0)
                {
                    ObfuscateMethod(method, runtime, opaqueValue, random, result);
                }
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            ObfuscateType(nested, runtime, opaqueValue, random, result);
        }
    }

    private static void ObfuscateMethod(
        MethodDefinition method,
        RuntimeReferences runtime,
        int opaqueValue,
        Random random,
        ControlFlowResult result)
    {
        IList<Instruction> instructions = method.Body.Instructions;
        Instruction first = instructions[0];

        bool addEntrySite = !PrefixCodes.Contains(first.OpCode.Code) && random.Next(10) < 7;
        if (addEntrySite)
        {
            InsertOpaqueBlock(instructions, first, 0, runtime, opaqueValue, random, result);
            result.Sites++;
        }

        var candidates = new List<int>();
        for (int i = 0; i < instructions.Count; i++)
        {
            if (addEntrySite && i == 0)
            {
                continue;
            }

            Instruction instruction = instructions[i];
            FlowControl flow = instruction.OpCode.FlowControl;
            if (flow != FlowControl.Branch && flow != FlowControl.Cond_Branch && flow != FlowControl.Return)
            {
                continue;
            }

            if (PrefixCodes.Contains(instruction.OpCode.Code))
            {
                continue;
            }

            if (i > 0 && PrefixCodes.Contains(instructions[i - 1].OpCode.Code))
            {
                continue;
            }

            candidates.Add(i);
        }

        if (candidates.Count == 0)
        {
            return;
        }

        int siteCount = Math.Min(candidates.Count, Math.Min(MaxSitesPerMethod, 1 + random.Next(MaxSitesPerMethod)));
        var selected = candidates
            .OrderBy(_ => random.Next())
            .Take(siteCount)
            .OrderBy(index => index)
            .ToList();

        foreach (int index in selected)
        {
            Instruction original = instructions[index];
            int insertAt = instructions.IndexOf(original);
            InsertOpaqueBlock(instructions, original, insertAt, runtime, opaqueValue, random, result);
            result.Sites++;
        }
    }

    private static void InsertOpaqueBlock(
        IList<Instruction> instructions,
        Instruction original,
        int insertAt,
        RuntimeReferences runtime,
        int opaqueValue,
        Random random,
        ControlFlowResult result)
    {
        var block = new List<Instruction>
        {
            Instruction.Create(OpCodes.Call, runtime.OpaqueValue),
            Instruction.Create(OpCodes.Ldc_I4, opaqueValue),
            Instruction.Create(OpCodes.Beq, original),

            // Dead path: plausible-looking license data and arithmetic. Never reached while
            // the opaque predicate holds.
            Instruction.Create(OpCodes.Ldstr, DecoyString(random)),
            Instruction.Create(OpCodes.Pop),
            Instruction.Create(OpCodes.Ldc_I4, random.Next(1, int.MaxValue)),
            Instruction.Create(OpCodes.Ldc_I4, random.Next(1, int.MaxValue)),
            Instruction.Create(OpCodes.Xor),
            Instruction.Create(OpCodes.Pop),
            Instruction.Create(OpCodes.Call, runtime.Decoy)
        };

        for (int i = 0; i < block.Count; i++)
        {
            instructions.Insert(insertAt + i, block[i]);
        }

        result.DeadInstructions += block.Count - 4;
    }

    private static string DecoyString(Random random)
    {
        switch (random.Next(5))
        {
            case 0:
                return "ADP-" + Hex(random, 4) + "-" + Hex(random, 4) + "-" + Hex(random, 4) + "-" + Hex(random, 4);
            case 1:
                return "https://license." + Hex(random, 4) + ".invalid/activate";
            case 2:
                return "trial_expired";
            case 3:
                return "activation_state=verified";
            default:
                return "core,pro,export";
        }
    }

    private static string Hex(Random random, int length)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var buffer = new char[length];
        for (int i = 0; i < length; i++)
        {
            buffer[i] = chars[random.Next(chars.Length)];
        }

        return new string(buffer);
    }
}
