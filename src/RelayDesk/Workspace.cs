using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelayDesk;

internal enum ViewKind
{
    Desktop,
    Terminal,
    Files,
}

internal enum ShellKind
{
    Posix,
    PowerShell,
    WindowsDefault,
}

internal sealed record Device
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public bool SshOnly { get; init; }

    [JsonPropertyName("Mac"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyProfile
    {
        get => null;
        init
        {
            if (value is true)
                SshOnly = true;
        }
    }
    public ShellKind? Shell { get; init; }
    public int? RdpPort { get; init; } = 3389;
    public int? SshPort { get; init; } = 22;
    public bool EnableTerminal { get; init; } = true;
    public bool EnableFiles { get; init; } = true;
    public string SshUser { get; init; } = "";
    public string RdpUser { get; init; } = "";
    public string KeyPath { get; init; } = "";
    public bool AutoSize { get; set; } = true;
    public bool QuickReturn { get; set; }
    public bool ReleaseHidden { get; set; }
    public int KeepAwakeMinutes { get; set; } // 0 = off
    public string? HostKey { get; set; }

    [JsonIgnore]
    public ViewKind DefaultView =>
        Supports(ViewKind.Desktop) ? ViewKind.Desktop
        : Supports(ViewKind.Terminal) ? ViewKind.Terminal
        : ViewKind.Files;

    [JsonIgnore]
    public ShellKind EffectiveShell =>
        Shell ?? (SshOnly ? ShellKind.Posix : ShellKind.WindowsDefault);

    public bool Supports(ViewKind view) =>
        view switch
        {
            ViewKind.Desktop => !SshOnly && RdpPort.HasValue,
            ViewKind.Terminal => SshPort.HasValue && EnableTerminal,
            ViewKind.Files => SshPort.HasValue && EnableFiles,
            _ => false,
        };

    public string Credential(string service)
    {
        string endpoint = string.Join(
            "\n",
            Address.ToUpperInvariant(),
            service == "ssh" ? SshPort : RdpPort,
            service == "ssh" ? SshUser : RdpUser,
            service == "ssh" ? KeyPath : ""
        );
        string key = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(endpoint)
            )
        );
        return $"RelayDesk/{Id:N}/{service}/{key}";
    }
}

internal sealed record Location(
    Guid DeviceId,
    ViewKind Tab,
    string? Path = null,
    bool Follow = true,
    string? ShellPath = null
);

internal sealed record WorkSet(string Name, Guid? Selected, List<Location> Views);

internal sealed record CommandEntry(Guid DeviceId, string Command, bool Favorite = false);

internal sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

internal sealed class Workspace
{
    public int Version { get; set; } = 1;
    public WindowPlacement? Window { get; set; }
    public List<Device> Devices { get; set; } = [];
    public List<WorkSet> Sets { get; set; } = [];
    public List<CommandEntry> History { get; set; } = [];
    public Guid? Selected { get; set; }

    public void Remove(Guid id)
    {
        Devices.RemoveAll(d => d.Id == id);
        History.RemoveAll(c => c.DeviceId == id);
        for (int i = 0; i < Sets.Count; i++)
        {
            var set = Sets[i];
            set.Views.RemoveAll(v => v.DeviceId == id);
            if (set.Selected == id)
                Sets[i] = set with { Selected = set.Views.FirstOrDefault()?.DeviceId };
        }
        if (Selected == id)
            Selected = Devices.FirstOrDefault()?.Id;
    }

    public void Replace(Device original, Device next)
    {
        Devices[Devices.IndexOf(original)] = next;
        foreach (var set in Sets)
        {
            int index = set.Views.FindIndex(v => v.DeviceId == next.Id);
            if (index < 0)
                continue;
            var v = set.Views[index];
            set.Views[index] = v with
            {
                Tab = next.Supports(v.Tab) ? v.Tab : next.DefaultView,
                Path = next.Supports(ViewKind.Files) ? v.Path : null,
                ShellPath = next.Supports(ViewKind.Terminal) ? v.ShellPath : null,
            };
        }
    }

    public void Remember(Guid id, string command, bool favorite)
    {
        command = command.Trim();
        if (command.Length is 0 or > 4096)
            return;
        int existing = History.FindIndex(x => x.DeviceId == id && x.Command == command);
        if (existing >= 0)
            History.RemoveAt(existing);
        History.Insert(0, new(id, command, favorite));
        foreach (
            var stale in History
                .Where(x => x.DeviceId == id)
                .OrderByDescending(x => x.Favorite)
                .Skip(500)
                .ToArray()
        )
            History.Remove(stale);
    }
}

internal sealed class WorkspaceStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private string FileName => Path.Combine(directory, "workspace.json");

    public Workspace Load()
    {
        if (!File.Exists(FileName))
            return new();
        using var input = File.OpenRead(FileName);
        var state = JsonSerializer.Deserialize<Workspace>(input, Json)
            ?? throw new InvalidDataException("작업 공간을 읽을 수 없다.");
        if (state.Version != 1)
            throw new InvalidDataException($"지원하지 않는 작업 공간 버전 {state.Version}");
        if (
            state.Devices is null
            || state.History is null
            || state.Sets is null
            || state.Devices.Any(d =>
                d is null
                || d.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(d.Name)
                || string.IsNullOrWhiteSpace(d.Address)
            )
            || state.Devices.DistinctBy(d => d.Id).Count() != state.Devices.Count
            || state.Sets.Any(s => s?.Views == null)
            || state.History.Any(h => h?.Command == null)
        )
            throw new InvalidDataException("작업 공간에 올바르지 않은 항목이 있다.");
        return state;
    }

    public void Save(Workspace state)
    {
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            using (
                var output = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                JsonSerializer.Serialize(output, state, Json);
                output.Flush(true);
            }
            File.Move(temp, FileName, true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Errors.Install();
        ApplicationConfiguration.Initialize();
        if (args is ["--agent-session", var options])
        {
            try
            {
                using var window = RdpAgentWindow.Open(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(options)));
                Application.Run(window);
            }
            catch (Exception error)
            {
                Errors.Record("AI RDP 세션", error);
                Environment.ExitCode = 1;
            }
            return;
        }
        try
        {
            string directory = args is ["--workspace", var path]
                ? Path.GetFullPath(path)
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RelayDesk"
                );
            string canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
                .ToUpperInvariant();
            string key = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(canonical)
                )
            );
            using var single = new Mutex(
                true,
                @"Local\RelayDesk-"
                    + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value
                    + "-"
                    + key,
                out bool owner
            );
            if (!owner)
            {
                MessageBox.Show("이 작업 공간이 이미 열려 있다.", "RelayDesk");
                return;
            }
            var store = new WorkspaceStore(directory);
            Errors.LogDirectory = Path.Combine(directory, "logs");
            Application.Run(new MainWindow(store, store.Load()));
        }
        catch (Exception ex)
        {
            Errors.Show(null, "작업 공간 열기 실패", ex);
        }
    }
}
