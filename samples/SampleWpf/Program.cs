using System.Windows;

namespace SampleWpf;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var application = new Application();
        if (args.Contains("--selftest", StringComparer.Ordinal))
        {
            var window = new TestWindow();
            bool ok = window.RunSelfTest();
            window.Close();
            return ok ? 0 : 1;
        }

        application.Run(new TestWindow());
        return 0;
    }
}
