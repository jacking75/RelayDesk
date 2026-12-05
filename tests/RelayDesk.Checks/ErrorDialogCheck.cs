using System.Runtime.InteropServices;
using RelayDesk;

internal static class ErrorDialogCheck
{
    delegate bool Visit(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool EnumThreadWindows(uint thread, Visit callback, IntPtr state);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public static bool Run(Form owner)
    {
        const string operation = "시험 작업 실패";
        uint thread = GetCurrentThreadId();
        var closer = Task.Run(async () =>
        {
            for (int i = 0; i < 200; i++)
            {
                bool found = false;
                EnumThreadWindows(
                    thread,
                    (dialog, _) =>
                    {
                        var title = new System.Text.StringBuilder(160);
                        GetWindowText(dialog, title, title.Capacity);
                        if (title.ToString() != "RelayDesk · " + operation)
                            return true;
                        found = PostMessage(dialog, 0x0010, 0, 0);
                        return false;
                    },
                    IntPtr.Zero
                );
                if (found)
                    return true;
                await Task.Delay(25);
            }
            return false;
        });
        try
        {
            throw new IOException("fixture-private-content");
        }
        catch (IOException ex)
        {
            Errors.Show(owner, operation, ex);
        }
        var log = File.ReadAllText(Path.Combine(Errors.LogDirectory, "errors.log"));
        return closer.GetAwaiter().GetResult()
            && log.Contains(operation)
            && log.Contains(nameof(IOException))
            && log.Contains(nameof(ErrorDialogCheck))
            && !log.Contains("fixture-private-content");
    }
}
