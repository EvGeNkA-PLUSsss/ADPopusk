using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ADPopusk.Core.Analysis;
using ADPopusk.Core.Models;
using ADPopusk.Core.Protection;
using Microsoft.Win32;

namespace ADPopusk.Gui;

public partial class MainWindow : Window
{
    private readonly ProtectionPipeline _pipeline = new();
    private AnalysisReport? _analysis;
    private ProtectionResult? _lastResult;
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private bool _settingPath;
    private string? _lastAutoOutput;
    private int _logLines;

    public MainWindow()
    {
        InitializeComponent();
        FilePathBox.KeyDown += FilePathBox_KeyDown;
        LogBox.Text = string.Empty;
    }

    private async void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выбери .NET-приложение",
            Filter = "Приложения и библиотеки (*.exe;*.dll)|*.exe;*.dll|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            await SelectFileAsync(dialog.FileName);
        }
    }

    private async void FilePathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SelectFileAsync(FilePathBox.Text.Trim());
        }
    }

    private void FilePathBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_settingPath || _isBusy)
        {
            return;
        }

        string current = SafeFullPath(FilePathBox.Text.Trim());
        if (_analysis != null &&
            !string.Equals(_analysis.RequestedPath, current, StringComparison.OrdinalIgnoreCase))
        {
            _analysis = null;
            _lastResult = null;
            ResultCard.Visibility = Visibility.Collapsed;
            OpenFolderButton.IsEnabled = false;
            FileSummaryText.Text = "Путь изменён. Нажми Enter или выбери файл заново.";
            StatusText.Text = "Нажми Enter, чтобы проанализировать файл.";
        }

        ProtectButton.IsEnabled = !_isBusy && !string.IsNullOrWhiteSpace(FilePathBox.Text);
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Выбери папку результата"
            };

            if (dialog.ShowDialog(this) == true)
            {
                OutputPathBox.Text = dialog.FolderName;
                _lastAutoOutput = null;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Не удалось открыть выбор папки: {ex.Message}";
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (_isBusy || e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        string file = files[0];
        string extension = Path.GetExtension(file);
        if (!string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Перетащи .exe или .dll.";
            return;
        }

        await SelectFileAsync(file);
    }

    private async Task SelectFileAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            StatusText.Text = "Укажи путь к файлу.";
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Некорректный путь: {ex.Message}";
            return;
        }

        if (!File.Exists(fullPath))
        {
            StatusText.Text = "Файл не найден.";
            return;
        }

        _settingPath = true;
        FilePathBox.Text = fullPath;
        _settingPath = false;
        _analysis = null;
        _lastResult = null;
        ResultCard.Visibility = Visibility.Collapsed;
        OpenFolderButton.IsEnabled = false;

        string defaultOutput = Path.Combine(Path.GetDirectoryName(fullPath) ?? string.Empty, "Protected");
        if (string.IsNullOrWhiteSpace(OutputPathBox.Text) ||
            string.Equals(OutputPathBox.Text, _lastAutoOutput, StringComparison.OrdinalIgnoreCase))
        {
            OutputPathBox.Text = defaultOutput;
            _lastAutoOutput = defaultOutput;
        }

        await AnalyzeAsync(fullPath);
    }

    private async Task<bool> AnalyzeAsync(string path)
    {
        if (_isBusy)
        {
            return false;
        }

        string fullPath = SafeFullPath(path);
        if (!File.Exists(fullPath))
        {
            StatusText.Text = "Файл не найден.";
            return false;
        }

        StatusText.Text = "Анализ сборки...";
        AnalysisSummaryText.Text = "Анализ...";
        ProtectButton.IsEnabled = false;
        WarningsPanel.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Collapsed;

        try
        {
            AnalysisReport report = await Task.Run(() => AssemblyAnalyzer.Analyze(fullPath));
            if (!string.Equals(SafeFullPath(FilePathBox.Text.Trim()), fullPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _analysis = report;
            UpdateAnalysis(report);
            return report.Supported;
        }
        catch (Exception ex)
        {
            _analysis = null;
            AnalysisSummaryText.Text = $"Ошибка анализа: {ex.Message}";
            AnalysisSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(255, 138, 138));
            ErrorsList.ItemsSource = new[] { ex.Message };
            ErrorPanel.Visibility = Visibility.Visible;
            ProtectButton.IsEnabled = false;
            StatusText.Text = "Ошибка анализа.";
            return false;
        }
    }

    private void UpdateAnalysis(AnalysisReport report)
    {
        if (!report.IsManagedAssembly)
        {
            AnalysisSummaryText.Text = "Файл не является управляемой .NET-сборкой.";
            AnalysisSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(255, 138, 138));
            TypeCountText.Text = MethodCountText.Text = FieldCountText.Text = StringCountText.Text = "—";
            FileSummaryText.Text = $"{report.FileName} · {FormatSize(report.FileSize)}";
            WarningsPanel.Visibility = Visibility.Collapsed;
            ErrorsList.ItemsSource = report.Errors.Count > 0
                ? report.Errors
                : new[] { "Поддерживаются обычные .NET .exe/.dll. Single-file, NativeAOT и смешанные C++/CLI сборки не поддерживаются." };
            ErrorPanel.Visibility = Visibility.Visible;
            ProtectButton.IsEnabled = false;
            StatusText.Text = "Сборка не поддерживается.";
            return;
        }

        AnalysisSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(195, 204, 224));
        AnalysisSummaryText.Text = report.Summary;
        TypeCountText.Text = report.TypeCount.ToString();
        MethodCountText.Text = report.MethodCount.ToString();
        FieldCountText.Text = report.FieldCount.ToString();
        StringCountText.Text = report.StringLiteralCount.ToString();

        string size = FormatSize(report.FileSize);
        FileSummaryText.Text = report.IsAppHost
            ? $"Apphost: {Path.GetFileName(report.RequestedPath)} → защищается {report.FileName} · {size} · SHA-256 {ShortHash(report.Sha256)}"
            : $"{report.FileName} · {size} · SHA-256 {ShortHash(report.Sha256)}";

        WarningsList.ItemsSource = report.Warnings;
        WarningsPanel.Visibility = report.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        ErrorsList.ItemsSource = report.Errors;
        ErrorPanel.Visibility = report.Errors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        ProtectButton.IsEnabled = report.Supported && !_isBusy;
        StatusText.Text = report.Supported
            ? "Готово к защите. Проверь настройки и нажми «Защитить сборку»."
            : "Сборка не поддерживается.";
    }

    private async void ProtectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        string input = FilePathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(input))
        {
            StatusText.Text = "Сначала выбери .exe или .dll.";
            return;
        }

        if (_analysis == null ||
            !string.Equals(_analysis.RequestedPath, SafeFullPath(input), StringComparison.OrdinalIgnoreCase))
        {
            bool ok = await AnalyzeAsync(input);
            if (!ok)
            {
                return;
            }
        }

        if (_analysis == null || !_analysis.Supported)
        {
            StatusText.Text = "Сборка не поддерживается.";
            return;
        }

        if (string.IsNullOrWhiteSpace(OutputPathBox.Text))
        {
            OutputPathBox.Text = Path.Combine(Path.GetDirectoryName(input) ?? string.Empty, "Protected");
        }

        ProtectionOptions options = BuildOptions();
        if (string.Equals(
                Path.GetFullPath(options.OutputDirectory).TrimEnd(Path.DirectorySeparatorChar),
                (Path.GetDirectoryName(Path.GetFullPath(options.InputPath)) ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Папка результата должна отличаться от папки исходного приложения.";
            return;
        }

        _lastResult = null;
        ResultCard.Visibility = Visibility.Collapsed;
        ClearLog();
        AppendLog("ADPopusk запущен.");
        AppendLog($"Файл: {options.InputPath}");
        AppendLog($"Папка результата: {options.OutputDirectory}");
        AppendLog("");

        _cts = new CancellationTokenSource();
        SetBusy(true);
        StatusText.Text = "Защита сборки...";

        try
        {
            IProgress<string> progress = new Progress<string>(AppendLog);
            ProtectionResult result = await Task.Run(
                () => _pipeline.Protect(options, progress.Report, _cts.Token));
            _lastResult = result;

            foreach (string warning in result.Warnings)
            {
                AppendLog("! " + warning);
            }

            foreach (string error in result.Errors)
            {
                AppendLog("x " + error);
            }

            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            AppendLog("Операция отменена.");
            StatusText.Text = "Операция отменена.";
            ResultCard.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AppendLog($"Критическая ошибка: {ex.GetType().Name}: {ex.Message}");
            StatusText.Text = "Критическая ошибка. Подробности в журнале.";
            ShowFailure(ex.Message);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private ProtectionOptions BuildOptions()
    {
        bool safeMode = SafeModeCheck.IsChecked == true;
        return new ProtectionOptions
        {
            InputPath = FilePathBox.Text.Trim(),
            OutputDirectory = OutputPathBox.Text.Trim(),
            RenameSymbols = RenameCheck.IsChecked == true,
            RenamePublic = !safeMode,
            UnreadableNames = !safeMode,
            EncryptStrings = StringsCheck.IsChecked == true,
            ControlFlow = ControlFlowCheck.IsChecked == true,
            AntiTamper = TamperCheck.IsChecked == true,
            AntiDebug = AntiDebugCheck.IsChecked == true,
            StripMetadata = StripCheck.IsChecked == true,
            Watermark = WatermarkCheck.IsChecked == true,
            Decoys = DecoysCheck.IsChecked == true,
            MetadataPadding = PaddingCheck.IsChecked == true,
            ObfuscateRuntime = true,
            CopyInputDirectory = true,
            Customer = CustomerBox.Text.Trim(),
            PfxPath = string.IsNullOrWhiteSpace(PfxBox.Text) ? null : PfxBox.Text.Trim(),
            PfxPassword = PfxPasswordBox.Password,
            TimestampUrl = string.IsNullOrWhiteSpace(TimestampBox.Text) ? null : TimestampBox.Text.Trim()
        };
    }

    private void ShowResult(ProtectionResult result)
    {
        ResultCard.Visibility = Visibility.Visible;
        ResultTitle.Foreground = result.Success
            ? new SolidColorBrush(Color.FromRgb(74, 222, 128))
            : new SolidColorBrush(Color.FromRgb(255, 138, 138));
        ResultTitle.Text = result.Success ? "Сборка защищена" : "Защита не выполнена";

        if (result.Success)
        {
            ResultSubtitle.Text = string.IsNullOrWhiteSpace(result.Customer)
                ? "Готово. Можно запускать защищённую версию."
                : $"Готово. Метка покупателя: {result.Customer}";

            ResultLauncherText.Text = $"Запуск: {result.OutputLauncherPath}";
            ResultBuildIdText.Text = $"BuildId: {result.BuildId}";
            ResultHashText.Text = $"SHA-256: {result.Sha256After}";
            ResultStatsText.Text =
                $"Типов: {result.Stats.TypesRenamed}, namespace: {result.Stats.NamespacesRenamed}, методов: {result.Stats.MethodsRenamed}, " +
                $"строк: {result.Stats.StringsEncrypted}, flatten: {result.Stats.FlattenedMethods}, control-flow: {result.Stats.ControlFlowSites}, " +
                $"decoy: {result.Stats.DecoyTypes}/{result.Stats.DecoyResources}, padding: {result.Stats.PaddingBytes} Б. " +
                $"Целостность: {result.IntegrityMode}. Runtime: {result.RuntimeAssemblyName}. " +
                (result.DepsJsonPatched ? "deps.json обновлён." : "deps.json не требовался.");

            OpenFolderButton.IsEnabled = Directory.Exists(result.OutputDirectory);
            StatusText.Text = "Готово. Защищённая сборка лежит в папке результата.";
        }
        else
        {
            string message = result.Errors.Count > 0 ? string.Join(" ", result.Errors) : "Неизвестная ошибка.";
            ResultSubtitle.Text = message;
            ResultLauncherText.Text = string.Empty;
            ResultBuildIdText.Text = string.Empty;
            ResultHashText.Text = string.Empty;
            ResultStatsText.Text = string.Empty;
            OpenFolderButton.IsEnabled = Directory.Exists(result.OutputDirectory);
            StatusText.Text = "Защита не выполнена. Смотри журнал.";
        }
    }

    private void ShowFailure(string message)
    {
        ResultCard.Visibility = Visibility.Visible;
        ResultTitle.Foreground = new SolidColorBrush(Color.FromRgb(255, 138, 138));
        ResultTitle.Text = "Защита не выполнена";
        ResultSubtitle.Text = message;
        ResultLauncherText.Text = string.Empty;
        ResultBuildIdText.Text = string.Empty;
        ResultHashText.Text = string.Empty;
        ResultStatsText.Text = string.Empty;
        OpenFolderButton.IsEnabled = false;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null && !_cts.IsCancellationRequested)
        {
            _cts.Cancel();
            CancelButton.IsEnabled = false;
            StatusText.Text = "Останавливаю...";
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string? directory = _lastResult?.OutputDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            string output = OutputPathBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(output))
            {
                directory = output;
            }
        }

        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            StatusText.Text = "Папка результата ещё не создана.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{directory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Не удалось открыть папку: {ex.Message}";
        }
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
        CancelButton.IsEnabled = busy;
        FilePathBox.IsEnabled = !busy;
        ProtectButton.IsEnabled = !busy && _analysis?.Supported == true;
        if (busy)
        {
            OpenFolderButton.IsEnabled = false;
        }
        else
        {
            OpenFolderButton.IsEnabled = _lastResult != null && Directory.Exists(_lastResult.OutputDirectory);
        }
    }

    private void ClearLog()
    {
        LogBox.Clear();
        _logLines = 0;
        LogCounterText.Text = string.Empty;
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(message));
            return;
        }

        if (_logLines > 0)
        {
            LogBox.AppendText(Environment.NewLine);
        }

        LogBox.AppendText(message);
        _logLines++;
        LogCounterText.Text = _logLines + " строк";
        LogBox.ScrollToEnd();
    }

    private static string SafeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} Б";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.0} КБ";
        }

        return $"{bytes / (1024.0 * 1024.0):0.00} МБ";
    }

    private static string ShortHash(string hash)
    {
        return string.IsNullOrEmpty(hash) || hash.Length <= 16 ? hash : hash.Substring(0, 16) + "…";
    }
}
