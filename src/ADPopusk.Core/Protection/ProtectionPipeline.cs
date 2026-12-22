using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ADPopusk.Core.Analysis;
using ADPopusk.Core.Models;
using ADPopusk.Core.Obfuscation;
using ADPopusk.Core.Runtime;
using ADPopusk.Core.Signing;
using Mono.Cecil;
using Mono.Cecil.Rocks;

namespace ADPopusk.Core.Protection;

public sealed class ProtectionPipeline
{
    public ProtectionResult Protect(
        ProtectionOptions options,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        log ??= _ => { };
        var result = new ProtectionResult
        {
            CreatedAt = DateTimeOffset.UtcNow
        };

        try
        {
            return ProtectCore(options, result, log, cancellationToken);
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Errors.Add($"{ex.GetType().Name}: {ex.Message}");
            log($"Ошибка: {ex.GetType().Name}: {ex.Message}");
            return result;
        }
    }

    private ProtectionResult ProtectCore(
        ProtectionOptions options,
        ProtectionResult result,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(options.InputPath))
        {
            result.Errors.Add("Не указан защищаемый файл.");
            return result;
        }

        string inputPath = Path.GetFullPath(options.InputPath);
        if (!File.Exists(inputPath))
        {
            result.Errors.Add($"Файл не найден: {inputPath}");
            return result;
        }

        string inputDirectory = Path.GetDirectoryName(inputPath) ?? string.Empty;
        string outputDirectory = string.IsNullOrWhiteSpace(options.OutputDirectory)
            ? Path.Combine(inputDirectory, "Protected")
            : Path.GetFullPath(options.OutputDirectory);

        if (PathsEqual(inputDirectory, outputDirectory))
        {
            result.Errors.Add("Папка результата должна отличаться от папки исходного приложения.");
            return result;
        }

        result.InputPath = inputPath;
        result.OutputDirectory = outputDirectory;

        log($"Анализ: {inputPath}");
        AnalysisReport report = AssemblyAnalyzer.Analyze(inputPath);
        result.Warnings.AddRange(report.Warnings);
        if (!report.Supported)
        {
            result.Errors.AddRange(report.Errors.Count > 0 ? report.Errors : new[] { "Сборка не поддерживается." });
            return result;
        }

        string managedPath = report.FilePath;
        result.AssemblyName = report.AssemblyName;
        result.AssemblyVersion = report.AssemblyVersion;
        result.TargetFramework = report.TargetFramework;
        result.ManagedInputPath = managedPath;
        result.Sha256Before = report.Sha256;
        result.SizeBefore = report.FileSize;

        Directory.CreateDirectory(outputDirectory);
        string outputAssemblyPath = Path.Combine(outputDirectory, report.FileName);
        result.OutputAssemblyPath = outputAssemblyPath;
        result.OutputLauncherPath = outputAssemblyPath;
        result.Customer = options.Customer ?? string.Empty;

        cancellationToken.ThrowIfCancellationRequested();

        if (options.CopyInputDirectory)
        {
            log("Копирование файлов приложения...");
            int copied = CopyInputDirectory(managedPath, outputDirectory, options.StripMetadata);
            log($"Скопировано файлов: {copied}.");
        }

        if (report.IsAppHost)
        {
            string hostOutputPath = Path.Combine(outputDirectory, Path.GetFileName(inputPath));
            if (File.Exists(hostOutputPath))
            {
                result.OutputLauncherPath = hostOutputPath;
            }
        }

        string buildId = Guid.NewGuid().ToString("N");
        result.BuildId = buildId;
        int seed = options.Seed ?? DeriveSeed(buildId);
        byte[] encryptionKey = RandomNumberGenerator.GetBytes(32);
        string keyBase64 = Convert.ToBase64String(encryptionKey);
        int opaqueValue = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        string runtimeAssemblyName = CreateRuntimeAssemblyName(report.AssemblyName, outputDirectory, inputDirectory, seed);
        string runtimeFileName = runtimeAssemblyName + ".dll";
        string runtimePath = Path.Combine(outputDirectory, runtimeFileName);
        bool needsRuntime = options.EncryptStrings || options.ControlFlow || options.AntiTamper || options.AntiDebug;

        using IntegrityKey? integrityKey = options.AntiTamper
            ? IntegrityKey.LoadOrCreate(options.KeyDirectory)
            : null;
        string modulusBase64 = integrityKey?.ModulusBase64 ?? string.Empty;
        string exponentBase64 = integrityKey?.ExponentBase64 ?? string.Empty;

        log($"Сборка: {report.AssemblyName} {report.AssemblyVersion} ({report.TargetFramework})");
        log($"BuildId: {buildId}");
        if (options.AntiTamper)
        {
            log("Целостность: RSA-манифест (target + runtime), ключ строк привязан к хешу target.");
        }

        using var resolver = AssemblyAnalyzer.CreateResolver(managedPath);
        var readerParameters = new ReaderParameters
        {
            InMemory = true,
            ReadSymbols = false,
            ReadingMode = ReadingMode.Immediate,
            AssemblyResolver = resolver
        };

        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(managedPath, readerParameters);
        ModuleDefinition module = assembly.MainModule;
        module.Mvid = Guid.NewGuid();

        cancellationToken.ThrowIfCancellationRequested();

        if (options.RenameSymbols)
        {
            log("Переименование символов...");
            RenameResult rename = SymbolRenamer.Rename(assembly, options, report, seed);
            result.Stats.TypesRenamed = rename.TypesRenamed;
            result.Stats.MethodsRenamed = rename.MethodsRenamed;
            result.Stats.FieldsRenamed = rename.FieldsRenamed;
            result.Stats.PropertiesRenamed = rename.PropertiesRenamed;
            result.Stats.EventsRenamed = rename.EventsRenamed;
            result.Stats.ParametersRenamed = rename.ParametersRenamed;
            result.Stats.GenericParametersRenamed = rename.GenericParametersRenamed;
            result.Stats.NamespacesRenamed = rename.NamespacesRenamed;
            log($"Переименовано: типов {rename.TypesRenamed}, namespace {rename.NamespacesRenamed}, методов {rename.MethodsRenamed}, полей {rename.FieldsRenamed}, свойств {rename.PropertiesRenamed}, событий {rename.EventsRenamed}, параметров {rename.ParametersRenamed}, generic-параметров {rename.GenericParametersRenamed}.");
        }

        SimplifyMacros(assembly);
        RuntimeReferences? runtimeReferences = null;
        byte[]? runtimeTemplate = null;
        if (needsRuntime)
        {
            log("Подготовка runtime...");
            byte[] rawRuntime = RuntimePatcher.LoadTemplate();
            PreparedRuntime preparedRuntime = RuntimeProtector.Prepare(
                rawRuntime,
                runtimeAssemblyName,
                runtimeFileName,
                seed,
                options.ObfuscateRuntime);
            runtimeTemplate = preparedRuntime.Template;
            runtimeReferences = new RuntimeReferences(module, preparedRuntime.Symbols);
        }

        if (options.EncryptStrings && runtimeReferences != null)
        {
            log("Шифрование строк...");
            StringEncryptionResult encryption = StringEncryptor.Encrypt(assembly, runtimeReferences, encryptionKey);
            result.Stats.StringsEncrypted = encryption.StringsEncrypted;
            log($"Зашифровано строковых литералов: {encryption.StringsEncrypted}.");
        }

        if (options.ControlFlow && runtimeReferences != null)
        {
            var random = new Random(unchecked(seed ^ 0x5A17C3E9));

            log("Control-flow flattening...");
            FlattenResult flatten = ControlFlowFlattener.Obfuscate(assembly, random);
            result.Stats.FlattenedMethods = flatten.Methods;
            result.Stats.FlattenedBlocks = flatten.Blocks;
            log($"Flattening: методов {flatten.Methods}, блоков {flatten.Blocks}.");

            log("Control-flow обфускация...");
            ControlFlowResult controlFlow = ControlFlowObfuscator.Obfuscate(assembly, runtimeReferences, opaqueValue, random);
            result.Stats.ControlFlowSites = controlFlow.Sites;
            result.Stats.ControlFlowDeadInstructions = controlFlow.DeadInstructions;
            log($"Вставлено opaque-предикатов: {controlFlow.Sites}, мёртвых инструкций: {controlFlow.DeadInstructions}.");
        }

        if (options.StripMetadata)
        {
            log("Очистка метаданных...");
            int removed = MetadataStripper.Strip(assembly, removePdbResources: true);
            result.Stats.MetadataItemsRemoved = removed;
            log($"Удалено отладочных метаданных/ресурсов: {removed}.");
        }

        DecoyResult? decoyResult = null;
        if (options.Decoys)
        {
            log("Внедрение decoy-объектов...");
            decoyResult = DecoyInjector.Inject(assembly, seed);
            result.Stats.DecoyTypes = decoyResult.Types;
            result.Stats.DecoyMethods = decoyResult.Methods;
            result.Stats.DecoyResources = decoyResult.Resources;
            log($"Добавлено decoy: типов {decoyResult.Types}, методов {decoyResult.Methods}, ресурсов {decoyResult.Resources}.");
        }

        if (runtimeReferences != null)
        {
            log("Внедрение runtime-проверок...");
            RuntimeInjector.Inject(assembly, runtimeReferences, options, modulusBase64, exponentBase64, decoyResult);
        }

        if (options.Watermark)
        {
            AddWatermark(assembly, buildId, options.Customer ?? string.Empty, result);
        }

        OptimizeMacros(assembly);

        cancellationToken.ThrowIfCancellationRequested();

        log("Запись защищённой сборки...");
        assembly.Write(outputAssemblyPath, new WriterParameters { WriteSymbols = false });

        if (options.MetadataPadding)
        {
            int paddingLength = RandomNumberGenerator.GetInt32(64, 513);
            byte[] padding = RandomNumberGenerator.GetBytes(paddingLength);
            using (var paddingStream = new FileStream(outputAssemblyPath, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                paddingStream.Write(padding, 0, padding.Length);
            }

            result.Stats.PaddingBytes = paddingLength;
            log($"Добавлен random padding: {paddingLength} байт.");
        }

        result.Sha256After = AssemblyAnalyzer.ComputeFileHash(outputAssemblyPath);
        result.SizeAfter = new FileInfo(outputAssemblyPath).Length;

        if (!string.IsNullOrWhiteSpace(options.PfxPath))
        {
            log("Подпись Authenticode...");
            string pfxPath = Path.GetFullPath(options.PfxPath);
            SigningResult signing = AuthenticodeSigner.Sign(
                outputAssemblyPath,
                pfxPath,
                options.PfxPassword,
                options.TimestampUrl);
            bool launcherSigned = true;
            string launcherFailure = string.Empty;

            if (signing.Success && !string.IsNullOrEmpty(result.OutputLauncherPath) &&
                !PathsEqual(result.OutputLauncherPath, outputAssemblyPath) &&
                File.Exists(result.OutputLauncherPath))
            {
                SigningResult hostSigning = AuthenticodeSigner.Sign(
                    result.OutputLauncherPath,
                    pfxPath,
                    options.PfxPassword,
                    options.TimestampUrl);
                launcherSigned = hostSigning.Success;
                if (!launcherSigned)
                {
                    launcherFailure = hostSigning.Message;
                }
            }

            result.Signed = signing.Success && launcherSigned;
            result.SigningStatus = signing.Success
                ? (launcherSigned ? signing.Message : signing.Message + " " + launcherFailure)
                : signing.Message;

            if (signing.Success)
            {
                if (launcherSigned)
                {
                    log(signing.Message);
                }
                else
                {
                    result.Warnings.Add(launcherFailure);
                    log($"Предупреждение: {launcherFailure}");
                }

                result.Sha256After = AssemblyAnalyzer.ComputeFileHash(outputAssemblyPath);
                result.SizeAfter = new FileInfo(outputAssemblyPath).Length;
            }
            else
            {
                result.Warnings.Add(signing.Message);
                log($"Предупреждение: {signing.Message}");
            }
        }
        else
        {
            result.SigningStatus = "Подпись не запрошена (PFX не указан).";
        }

        if (runtimeReferences != null)
        {
            string targetHash = options.AntiTamper
                ? AssemblyAnalyzer.ComputeFileHash(outputAssemblyPath)
                : string.Empty;
            result.ExpectedHash = targetHash;

            string rawKeyBase64 = keyBase64;
            string wrappedKeyBase64 = string.Empty;
            if (options.AntiTamper)
            {
                wrappedKeyBase64 = IntegrityKeyWrap.Wrap(encryptionKey, targetHash);
                rawKeyBase64 = string.Empty;
            }

            log("Финализация runtime...");
            byte[] patched = RuntimePatcher.Patch(runtimeTemplate!, new RuntimePatchOptions
            {
                AssemblyName = runtimeAssemblyName,
                FileName = runtimeFileName,
                RawKeyBase64 = rawKeyBase64,
                WrappedKeyBase64 = wrappedKeyBase64,
                OpaqueValue = opaqueValue
            });
            File.WriteAllBytes(runtimePath, patched);
            result.RuntimeAssemblyName = runtimeAssemblyName;
            result.RuntimeAssemblyPath = runtimePath;
            log($"Runtime: {runtimeFileName}");

            if (options.AntiTamper)
            {
                string runtimeHash = AssemblyAnalyzer.ComputeFileHash(runtimePath);
                string manifestPath = outputAssemblyPath + ".adp";
                string payload = string.Join(
                    "\n",
                    "ADPOPUSK-MANIFEST-1",
                    buildId,
                    report.FileName,
                    targetHash,
                    runtimeFileName,
                    runtimeHash);
                byte[] signature = integrityKey!.Sign(payload);
                string manifest = payload + "\n" + Convert.ToBase64String(signature) + "\n";
                File.WriteAllText(manifestPath, manifest, new UTF8Encoding(false));
                result.ManifestPath = manifestPath;
                result.IntegrityMode = "rsa-manifest";
                log($"Манифест целостности: {Path.GetFileName(manifestPath)}");
            }
            else
            {
                string staleManifest = outputAssemblyPath + ".adp";
                if (File.Exists(staleManifest))
                {
                    File.Delete(staleManifest);
                }

                result.IntegrityMode = "none";
            }

            string depsPath = FindDepsJson(outputDirectory, inputPath, report);
            if (File.Exists(depsPath))
            {
                if (DepsJsonPatcher.TryPatch(depsPath, runtimeAssemblyName, runtimeFileName, report.FileName, report.AssemblyName, out string depsMessage))
                {
                    result.DepsJsonPatched = true;
                    log(depsMessage);
                }
                else
                {
                    result.Errors.Add(depsMessage);
                    log($"Ошибка: {depsMessage}");
                }
            }
            else if (report.RuntimeFamily == ".NET")
            {
                string warning = "deps.json не найден. Для .NET-приложения защищённая сборка может не найти runtime; публикуйте приложение папкой с deps.json.";
                result.Warnings.Add(warning);
                log($"Предупреждение: {warning}");
            }
        }

        result.EncryptionKeyBase64 = keyBase64;
        result.Success = result.Errors.Count == 0;
        if (result.Success)
        {
            log("Готово.");
        }

        log($"Было: {result.SizeBefore} байт, {result.Sha256Before}");
        log($"Стало: {result.SizeAfter} байт, {result.Sha256After}");
        if (!string.IsNullOrEmpty(result.OutputLauncherPath) &&
            !PathsEqual(result.OutputLauncherPath, outputAssemblyPath))
        {
            log($"Запуск: {result.OutputLauncherPath}");
            log($"Защищённая сборка: {outputAssemblyPath}");
        }
        else
        {
            log($"Результат: {outputAssemblyPath}");
        }

        return result;
    }

    private static string FindDepsJson(string outputDirectory, string requestedInputPath, AnalysisReport report)
    {
        var candidates = new List<string>();
        string requestedBase = Path.GetFileNameWithoutExtension(requestedInputPath);
        if (!string.IsNullOrEmpty(requestedBase))
        {
            candidates.Add(Path.Combine(outputDirectory, requestedBase + ".deps.json"));
        }

        if (!string.IsNullOrEmpty(report.AssemblyName))
        {
            candidates.Add(Path.Combine(outputDirectory, report.AssemblyName + ".deps.json"));
        }

        string? assemblyBase = Path.GetFileNameWithoutExtension(report.FileName);
        if (!string.IsNullOrEmpty(assemblyBase))
        {
            candidates.Add(Path.Combine(outputDirectory, assemblyBase + ".deps.json"));
        }

        return candidates.FirstOrDefault(c => File.Exists(c)) ?? candidates[0];
    }

    private static void AddWatermark(AssemblyDefinition assembly, string buildId, string customer, ProtectionResult result)
    {
        var payload = new
        {
            protector = "ADPopusk",
            version = "2.0.0",
            buildId,
            customer = customer ?? string.Empty,
            assembly = result.AssemblyName,
            assemblyVersion = result.AssemblyVersion,
            targetFramework = result.TargetFramework,
            createdAtUtc = result.CreatedAt.ToString("O")
        };

        byte[] data = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions { WriteIndented = true });
        assembly.MainModule.Resources.Add(new EmbeddedResource(
            "ADPopusk.BuildInfo.json",
            ManifestResourceAttributes.Private,
            data));
    }

    private int CopyInputDirectory(string inputAssemblyPath, string outputDirectory, bool stripMetadata)
    {
        string inputDirectory = Path.GetDirectoryName(inputAssemblyPath)!;
        string outputFull = EnsureTrailingSeparator(Path.GetFullPath(outputDirectory));
        string inputFull = EnsureTrailingSeparator(Path.GetFullPath(inputDirectory));
        int copied = 0;

        foreach (string source in Directory.EnumerateFiles(inputDirectory, "*", SearchOption.AllDirectories))
        {
            string fullSource = Path.GetFullPath(source);
            if (PathsEqual(fullSource, inputAssemblyPath))
            {
                continue;
            }

            if (fullSource.StartsWith(outputFull, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (stripMetadata && fullSource.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relative = Path.GetRelativePath(inputDirectory, fullSource);
            string destination = Path.Combine(outputDirectory, relative);
            string? destinationDirectory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            File.Copy(fullSource, destination, overwrite: true);
            copied++;
        }

        return copied;
    }

    private static void SimplifyMacros(AssemblyDefinition assembly)
    {
        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                SimplifyType(type);
            }
        }
    }

    private static void SimplifyType(TypeDefinition type)
    {
        foreach (var method in type.Methods)
        {
            if (method.HasBody)
            {
                method.Body.SimplifyMacros();
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            SimplifyType(nested);
        }
    }

    private static void OptimizeMacros(AssemblyDefinition assembly)
    {
        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                OptimizeType(type);
            }
        }
    }

    private static void OptimizeType(TypeDefinition type)
    {
        foreach (var method in type.Methods)
        {
            if (method.HasBody)
            {
                method.Body.OptimizeMacros();
                if (method.Body.MaxStackSize < 16)
                {
                    method.Body.MaxStackSize = 16;
                }
            }
        }

        foreach (var nested in type.NestedTypes)
        {
            OptimizeType(nested);
        }
    }

    private static string CreateRuntimeAssemblyName(string assemblyName, string outputDirectory, string inputDirectory, int seed)
    {
        string baseName = SanitizeAssemblyName(assemblyName);
        for (int attempt = 0; attempt < 100; attempt++)
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(4);
            string suffix = Convert.ToHexString(bytes).ToLowerInvariant();
            string candidate = $"{baseName}.Core.{suffix}";
            string file = candidate + ".dll";
            if (!File.Exists(Path.Combine(outputDirectory, file)) && !File.Exists(Path.Combine(inputDirectory, file)))
            {
                return candidate;
            }
        }

        return $"{baseName}.Core.{seed:x8}";
    }

    private static string SanitizeAssemblyName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "App";
        }

        var builder = new StringBuilder();
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '.' || c == '_')
            {
                builder.Append(c);
            }
        }

        string result = builder.ToString().Trim('.');
        return string.IsNullOrEmpty(result) ? "App" : result;
    }

    private static int DeriveSeed(string buildId)
    {
        byte[] bytes = Convert.FromHexString(buildId);
        return BitConverter.ToInt32(bytes, 0);
    }

    private static bool PathsEqual(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSeparator(string path)
    {
        return path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
    }
}
