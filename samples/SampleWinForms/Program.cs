namespace SampleWinForms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var form = new MainForm();
        if (args.Contains("--selftest", StringComparer.Ordinal))
        {
            return form.RunSelfTest() ? 0 : 1;
        }

        Application.Run(form);
        return 0;
    }
}
