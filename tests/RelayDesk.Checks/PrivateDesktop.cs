using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static class PrivateDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Startup
    {
        public int Size;
        public string? Reserved,
            Desktop,
            Title;
        public int X,
            Y,
            Width,
            Height,
            CharsX,
            CharsY,
            Fill,
            Flags;
        public short Show,
            ReservedCount;
        public IntPtr ReservedData,
            Input,
            Output,
            Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo
    {
        public IntPtr Process,
            Thread;
        public int Id,
            ThreadId;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktop(
        string name,
        IntPtr device,
        IntPtr mode,
        int flags,
        uint access,
        IntPtr security
    );

    [DllImport("user32.dll")]
    static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(
        string application,
        StringBuilder args,
        IntPtr processSecurity,
        IntPtr threadSecurity,
        bool inheritHandles,
        uint flags,
        IntPtr environment,
        string? cwd,
        ref Startup startup,
        out ProcessInfo result
    );

    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int id);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr handle, uint timeout);

    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(IntPtr handle, out int code);

    public static int Run(string[] args)
    {
        string name = "RelayDeskChecks-" + Environment.ProcessId;
        IntPtr desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x1FF, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
            throw new Win32Exception();
        try
        {
            string exe = Environment.ProcessPath!;
            var arguments = new List<string> { exe };
            if (
                Path.GetFileNameWithoutExtension(exe)
                    .Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            )
                arguments.Add(typeof(PrivateDesktop).Assembly.Location);
            arguments.AddRange(args);
            // CommandLineToArgvW quoting for file paths. Embedded quotes aren't valid in these path arguments.
            static string Quote(string s) =>
                "\""
                + s.TrimEnd('\\')
                + new string('\\', 2 * (s.Length - s.TrimEnd('\\').Length))
                + "\"";
            var cmd = new StringBuilder(
                string.Join(" ", arguments.Select(Quote)) + " --private-desktop"
            );
            var startup = new Startup
            {
                Size = Marshal.SizeOf<Startup>(),
                Desktop = @"winsta0\" + name,
                Flags = 0x100,
                Input = GetStdHandle(-10),
                Output = GetStdHandle(-11),
                Error = GetStdHandle(-12),
            };
            if (
                !CreateProcess(
                    exe,
                    cmd,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    true,
                    0,
                    IntPtr.Zero,
                    null,
                    ref startup,
                    out var child
                )
            )
                throw new Win32Exception();
            CloseHandle(child.Thread);
            try
            {
                WaitForSingleObject(child.Process, uint.MaxValue);
                if (!GetExitCodeProcess(child.Process, out int code))
                    throw new Win32Exception();
                return code;
            }
            finally
            {
                CloseHandle(child.Process);
            }
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }
}
