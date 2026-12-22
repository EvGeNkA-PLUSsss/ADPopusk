using System.Text;
using System.Text.Json;
using ADPopusk.Core.Analysis;
using ADPopusk.Core.Models;
using ADPopusk.Core.Protection;

namespace ADPopusk.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        try
        {
            string command = args[0].Trim().ToLowerInvariant();
            return command switch
            {
                "analyze" or "analysis" => RunAnalyze(args.Skip(1).ToArray()),
                "protect" => RunProtect(args.Skip(1).ToArray()),
                "version" or "--version" => PrintVersion(),
                _ => UnknownCommand(args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Ошибка: {ex.Message}");
            return 1;
        }
    }

    private static int RunAnalyze(string[] args)
    {
        var parsed = ParseOptions(args, allowOutput: false);
        if (string.IsNullOrWhiteSpace(parsed.InputPath))
        {
            Console.Error.WriteLine("Укажи файл: ADPopusk.Cli analyze <file.exe>");
            return 2;
        }

        AnalysisReport report = AssemblyAnalyzer.Analyze(parsed.InputPath);
        if (parsed.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            return report.Supported ? 0 : 1;
        }

        Console.WriteLine($"Файл: {report.FilePath}");
        if (report.IsAppHost)
        {
            Console.WriteLine($"Apphost: {report.RequestedPath}");
            Console.WriteLine($"Управляемая сборка: {report.FilePath}");
        }

        Console.WriteLine($"Размер: {report.FileSize} байт");
        Console.WriteLine($"SHA-256: {report.Sha256}");
        if (!report.IsManagedAssembly)
        {
            Console.WriteLine("Тип: не управляемая .NET-сборка");
        }
        else
        {
            Console.WriteLine($"Тип: {report.Summary}");
            Console.WriteLine($"Runtime: {report.RuntimeFamily}");
            Console.WriteLine($"IL-only: {report.IsIlOnly}; mixed-mode: {report.IsMixedMode}; strong-name: {report.IsStrongNameSigned}");
            Console.WriteLine($"Ссылки: WPF={report.ReferencesWpf}, WinForms={report.ReferencesWinForms}, reflection={report.UsesReflection}, serialization={report.UsesSerialization}, IVT={report.HasInternalsVisibleTo}");
            Console.WriteLine($"Объём: типов {report.TypeCount}, методов {report.MethodCount}, полей {report.FieldCount}, строк {report.StringLiteralCount}");
            Console.WriteLine($"Executable: {report.IsExecutable}");
        }

        foreach (string warning in report.Warnings)
        {
            Console.WriteLine($"  ! {warning}");
        }

        foreach (string error in report.Errors)
        {
            Console.WriteLine($"  x {error}");
        }

        Console.WriteLine(report.Supported ? "Поддерживается: да" : "Поддерживается: нет");
        return report.Supported ? 0 : 1;
    }

    private static int RunProtect(string[] args)
    {
        var parsed = ParseOptions(args, allowOutput: true);
        if (string.IsNullOrWhiteSpace(parsed.InputPath))
        {
            Console.Error.WriteLine("Укажи файл: ADPopusk.Cli protect <file.exe> -o <output-dir>");
            return 2;
        }

        bool safeMode = parsed.Safe && !parsed.Aggressive;
        var options = new ProtectionOptions
        {
            InputPath = parsed.InputPath,
            OutputDirectory = parsed.OutputDirectory ?? string.Empty,
            RenameSymbols = !parsed.NoRename,
            RenamePublic = !safeMode,
            UnreadableNames = !safeMode,
            EncryptStrings = !parsed.NoStrings,
            ControlFlow = !parsed.NoControlFlow,
            AntiTamper = !parsed.NoAntiTamper,
            AntiDebug = !parsed.NoAntiDebug,
            StripMetadata = !parsed.NoStripMetadata,
            Watermark = !parsed.NoWatermark,
            Decoys = !parsed.NoDecoys,
            MetadataPadding = !parsed.NoPadding,
            CopyInputDirectory = !parsed.NoCopy,
            ObfuscateRuntime = !parsed.NoRuntimeObfuscation,
            Customer = parsed.Customer ?? string.Empty,
            Seed = parsed.Seed,
            PfxPath = parsed.PfxPath,
            PfxPassword = parsed.PfxPassword,
            TimestampUrl = parsed.TimestampUrl,
            KeyDirectory = parsed.KeyDirectory
        };

        var pipeline = new ProtectionPipeline();
        ProtectionResult result = pipeline.Protect(options, message =>
        {
            if (!parsed.Json)
            {
                Console.WriteLine(message);
            }
        });

        if (parsed.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        }
        else
        {
            foreach (string warning in result.Warnings)
            {
                Console.WriteLine($"  ! {warning}");
            }

            foreach (string error in result.Errors)
            {
                Console.Error.WriteLine($"  x {error}");
            }

            if (result.Success)
            {
                Console.WriteLine();
                Console.WriteLine($"Готово. Запуск: {result.OutputLauncherPath}");
                Console.WriteLine($"Защищённая сборка: {result.OutputAssemblyPath}");
                Console.WriteLine($"BuildId: {result.BuildId}");
                if (!string.IsNullOrEmpty(result.RuntimeAssemblyPath))
                {
                    Console.WriteLine($"Runtime: {result.RuntimeAssemblyPath}");
                }

                if (!string.IsNullOrEmpty(result.ManifestPath))
                {
                    Console.WriteLine($"Манифест: {result.ManifestPath}");
                }
            }
        }

        return result.Success ? 0 : 1;
    }

    private static int PrintVersion()
    {
        Console.WriteLine("ADPopusk 2.0.0");
        return 0;
    }

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Неизвестная команда: {command}");
        PrintHelp();
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            ADPopusk — обфускатор и протектор .NET-сборок.

            Команды:
              analyze <file>                     Показать анализ сборки
              protect <file> [options]           Защитить сборку
              version                            Версия

            Опции protect:
              -o, --output <dir>                 Папка результата (по умолчанию <папка exe>/Protected)
              --customer <name>                  Метка покупателя (watermark)
              --safe                             Безопасный режим: не трогать public-символы, обычные имена
              --aggressive                       Совместимость: public и нечитаемые имена включены (по умолчанию)
              --no-decoys                        Не добавлять decoy-классы/ресурсы/проверки
              --no-padding                       Не добавлять random padding в конец файла
              --no-rename                        Не переименовывать символы
              --no-strings                       Не шифровать строки
              --no-cf                            Не применять control-flow обфускацию
              --no-tamper                        Отключить проверку целостности
              --no-antidebug                     Отключить anti-debug
              --no-strip                         Не чистить метаданные
              --no-watermark                     Не добавлять watermark-ресурс
              --no-copy                          Не копировать файлы приложения в папку результата
              --no-runtime-obfuscation           Не переименовывать символы runtime-модуля
              --pfx <file>                       PFX-сертификат для Authenticode
              --pfx-password <password>          Пароль PFX
              --timestamp <url>                  Сервер timestamp (например, http://timestamp.digicert.com)
              --key-dir <dir>                    Папка для приватного ключа целостности
              --seed <int>                       Seed для переименования
              --json                             Вывод в JSON

            Примеры:
              ADPopusk.Cli analyze .\MyApp.exe
              ADPopusk.Cli protect .\MyApp.exe -o .\Protected --customer "ACME"
              ADPopusk.Cli protect .\MyApp.exe -o .\Protected --safe
              ADPopusk.Cli protect .\MyApp.exe -o .\Protected --no-decoys --no-padding
            """);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed class ParsedArguments
    {
        public string? InputPath { get; set; }
        public string? OutputDirectory { get; set; }
        public string? Customer { get; set; }
        public string? PfxPath { get; set; }
        public string? PfxPassword { get; set; }
        public string? TimestampUrl { get; set; }
        public int? Seed { get; set; }
        public string? KeyDirectory { get; set; }
        public bool Aggressive { get; set; }
        public bool Safe { get; set; }
        public bool Json { get; set; }
        public bool NoDecoys { get; set; }
        public bool NoPadding { get; set; }
        public bool NoRename { get; set; }
        public bool NoStrings { get; set; }
        public bool NoControlFlow { get; set; }
        public bool NoAntiTamper { get; set; }
        public bool NoAntiDebug { get; set; }
        public bool NoStripMetadata { get; set; }
        public bool NoWatermark { get; set; }
        public bool NoCopy { get; set; }
        public bool NoRuntimeObfuscation { get; set; }
    }

    private static ParsedArguments ParseOptions(string[] args, bool allowOutput)
    {
        var parsed = new ParsedArguments();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "-o":
                case "--output":
                    if (!allowOutput)
                    {
                        throw new ArgumentException("Опция --output здесь не поддерживается.");
                    }

                    parsed.OutputDirectory = RequireValue(args, ref i, arg);
                    break;
                case "--customer":
                    parsed.Customer = RequireValue(args, ref i, arg);
                    break;
                case "--pfx":
                    parsed.PfxPath = RequireValue(args, ref i, arg);
                    break;
                case "--pfx-password":
                    parsed.PfxPassword = RequireValue(args, ref i, arg);
                    break;
                case "--timestamp":
                    parsed.TimestampUrl = RequireValue(args, ref i, arg);
                    break;
                case "--seed":
                    parsed.Seed = int.Parse(RequireValue(args, ref i, arg));
                    break;
                case "--aggressive":
                    parsed.Aggressive = true;
                    break;
                case "--safe":
                    parsed.Safe = true;
                    break;
                case "--no-decoys":
                    parsed.NoDecoys = true;
                    break;
                case "--no-padding":
                    parsed.NoPadding = true;
                    break;
                case "--key-dir":
                    parsed.KeyDirectory = RequireValue(args, ref i, arg);
                    break;
                case "--json":
                    parsed.Json = true;
                    break;
                case "--no-rename":
                    parsed.NoRename = true;
                    break;
                case "--no-strings":
                    parsed.NoStrings = true;
                    break;
                case "--no-cf":
                    parsed.NoControlFlow = true;
                    break;
                case "--no-tamper":
                    parsed.NoAntiTamper = true;
                    break;
                case "--no-antidebug":
                    parsed.NoAntiDebug = true;
                    break;
                case "--no-strip":
                    parsed.NoStripMetadata = true;
                    break;
                case "--no-watermark":
                    parsed.NoWatermark = true;
                    break;
                case "--no-copy":
                    parsed.NoCopy = true;
                    break;
                case "--no-runtime-obfuscation":
                    parsed.NoRuntimeObfuscation = true;
                    break;
                default:
                    if (arg.StartsWith("-", StringComparison.Ordinal))
                    {
                        throw new ArgumentException($"Неизвестная опция: {arg}");
                    }

                    if (parsed.InputPath == null)
                    {
                        parsed.InputPath = arg;
                    }
                    else
                    {
                        throw new ArgumentException($"Лишний аргумент: {arg}");
                    }

                    break;
            }
        }

        return parsed;
    }

    private static string RequireValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Для опции {option} нужно значение.");
        }

        index++;
        return args[index];
    }
}
