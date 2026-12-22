using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Obfuscation;

internal sealed class DecoyResult
{
    public int Types { get; set; }
    public int Methods { get; set; }
    public int Resources { get; set; }
    public MethodDefinition? CheckMethod { get; set; }
    public MethodDefinition? FailMethod { get; set; }
}

/// <summary>
/// Adds plausible-looking but unused licensing/integrity classes and fake resources.
/// Decoys are injected after renaming so their names look like real application security code.
/// </summary>
internal static class DecoyInjector
{
    public static DecoyResult Inject(AssemblyDefinition assembly, int seed)
    {
        var result = new DecoyResult();
        ModuleDefinition module = assembly.MainModule;
        var random = new Random(unchecked(seed ^ 0x2C1B3C6D));
        var existingTypes = new HashSet<string>(module.Types.Select(t => t.FullName), StringComparer.Ordinal);
        string root = BuildRootNamespace(assembly.Name.Name);
        string buildId = Guid.NewGuid().ToString("N");
        string customer = "DECOY-" + RandomHex(random, 4);
        string machineId = "HWID-" + RandomHex(random, 8);
        string token = Convert.ToBase64String(Encoding.UTF8.GetBytes("trial:" + RandomHex(random, 8)));

        AddType(module, existingTypes, root + ".Licensing", "LicenseValidator", type =>
        {
            AddConstField(module, type, "Prefix", "ADP-");
            AddValidateMethod(module, type);
            AddStringMethod(module, type, "GetMachineId", machineId);
            AddBoolMethod(module, type, "IsTrialExpired", false);
            AddStringMethod(module, type, "DecryptPayload", RandomBase64(random, 48));
            AddStringMethod(module, type, "GetLicenseUrl", "https://licensing." + RandomHex(random, 5) + ".invalid/api/v1/validate");
            result.CheckMethod = AddBoolMethod(module, type, "EnsureLicense", true);
            result.FailMethod = AddVoidMethod(module, type, "DenyAccess");
        }, result);

        AddType(module, existingTypes, root + ".Licensing", "TrialGuard", type =>
        {
            AddBoolMethod(module, type, "CheckTrial", true);
            AddIntMethod(module, type, "GetRemainingDays", random.Next(7, 45));
            AddStringMethod(module, type, "GetTrialToken", token);
            AddStringMethod(module, type, "GetTrialId", "TRIAL-" + RandomHex(random, 6));
        }, result);

        AddType(module, existingTypes, root + ".Licensing", "ActivationService", type =>
        {
            AddBoolMethod(module, type, "Activate", true);
            AddStringMethod(module, type, "GetStatus", "ACTIVE");
            AddBoolMethod(module, type, "SendRequest", false);
            AddStringMethod(module, type, "GetActivationId", Guid.NewGuid().ToString("N"));
        }, result);

        AddType(module, existingTypes, root + ".Security", "IntegrityProbe", type =>
        {
            AddBoolMethod(module, type, "Verify", true);
            AddStringMethod(module, type, "ComputeFingerprint", RandomHex(random, 16));
            AddBoolMethod(module, type, "IsDebuggerDetected", false);
            AddBoolMethod(module, type, "Check", true);
        }, result);

        AddDecoyResource(module, "license.dat", RandomNumberGenerator.GetBytes(random.Next(96, 192)), ref result);
        AddDecoyResource(module, "trial.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            trialId = "TRIAL-" + RandomHex(random, 6),
            customer = "DECOY-" + RandomHex(random, 4),
            expiresUtc = DateTime.UtcNow.AddDays(random.Next(7, 30)).ToString("O"),
            features = new[] { "core", "export", "pro" }
        }), ref result);
        AddDecoyResource(module, "activation.cache", JsonSerializer.SerializeToUtf8Bytes(new
        {
            activationId = Guid.NewGuid().ToString("N"),
            status = "ACTIVE",
            machine = machineId
        }), ref result);
        AddDecoyResource(module, "ADPopusk.BuildInfo.alt.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            protector = "ADPopusk",
            buildId,
            customer,
            assembly = assembly.Name.Name,
            createdAtUtc = DateTime.UtcNow.AddMinutes(-random.Next(30, 240)).ToString("O")
        }), ref result);

        return result;
    }

    private static void AddType(
        ModuleDefinition module,
        HashSet<string> existingTypes,
        string @namespace,
        string baseName,
        Action<TypeDefinition> configure,
        DecoyResult result)
    {
        string name = baseName;
        string fullName = @namespace + "." + name;
        if (existingTypes.Contains(fullName))
        {
            name = baseName + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            fullName = @namespace + "." + name;
        }

        existingTypes.Add(fullName);
        var type = new TypeDefinition(
            @namespace,
            name,
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Abstract |
            TypeAttributes.BeforeFieldInit | TypeAttributes.Class | TypeAttributes.AnsiClass | TypeAttributes.AutoLayout)
        {
            BaseType = module.TypeSystem.Object
        };

        configure(type);
        module.Types.Add(type);
        result.Types++;
        result.Methods += type.Methods.Count(method => method.HasBody);
    }

    private static void AddConstField(ModuleDefinition module, TypeDefinition type, string name, string value)
    {
        type.Fields.Add(new FieldDefinition(
            name,
            FieldAttributes.Private | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault,
            module.TypeSystem.String)
        {
            Constant = value
        });
    }

    private static MethodDefinition AddValidateMethod(ModuleDefinition module, TypeDefinition type)
    {
        MethodDefinition method = AddMethod(module, type, "Validate", module.TypeSystem.Boolean, module.TypeSystem.String);
        var startsWith = new MethodReference("StartsWith", module.TypeSystem.Boolean, module.TypeSystem.String)
        {
            HasThis = true,
            ExplicitThis = false,
            CallingConvention = MethodCallingConvention.Default
        };
        startsWith.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));

        Instruction fail = Instruction.Create(OpCodes.Ldc_I4_0);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Brfalse, fail));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, "ADP-"));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Callvirt, startsWith));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        method.Body.Instructions.Add(fail);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        return method;
    }

    private static MethodDefinition AddStringMethod(ModuleDefinition module, TypeDefinition type, string name, string value)
    {
        MethodDefinition method = AddMethod(module, type, name, module.TypeSystem.String);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, value));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        return method;
    }

    private static MethodDefinition AddBoolMethod(ModuleDefinition module, TypeDefinition type, string name, bool value)
    {
        MethodDefinition method = AddMethod(module, type, name, module.TypeSystem.Boolean);
        method.Body.Instructions.Add(Instruction.Create(value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        return method;
    }

    private static MethodDefinition AddIntMethod(ModuleDefinition module, TypeDefinition type, string name, int value)
    {
        MethodDefinition method = AddMethod(module, type, name, module.TypeSystem.Int32);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, value));
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        return method;
    }

    private static MethodDefinition AddVoidMethod(ModuleDefinition module, TypeDefinition type, string name)
    {
        MethodDefinition method = AddMethod(module, type, name, module.TypeSystem.Void);
        method.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
        return method;
    }

    private static MethodDefinition AddMethod(
        ModuleDefinition module,
        TypeDefinition type,
        string name,
        TypeReference returnType,
        params TypeReference[] parameterTypes)
    {
        var method = new MethodDefinition(
            name,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
            returnType)
        {
            ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed
        };

        foreach (TypeReference parameterType in parameterTypes)
        {
            method.Parameters.Add(new ParameterDefinition(parameterType));
        }

        method.Body = new MethodBody(method);
        type.Methods.Add(method);
        return method;
    }

    private static void AddDecoyResource(ModuleDefinition module, string baseName, byte[] data, ref DecoyResult result)
    {
        string name = baseName;
        int counter = 1;
        while (module.Resources.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = Path.GetFileNameWithoutExtension(baseName) + "." + counter++ + Path.GetExtension(baseName);
        }

        module.Resources.Add(new EmbeddedResource(name, ManifestResourceAttributes.Private, data));
        result.Resources++;
    }

    private static string BuildRootNamespace(string assemblyName)
    {
        var builder = new StringBuilder();
        foreach (char c in assemblyName)
        {
            if (char.IsLetterOrDigit(c) || c == '.' || c == '_')
            {
                builder.Append(c);
            }
        }

        string root = builder.ToString().Trim('.');
        return string.IsNullOrEmpty(root) ? "App" : root;
    }

    private static string RandomHex(Random random, int bytes)
    {
        byte[] data = new byte[bytes];
        random.NextBytes(data);
        return Convert.ToHexString(data).ToLowerInvariant();
    }

    private static string RandomBase64(Random random, int bytes)
    {
        byte[] data = new byte[bytes];
        random.NextBytes(data);
        return Convert.ToBase64String(data);
    }
}
