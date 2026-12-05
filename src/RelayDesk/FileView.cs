using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace RelayDesk;

internal sealed class FileView : Panel
{
    readonly Device device;
    readonly SshAccess access;
    readonly TransferQueue queue;
    readonly Action<string> terminal;
    readonly TextBox pathBox = new() { Dock = DockStyle.Fill, PlaceholderText = "원격 폴더 경로" };
    readonly Label status = Ui.Label("미연결");
    readonly ListView list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        VirtualMode = true,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
    };
    readonly CheckBox follow = new() { Text = "폴더 연동", AutoSize = true };
    readonly Action<bool> setFollow;
    List<ISftpFile> rows = [];
    CancellationTokenSource? loading;
    readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 250 };
    string? refreshPath;
    public string? CurrentPath { get; private set; }
    public bool Loaded { get; private set; }
    public bool Loading => loading != null;

    public FileView(
        Device d,
        SshAccess access,
        TransferQueue queue,
        Action<string> terminal,
        Action<bool> setFollow
    )
    {
        device = d;
        this.access = access;
        this.queue = queue;
        this.terminal = terminal;
        this.setFollow = setFollow;
        refreshTimer.Tick += (_, _) =>
        {
            refreshTimer.Stop();
            if (loading == null && Visible && refreshPath != null && refreshPath == CurrentPath)
                Browse(refreshPath);
        };
        VisibleChanged += (_, _) => StartPendingRefresh();
        Dock = DockStyle.Fill;
        BackColor = Ui.Paper;
        var heading = Ui.Bar();
        heading.Controls.AddRange([Ui.Label("파일 탐색기", true), Ui.Label("SFTP"), status]);
        var nav = new Panel
        {
            Dock = DockStyle.Top,
            Height = 37,
            Padding = new Padding(6, 3, 6, 3),
        };
        var buttons = Ui.Bar(DockStyle.Right);
        buttons.Controls.AddRange([
            Ui.Button("이동", () => Browse(pathBox.Text)),
            Ui.Button("↑ 상위", () => Browse(RemotePath.Parent(CurrentPath ?? "/"))),
            Ui.Button("새로 고침", () => Browse(CurrentPath)),
        ]);
        nav.Controls.Add(pathBox);
        nav.Controls.Add(buttons);
        var bar = Ui.Bar(DockStyle.Bottom);
        bar.WrapContents = true;
        bar.Controls.AddRange([
            Ui.Button("↑ 업로드", ChooseUpload),
            Ui.Button("↓ 다운로드", Download),
        ]);
        if (d.Supports(ViewKind.Terminal))
            bar.Controls.AddRange([Ui.Button("여기서 터미널", () =>
                {
                    if (CurrentPath != null)
                        terminal(CurrentPath);
                }), follow]);
        list.Columns.Add("이름", 320);
        list.Columns.Add("종류", 80);
        list.Columns.Add("크기", 110);
        list.Columns.Add("수정 시각", 165);
        list.RetrieveVirtualItem += (_, e) =>
        {
            var f = rows[e.ItemIndex];
            e.Item = new ListViewItem([
                f.Name,
                f.IsDirectory ? "폴더"
                : f.IsSymbolicLink ? "링크"
                : "파일",
                f.IsDirectory ? "" : $"{f.Length:N0} B",
                f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
            ]);
        };
        list.DoubleClick += (_, _) => Open();
        list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                Open();
            }
        };
        pathBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Browse(pathBox.Text);
            }
        };
        follow.CheckedChanged += (_, _) => this.setFollow(follow.Checked);
        Controls.AddRange([list, bar, nav, heading]);
        AllowDrop = true;
        DragEnter += (_, e) =>
        {
            if (Loaded && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths)
                Upload(paths);
        };
    }

    public void SetFollow(bool value)
    {
        if (follow.Checked != value)
            follow.Checked = value;
    }

    public void Browse(string? target, bool restore = false)
    {
        refreshTimer.Stop();
        refreshPath = null;
        loading?.Cancel();
        var owner = new CancellationTokenSource();
        loading = owner;
        status.Text = "폴더 읽는 중";
        _ = LoadFolder(owner, target, restore);
    }

    public void ScheduleRefresh()
    {
        refreshPath = CurrentPath;
        StartPendingRefresh();
    }

    void StartPendingRefresh()
    {
        if (
            refreshPath != null
            && refreshPath == CurrentPath
            && loading == null
            && Visible
            && !Disposing
            && !IsDisposed
        )
            refreshTimer.Start();
    }

    async Task LoadFolder(CancellationTokenSource owner, string? target, bool restore)
    {
        var token = owner.Token;
        try
        {
            var result = await Task.Run(
                async () =>
                {
                    using var client = await access.Files(device, token);
                    string? missing = null;
                    if (!string.IsNullOrWhiteSpace(target))
                    {
                        if (restore && !await client.ExistsAsync(target, token))
                            missing = target;
                        else
                        {
                            try
                            {
                                await client.ChangeDirectoryAsync(target, token);
                            }
                            catch (SftpPathNotFoundException) when (restore)
                            {
                                missing = target;
                            }
                        }
                    }
                    var files = new List<ISftpFile>();
                    await foreach (
                        var f in client.ListDirectoryAsync(client.WorkingDirectory, token)
                    )
                        if (f.Name is not "." and not "..")
                            files.Add(f);
                    files.Sort(
                        (a, b) =>
                            a.IsDirectory != b.IsDirectory
                                ? b.IsDirectory.CompareTo(a.IsDirectory)
                                : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)
                    );
                    return (Path: client.WorkingDirectory, Files: files, Missing: missing);
                },
                token
            );
            if (loading != owner)
                return;
            list.VirtualListSize = 0;
            rows = result.Files;
            CurrentPath = result.Path;
            pathBox.Text = CurrentPath;
            list.VirtualListSize = rows.Count;
            list.Invalidate();
            Loaded = true;
            status.Text =
                result.Missing == null
                    ? $"{rows.Count:N0}개 항목"
                    : "저장한 폴더가 없어 홈 폴더를 열었다.";
        }
        catch (Exception ex)
        {
            if (loading == owner && !token.IsCancellationRequested)
                status.Text = Errors.Status("폴더 탐색 실패", ex);
        }
        finally
        {
            if (loading == owner)
            {
                loading = null;
                if (refreshPath != CurrentPath)
                    refreshPath = null;
                StartPendingRefresh();
            }
            owner.Dispose();
        }
    }

    void Open()
    {
        if (list.SelectedIndices.Count == 0)
            return;
        var file = rows[list.SelectedIndices[0]];
        if (file.IsDirectory)
            Browse(file.FullName);
        else
            Download();
    }

    void ChooseUpload()
    {
        if (!Loaded)
            return;
        using var dlg = new OpenFileDialog { Title = "업로드할 파일 선택", Multiselect = true };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            Upload(dlg.FileNames);
    }

    void Upload(IEnumerable<string> paths)
    {
        if (CurrentPath == null)
            return;
        foreach (string local in paths.Where(File.Exists))
            queue.Add(
                device,
                true,
                local,
                RemotePath.Combine(CurrentPath, Path.GetFileName(local))
            );
    }

    void Download()
    {
        if (list.SelectedIndices.Count == 0)
            return;
        var item = rows[list.SelectedIndices[0]];
        if (item.IsDirectory)
            return;
        var safe = string.Concat(
            item.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)
        );
        using var dlg = new SaveFileDialog
        {
            Title = "다운로드할 위치 선택",
            FileName = safe,
            OverwritePrompt = false,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            queue.Add(device, false, dlg.FileName, item.FullName);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refreshPath = null;
            refreshTimer.Dispose();
            loading?.Cancel();
            loading = null;
        }
        base.Dispose(disposing);
    }
}
