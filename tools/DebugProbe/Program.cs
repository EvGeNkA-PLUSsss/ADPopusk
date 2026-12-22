using System.Runtime.InteropServices;
using System.Text;

namespace DebugProbe;

internal static class Program
{
    private const uint DEBUG_ONLY_THIS_PROCESS = 0x00000002;
    private const uint DBG_CONTINUE = 0x00010002;
    private const uint DBG_EXCEPTION_NOT_HANDLED = 0x80010001;

    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: DebugProbe <exe> [args...]");
            return 2;
        }

        Environment.SetEnvironmentVariable("ADPOPUSK_SILENT", "1");
        string commandLine = BuildCommandLine(args);

        var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        if (!CreateProcess(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, false, DEBUG_ONLY_THIS_PROCESS, IntPtr.Zero, null, ref startup, out PROCESS_INFORMATION process))
        {
            Console.Error.WriteLine("CreateProcess failed: " + Marshal.GetLastWin32Error());
            return 3;
        }

        int exitCode = -1;
        try
        {
            while (WaitForDebugEvent(out DEBUG_EVENT evt, 5000))
            {
                uint status = DBG_CONTINUE;
                if (evt.dwDebugEventCode == 1) // EXCEPTION_DEBUG_EVENT
                {
                    int exceptionCode = evt.Value;
                    if (exceptionCode != unchecked((int)0x80000003)) // not initial breakpoint
                    {
                        status = DBG_EXCEPTION_NOT_HANDLED;
                    }
                }
                else if (evt.dwDebugEventCode == 5) // EXIT_PROCESS_DEBUG_EVENT
                {
                    exitCode = evt.Value;
                }

                ContinueDebugEvent(evt.dwProcessId, evt.dwThreadId, status);

                if (evt.dwDebugEventCode == 5)
                {
                    break;
                }
            }
        }
        finally
        {
            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
        }

        Console.WriteLine("debuggee exit code: " + exitCode);
        return exitCode;
    }

    private static string BuildCommandLine(string[] args)
    {
        var builder = new StringBuilder();
        foreach (string arg in args)
        {
            if (builder.Length > 0) builder.Append(' ');
            builder.Append('"').Append(arg.Replace("\"", "\\\"")).Append('"');
        }

        return builder.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WaitForDebugEvent(out DEBUG_EVENT lpDebugEvent, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ContinueDebugEvent(int dwProcessId, int dwThreadId, uint dwContinueStatus);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 176)]
    private struct DEBUG_EVENT
    {
        [FieldOffset(0)]
        public uint dwDebugEventCode;

        [FieldOffset(4)]
        public int dwProcessId;

        [FieldOffset(8)]
        public int dwThreadId;

        // On x64 the union is 8-byte aligned, so EXCEPTION_RECORD.ExceptionCode and
        // EXIT_PROCESS_DEBUG_INFO.dwExitCode both start at offset 16.
        [FieldOffset(16)]
        public int Value;
    }
}
