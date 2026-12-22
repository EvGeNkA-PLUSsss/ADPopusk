using System.Security.Cryptography;
using ADPopusk.Core.Models;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ADPopusk.Core.Analysis;

public static class AssemblyAnalyzer
{
    private static readonly string[] WpfAssemblyNames = { "PresentationFramework", "PresentationCore", "WindowsBase" };

    public static AnalysisReport Analyze(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            var empty = new AnalysisReport();
            empty.Errors.Add("Путь к файлу не задан.");
            return empty;
        }

        string requestedPath = Path.GetFullPath(path);
        AnalysisReport report = AnalyzeSingle(requestedPath);
        report.RequestedPath = requestedPath;

        if (!report.IsManagedAssembly && File.Exists(requestedPath) &&
            string.Equals(Path.GetExtension(requestedPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            string? directory = Path.GetDirectoryName(requestedPath);
            if (!string.IsNullOrEmpty(directory))
            {
                string baseName = Path.GetFileNameWithoutExtension(requestedPath);
                string candidate = Path.Combine(directory, baseName + ".dll");
                bool hasRuntimeConfig = File.Exists(Path.Combine(directory, baseName + ".runtimeconfig.json"));
                bool hasDeps = File.Exists(Path.Combine(directory, baseName + ".deps.json"));

                if (File.Exists(candidate) && (hasRuntimeConfig || hasDeps))
                {
                    AnalysisReport managed = AnalyzeSingle(candidate);
                    managed.RequestedPath = requestedPath;
                    if (managed.IsManagedAssembly)
                    {
                        managed.IsAppHost = true;
                        managed.HostPath = requestedPath;
                        managed.Warnings.Insert(0, $"Выбран .NET apphost: защищается управляемая сборка {managed.FileName}.");
                        return managed;
                    }
                }
                else if (hasRuntimeConfig || hasDeps)
                {
                    report.Errors.Clear();
                    report.Errors.Add(
                        "Обнаружен .NET apphost, но рядом нет управляемой сборки <имя>.dll. " +
                        "Если приложение опубликовано как single-file, защита не поддерживается — опубликуйте его папкой.");
                }
            }
        }

        return report;
    }

    private static AnalysisReport AnalyzeSingle(string fullPath)
    {
        var report = new AnalysisReport();
        report.RequestedPath = fullPath;
        report.FilePath = fullPath;
        report.FileName = Path.GetFileName(fullPath);

        if (!File.Exists(fullPath))
        {
            report.Errors.Add($"Файл не найден: {fullPath}");
            return report;
        }

        var info = new FileInfo(fullPath);
        report.FileSize = info.Length;

        try
        {
            report.Sha256 = ComputeFileHash(fullPath);
        }
        catch (Exception ex)
        {
            report.Errors.Add($"Не удалось прочитать файл: {ex.Message}");
            return report;
        }

        try
        {
            using var resolver = CreateResolver(fullPath);
            var readerParameters = new ReaderParameters
            {
                InMemory = true,
                ReadSymbols = false,
                ReadingMode = ReadingMode.Immediate,
                AssemblyResolver = resolver
            };

            using var assembly = AssemblyDefinition.ReadAssembly(fullPath, readerParameters);
            ModuleDefinition module = assembly.MainModule;

            report.IsManagedAssembly = true;
            report.AssemblyName = assembly.Name.Name;
            report.AssemblyVersion = assembly.Name.Version?.ToString() ?? string.Empty;
            report.ModuleKind = module.Kind.ToString();
            report.Architecture = module.Architecture.ToString();
            report.IsExecutable = assembly.EntryPoint != null;
            report.IsIlOnly = (module.Attributes & ModuleAttributes.ILOnly) == ModuleAttributes.ILOnly;
            report.IsMixedMode = !report.IsIlOnly;
            report.IsStrongNameSigned = assembly.Name.HasPublicKey || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0;

            report.TargetFramework = ReadTargetFramework(assembly);
            report.RuntimeFamily = ClassifyRuntime(report.TargetFramework);
            report.ReferencesWpf = assembly.Modules
                .SelectMany(m => m.AssemblyReferences)
                .Any(r => WpfAssemblyNames.Contains(r.Name, StringComparer.OrdinalIgnoreCase));
            report.ReferencesWinForms = assembly.Modules
                .SelectMany(m => m.AssemblyReferences)
                .Any(r => string.Equals(r.Name, "System.Windows.Forms", StringComparison.OrdinalIgnoreCase));
            report.UsesReflection = UsesReflection(module);
            report.UsesSerialization = UsesSerialization(assembly);
            report.HasInternalsVisibleTo = assembly.CustomAttributes.Any(a =>
                string.Equals(a.AttributeType.FullName, "System.Runtime.CompilerServices.InternalsVisibleToAttribute", StringComparison.Ordinal));
            report.HasXamlResources = module.Resources.Any(r =>
                r.Name.EndsWith(".g.resources", StringComparison.OrdinalIgnoreCase) ||
                r.Name.EndsWith(".baml", StringComparison.OrdinalIgnoreCase));

            CountMembers(module, report);

            if (report.IsMixedMode)
            {
                report.Errors.Add("Сборка содержит смешанный (C++/CLI) или нативный код. Cecil не может безопасно перезаписать такую сборку.");
            }

            if (report.IsStrongNameSigned)
            {
                report.Warnings.Add("Сборка имеет strong-name подпись. После изменения она станет невалидной (важно для .NET Framework).");
            }

            if (report.ReferencesWpf || report.HasXamlResources)
            {
                report.Warnings.Add("Обнаружен WPF/XAML. В безопасном режиме типы и поля WPF-классов исключаются из переименования.");
            }

            if (report.UsesReflection)
            {
                report.Warnings.Add("Используется reflection. Имена, встречающиеся в строковых литералах, исключаются из переименования; проверьте приложение после защиты.");
            }

            if (report.HasInternalsVisibleTo)
            {
                report.Warnings.Add("Есть InternalsVisibleTo: внутренние типы и члены не переименовываются в безопасном режиме.");
            }

            if (report.UsesSerialization)
            {
                report.Warnings.Add("Обнаружена сериализация. Сериализуемые типы и публичные члены JSON/XML-моделей не переименовываются.");
            }

            if (report.RuntimeFamily == ".NET Framework")
            {
                report.Warnings.Add("Для .NET Framework требуется runtime netstandard2.0 (поддерживается .NET Framework 4.7.2+).");
            }
        }
        catch (BadImageFormatException)
        {
            report.Errors.Add("Файл не является управляемой .NET-сборкой (native EXE, single-file или повреждённый файл). Поддерживаются обычные .NET .exe/.dll.");
        }
        catch (Exception ex)
        {
            report.Errors.Add($"Ошибка анализа сборки: {ex.GetType().Name}: {ex.Message}");
        }

        return report;
    }

    public static DefaultAssemblyResolver CreateResolver(string assemblyPath)
    {
        var resolver = new DefaultAssemblyResolver();
        string? directory = Path.GetDirectoryName(Path.GetFullPath(assemblyPath));
        if (!string.IsNullOrEmpty(directory))
        {
            resolver.AddSearchDirectory(directory);
        }

        // Target assemblies reference runtime assemblies (System.Runtime, System.Private.CoreLib,
        // etc.). Cecil needs them to decode custom attribute enum arguments even when it only
        // reads the target. In a single-file build the assemblies live in the extracted bundle
        // directory; in a normal build they live in the shared framework directory.
        TryAddSearchDirectory(resolver, Path.GetDirectoryName(typeof(object).Assembly.Location));

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string trustedPlatformAssemblies)
        {
            foreach (string trustedPath in trustedPlatformAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                TryAddSearchDirectory(resolver, Path.GetDirectoryName(trustedPath));
            }
        }

        TryAddSearchDirectory(resolver, AppContext.BaseDirectory);
        return resolver;
    }

    private static void TryAddSearchDirectory(DefaultAssemblyResolver resolver, string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            resolver.AddSearchDirectory(directory);
        }
        catch (ArgumentException)
        {
            // Already added.
        }
    }

    public static string ComputeFileHash(string path)
    {
        using var sha = SHA256.Create();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    private static string ReadTargetFramework(AssemblyDefinition assembly)
    {
        var attribute = assembly.CustomAttributes.FirstOrDefault(a =>
            string.Equals(a.AttributeType.FullName, "System.Runtime.Versioning.TargetFrameworkAttribute", StringComparison.Ordinal));

        if (attribute != null && attribute.ConstructorArguments.Count > 0)
        {
            return attribute.ConstructorArguments[0].Value?.ToString() ?? string.Empty;
        }

        var runtime = assembly.MainModule.Runtime;
        return runtime switch
        {
            TargetRuntime.Net_4_0 => ".NETFramework,Version=v4.0",
            TargetRuntime.Net_2_0 => ".NETFramework,Version=v2.0",
            TargetRuntime.Net_1_1 => ".NETFramework,Version=v1.1",
            TargetRuntime.Net_1_0 => ".NETFramework,Version=v1.0",
            _ => string.Empty
        };
    }

    private static string ClassifyRuntime(string targetFramework)
    {
        if (string.IsNullOrEmpty(targetFramework))
        {
            return "unknown";
        }

        if (targetFramework.Contains(".NETFramework", StringComparison.OrdinalIgnoreCase))
        {
            return ".NET Framework";
        }

        if (targetFramework.Contains(".NETCoreApp", StringComparison.OrdinalIgnoreCase))
        {
            return ".NET";
        }

        if (targetFramework.Contains(".NETStandard", StringComparison.OrdinalIgnoreCase))
        {
            return ".NET Standard";
        }

        return "unknown";
    }

    private static bool UsesReflection(ModuleDefinition module)
    {
        foreach (var type in module.GetTypeReferences())
        {
            string fullName = type.FullName;
            if (fullName.StartsWith("System.Reflection.", StringComparison.Ordinal) ||
                string.Equals(fullName, "System.Activator", StringComparison.Ordinal) ||
                string.Equals(fullName, "System.Type", StringComparison.Ordinal) ||
                fullName.StartsWith("System.Runtime.Serialization.FormatterServices", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool UsesSerialization(AssemblyDefinition assembly)
    {
        foreach (var module in assembly.Modules)
        {
            foreach (var reference in module.AssemblyReferences)
            {
                if (reference.Name.Contains("Serialization", StringComparison.OrdinalIgnoreCase) ||
                    reference.Name.Contains("Json", StringComparison.OrdinalIgnoreCase) ||
                    reference.Name.Equals("System.Xml", StringComparison.OrdinalIgnoreCase) ||
                    reference.Name.Equals("System.Xml.Linq", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            foreach (var type in module.GetTypeReferences())
            {
                string name = type.FullName;
                if (name.StartsWith("System.Runtime.Serialization.", StringComparison.Ordinal) ||
                    name.StartsWith("System.Xml.Serialization.", StringComparison.Ordinal) ||
                    name.StartsWith("System.Text.Json.", StringComparison.Ordinal) ||
                    name.StartsWith("Newtonsoft.Json.", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void CountMembers(ModuleDefinition module, AnalysisReport report)
    {
        report.TypeCount = module.Types.Count;
        int strings = 0;
        int methods = 0;
        int fields = 0;

        foreach (var type in module.Types)
        {
            CollectType(type, ref methods, ref fields, ref strings);
        }

        report.MethodCount = methods;
        report.FieldCount = fields;
        report.StringLiteralCount = strings;
    }

    private static void CollectType(TypeDefinition type, ref int methods, ref int fields, ref int strings)
    {
        methods += type.Methods.Count;
        fields += type.Fields.Count;

        foreach (var method in type.Methods)
        {
            if (!method.HasBody)
            {
                continue;
            }

            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode.Code == Code.Ldstr && instruction.Operand is string)
                {
                    strings++;
                }
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            CollectType(nested, ref methods, ref fields, ref strings);
        }
    }
}
