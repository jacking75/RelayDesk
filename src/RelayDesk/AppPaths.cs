using System.Runtime.InteropServices;

namespace RelayDesk;

// A Microsoft Store (MSIX) install would have its %LOCALAPPDATA%\RelayDesk writes silently redirected
// into the package, so the log path shown in error dialogs could not be opened from Explorer.
internal static class AppPaths
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFamilyName(ref uint length, char[]? name);

    static readonly string LocalAppData = Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData
    );
    static readonly string Standalone = Path.Combine(LocalAppData, "RelayDesk");

    // A Store install keeps its data in the package's LocalState folder: a real path that other tools can
    // open and that Windows removes with the app. The standalone EXE keeps the original folder.
    public static string DefaultWorkspace { get; } =
        PackageFamilyName() is { } family
            ? Path.Combine(LocalAppData, "Packages", family, "LocalState")
            : Standalone;

    static string? PackageFamilyName()
    {
        uint length = 0;
        // ERROR_INSUFFICIENT_BUFFER means a package identity exists; an unpackaged process gets 15700.
        if (GetCurrentPackageFamilyName(ref length, null) != 122)
            return null;
        var name = new char[length];
        return GetCurrentPackageFamilyName(ref length, name) == 0
            ? new string(name, 0, (int)length - 1)
            : null;
    }

    // On the first start of a Store install, bring over the device list the standalone EXE saved on this
    // PC. Saved passwords stay in Windows Credential Manager, which both builds read.
    public static void ImportStandaloneWorkspace()
    {
        if (DefaultWorkspace == Standalone)
            return;
        string target = Path.Combine(DefaultWorkspace, "workspace.json");
        string source = Path.Combine(Standalone, "workspace.json");
        try
        {
            if (File.Exists(target) || !File.Exists(source))
                return;
            Directory.CreateDirectory(DefaultWorkspace);
            File.Copy(source, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Errors.Record("이전 작업 공간 가져오기", error);
        }
    }
}
