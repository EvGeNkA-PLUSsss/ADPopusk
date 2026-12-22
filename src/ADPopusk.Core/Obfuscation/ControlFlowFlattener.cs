using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

internal sealed class FlattenResult
{
    public int Methods { get; set; }
    public int Blocks { get; set; }
}

/// <summary>
/// Conservative control-flow flattening. A method is transformed only when every basic block
/// starts and ends with an empty evaluation stack, has no exception handlers, no prefixes,
/// no switch/calli/jmp and no unreachable parts. Eligible methods become a switch dispatcher
/// over shuffled state ids.
/// </summary>
internal static class ControlFlowFlattener
{
    private const int MinInstructions = 4;
    private const int MaxInstructions = 400;

    private static readonly HashSet<Code> UnsupportedCodes = new()
    {
        Code.Switch,
        Code.Calli,
        Code.Jmp,
        Code.Leave,
        Code.Leave_S,
        Code.Endfinally,
        Code.Endfilter,
        Code.Tail,
        Code.Constrained,
        Code.Readonly,
        Code.Volatile,
        Code.Unaligned,
        Code.No,
        Code.Arglist
    };

    private enum BlockEnd
    {
        Fallthrough,
        UnconditionalBranch,
        ConditionalBranch,
        Return,
        Throw
    }

    private sealed class Block
    {
        public int Start;
        public int End;
        public BlockEnd Kind;
        public int Target = -1;
        public int Fallthrough = -1;
    }

    public static FlattenResult Obfuscate(AssemblyDefinition assembly, Random random)
    {
        var result = new FlattenResult();

        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                ObfuscateType(type, random, result);
            }
        }

        return result;
    }

    private static void ObfuscateType(TypeDefinition type, Random random, FlattenResult result)
    {
        if (type.FullName != "<Module>")
        {
            foreach (var method in type.Methods)
            {
                if (TryFlatten(method, random, out int blocks))
                {
                    result.Methods++;
                    result.Blocks += blocks;
                }
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            ObfuscateType(nested, random, result);
        }
    }

    private static bool TryFlatten(MethodDefinition method, Random random, out int blockCount)
    {
        blockCount = 0;
        if (!method.HasBody || method.IsConstructor || method.IsPInvokeImpl || method.IsAbstract)
        {
            return false;
        }

        MethodBody body = method.Body;
        if (body.ExceptionHandlers.Count > 0 || body.Instructions.Count < MinInstructions || body.Instructions.Count > MaxInstructions)
        {
            return false;
        }

        var instructions = body.Instructions;
        foreach (Instruction instruction in instructions)
        {
            if (UnsupportedCodes.Contains(instruction.OpCode.Code))
            {
                return false;
            }

            if (instruction.OpCode.FlowControl == FlowControl.Meta || instruction.OpCode.FlowControl == FlowControl.Break)
            {
                return false;
            }
        }

        var indexByInstruction = new Dictionary<Instruction, int>(instructions.Count);
        for (int i = 0; i < instructions.Count; i++)
        {
            indexByInstruction[instructions[i]] = i;
        }

        int n = instructions.Count;
        var isLeader = new bool[n];
        isLeader[0] = true;

        for (int i = 0; i < n; i++)
        {
            Instruction instruction = instructions[i];
            FlowControl flow = instruction.OpCode.FlowControl;
            if (flow == FlowControl.Branch || flow == FlowControl.Cond_Branch)
            {
                if (instruction.Operand is not Instruction target || !indexByInstruction.TryGetValue(target, out int targetIndex))
                {
                    return false;
                }

                isLeader[targetIndex] = true;
                if (i + 1 < n)
                {
                    isLeader[i + 1] = true;
                }
            }
            else if (flow == FlowControl.Return || flow == FlowControl.Throw)
            {
                if (i + 1 < n)
                {
                    isLeader[i + 1] = true;
                }
            }
        }

        var starts = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if (isLeader[i])
            {
                starts.Add(i);
            }
        }

        var blockOfInstruction = new int[n];
        var blocks = new List<Block>(starts.Count);
        for (int b = 0; b < starts.Count; b++)
        {
            int start = starts[b];
            int end = b + 1 < starts.Count ? starts[b + 1] - 1 : n - 1;
            for (int i = start; i <= end; i++)
            {
                blockOfInstruction[i] = b;
            }

            blocks.Add(new Block { Start = start, End = end });
        }

        blockCount = blocks.Count;
        if (blockCount < 2)
        {
            return false;
        }

        for (int b = 0; b < blocks.Count; b++)
        {
            Block block = blocks[b];
            Instruction last = instructions[block.End];
            FlowControl flow = last.OpCode.FlowControl;

            if (flow == FlowControl.Branch)
            {
                if (last.Operand is not Instruction target || !indexByInstruction.TryGetValue(target, out int targetIndex))
                {
                    return false;
                }

                int targetBlock = blockOfInstruction[targetIndex];
                if (blocks[targetBlock].Start != targetIndex)
                {
                    return false;
                }

                block.Kind = BlockEnd.UnconditionalBranch;
                block.Target = targetBlock;
            }
            else if (flow == FlowControl.Cond_Branch)
            {
                if (last.Operand is not Instruction target || !indexByInstruction.TryGetValue(target, out int targetIndex))
                {
                    return false;
                }

                int targetBlock = blockOfInstruction[targetIndex];
                if (blocks[targetBlock].Start != targetIndex || b + 1 >= blocks.Count)
                {
                    return false;
                }

                block.Kind = BlockEnd.ConditionalBranch;
                block.Target = targetBlock;
                block.Fallthrough = b + 1;
            }
            else if (flow == FlowControl.Return)
            {
                if (last.OpCode.Code != Code.Ret)
                {
                    return false;
                }

                block.Kind = BlockEnd.Return;
            }
            else if (flow == FlowControl.Throw)
            {
                block.Kind = BlockEnd.Throw;
            }
            else
            {
                if (b + 1 >= blocks.Count)
                {
                    return false;
                }

                block.Kind = BlockEnd.Fallthrough;
                block.Fallthrough = b + 1;
            }
        }

        var startHeight = new int?[blocks.Count];
        startHeight[0] = 0;
        var queue = new Queue<int>();
        queue.Enqueue(0);

        while (queue.Count > 0)
        {
            int b = queue.Dequeue();
            Block block = blocks[b];
            int height = startHeight[b]!.Value;
            bool terminates = false;

            for (int i = block.Start; i <= block.End; i++)
            {
                Instruction instruction = instructions[i];
                Code code = instruction.OpCode.Code;

                if (code == Code.Ret)
                {
                    if (i != block.End)
                    {
                        return false;
                    }

                    if (method.ReturnType.MetadataType != MetadataType.Void)
                    {
                        if (height < 1)
                        {
                            return false;
                        }

                        height--;
                    }

                    terminates = true;
                    break;
                }

                if (code == Code.Throw)
                {
                    if (i != block.End)
                    {
                        return false;
                    }

                    if (height < 1)
                    {
                        return false;
                    }

                    height--;
                    terminates = true;
                    break;
                }

                if (code == Code.Newobj)
                {
                    if (instruction.Operand is not MethodReference ctor)
                    {
                        return false;
                    }

                    height -= ctor.Parameters.Count;
                    if (height < 0)
                    {
                        return false;
                    }

                    height += 1;
                    continue;
                }

                if (code == Code.Call || code == Code.Callvirt)
                {
                    if (instruction.Operand is not MethodReference callee)
                    {
                        return false;
                    }

                    if (callee.CallingConvention == MethodCallingConvention.VarArg)
                    {
                        return false;
                    }

                    int pop = callee.Parameters.Count + (callee.HasThis ? 1 : 0);
                    height -= pop;
                    if (height < 0)
                    {
                        return false;
                    }

                    if (callee.ReturnType.MetadataType != MetadataType.Void)
                    {
                        height++;
                    }

                    continue;
                }

                int popCount = PopCount(instruction.OpCode.StackBehaviourPop);
                int pushCount = PushCount(instruction.OpCode.StackBehaviourPush);
                if (popCount < 0 || pushCount < 0)
                {
                    return false;
                }

                height -= popCount;
                if (height < 0)
                {
                    return false;
                }

                height += pushCount;
            }

            if (terminates)
            {
                continue;
            }

            if (block.Kind == BlockEnd.Return || block.Kind == BlockEnd.Throw)
            {
                return false;
            }

            if (height != 0)
            {
                return false;
            }

            if (block.Kind == BlockEnd.UnconditionalBranch)
            {
                if (!Propagate(block.Target, 0, startHeight, queue))
                {
                    return false;
                }
            }
            else if (block.Kind == BlockEnd.ConditionalBranch)
            {
                if (!Propagate(block.Target, 0, startHeight, queue) ||
                    !Propagate(block.Fallthrough, 0, startHeight, queue))
                {
                    return false;
                }
            }
            else if (block.Kind == BlockEnd.Fallthrough)
            {
                if (!Propagate(block.Fallthrough, 0, startHeight, queue))
                {
                    return false;
                }
            }
        }

        for (int b = 0; b < blocks.Count; b++)
        {
            if (startHeight[b] != 0)
            {
                return false;
            }
        }

        Transform(method, instructions, blocks, random, body);
        return true;
    }

    private static bool Propagate(int block, int height, int?[] startHeight, Queue<int> queue)
    {
        if (startHeight[block] == null)
        {
            startHeight[block] = height;
            queue.Enqueue(block);
            return true;
        }

        return startHeight[block] == height;
    }

    private static void Transform(
        MethodDefinition method,
        Mono.Collections.Generic.Collection<Instruction> instructions,
        List<Block> blocks,
        Random random,
        MethodBody body)
    {
        int blockCount = blocks.Count;

        var state = new VariableDefinition(method.Module.TypeSystem.Int32);
        body.Variables.Add(state);
        body.InitLocals = true;
        body.MaxStackSize = Math.Max(body.MaxStackSize, 8);

        int[] stateId = Enumerable.Range(0, blockCount).OrderBy(_ => random.Next()).ToArray();
        int[] blockForState = new int[blockCount];
        for (int b = 0; b < blockCount; b++)
        {
            blockForState[stateId[b]] = b;
        }

        var labelByBlock = new Instruction[blockCount];
        var blockCodes = new List<Instruction>[blockCount];
        Instruction dispatcherLabel = Instruction.Create(OpCodes.Nop);

        for (int b = 0; b < blockCount; b++)
        {
            Block block = blocks[b];
            var code = new List<Instruction>();
            var label = Instruction.Create(OpCodes.Nop);
            labelByBlock[b] = label;
            code.Add(label);

            Instruction last = instructions[block.End];
            int copyEnd = block.Kind == BlockEnd.UnconditionalBranch || block.Kind == BlockEnd.ConditionalBranch
                ? block.End - 1
                : block.End;

            for (int i = block.Start; i <= copyEnd; i++)
            {
                code.Add(instructions[i]);
            }

            switch (block.Kind)
            {
                case BlockEnd.UnconditionalBranch:
                    code.Add(Instruction.Create(OpCodes.Ldc_I4, stateId[block.Target]));
                    code.Add(Instruction.Create(OpCodes.Stloc, state));
                    code.Add(Instruction.Create(OpCodes.Br, dispatcherLabel));
                    break;

                case BlockEnd.ConditionalBranch:
                    Instruction trueLabel = Instruction.Create(OpCodes.Nop);
                    code.Add(Instruction.Create(last.OpCode, trueLabel));
                    code.Add(Instruction.Create(OpCodes.Ldc_I4, stateId[block.Fallthrough]));
                    code.Add(Instruction.Create(OpCodes.Stloc, state));
                    code.Add(Instruction.Create(OpCodes.Br, dispatcherLabel));
                    code.Add(trueLabel);
                    code.Add(Instruction.Create(OpCodes.Ldc_I4, stateId[block.Target]));
                    code.Add(Instruction.Create(OpCodes.Stloc, state));
                    code.Add(Instruction.Create(OpCodes.Br, dispatcherLabel));
                    break;

                case BlockEnd.Fallthrough:
                    code.Add(Instruction.Create(OpCodes.Ldc_I4, stateId[block.Fallthrough]));
                    code.Add(Instruction.Create(OpCodes.Stloc, state));
                    code.Add(Instruction.Create(OpCodes.Br, dispatcherLabel));
                    break;

                case BlockEnd.Return:
                case BlockEnd.Throw:
                    break;
            }

            blockCodes[b] = code;
        }

        var output = new List<Instruction>();
        output.Add(Instruction.Create(OpCodes.Ldc_I4, stateId[0]));
        output.Add(Instruction.Create(OpCodes.Stloc, state));
        output.Add(Instruction.Create(OpCodes.Br, dispatcherLabel));
        output.Add(dispatcherLabel);
        output.Add(Instruction.Create(OpCodes.Ldloc, state));

        var switchTargets = new Instruction[blockCount];
        for (int id = 0; id < blockCount; id++)
        {
            switchTargets[id] = labelByBlock[blockForState[id]];
        }

        output.Add(Instruction.Create(OpCodes.Switch, switchTargets));
        output.Add(Instruction.Create(OpCodes.Ldc_I4, stateId[0]));
        output.Add(Instruction.Create(OpCodes.Stloc, state));
        output.Add(Instruction.Create(OpCodes.Br, dispatcherLabel));

        for (int b = 0; b < blockCount; b++)
        {
            output.AddRange(blockCodes[b]);
        }

        instructions.Clear();
        foreach (Instruction instruction in output)
        {
            instructions.Add(instruction);
        }
    }

    private static int PopCount(StackBehaviour behaviour)
    {
        return behaviour switch
        {
            StackBehaviour.Pop0 => 0,
            StackBehaviour.Pop1 => 1,
            StackBehaviour.Pop1_pop1 => 2,
            StackBehaviour.Popi => 1,
            StackBehaviour.Popi_pop1 => 2,
            StackBehaviour.Popi_popi => 2,
            StackBehaviour.Popi_popi8 => 2,
            StackBehaviour.Popi_popi_popi => 3,
            StackBehaviour.Popi_popr4 => 2,
            StackBehaviour.Popi_popr8 => 2,
            StackBehaviour.Popref => 1,
            StackBehaviour.Popref_pop1 => 2,
            StackBehaviour.Popref_popi => 2,
            StackBehaviour.Popref_popi_popi => 3,
            StackBehaviour.Popref_popi_popi8 => 3,
            StackBehaviour.Popref_popi_popr4 => 3,
            StackBehaviour.Popref_popi_popr8 => 3,
            StackBehaviour.Popref_popi_popref => 3,
            StackBehaviour.PopAll => 0,
            _ => -1
        };
    }

    private static int PushCount(StackBehaviour behaviour)
    {
        return behaviour switch
        {
            StackBehaviour.Push0 => 0,
            StackBehaviour.Push1 => 1,
            StackBehaviour.Push1_push1 => 2,
            StackBehaviour.Pushi => 1,
            StackBehaviour.Pushi8 => 1,
            StackBehaviour.Pushr4 => 1,
            StackBehaviour.Pushr8 => 1,
            StackBehaviour.Pushref => 1,
            _ => -1
        };
    }
}
