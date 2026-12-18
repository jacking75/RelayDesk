using System.Runtime.InteropServices;

namespace RelayDesk;

internal sealed class MainWindow : Form, IMessageFilter
{
    readonly WorkspaceStore store;
    readonly Workspace state;
    readonly SshAccess access;
    readonly TransferQueue transfers;
    readonly Panel sidebar = new()
    {
        Dock = DockStyle.Left,
        Width = 220,
        BackColor = Ui.Pine,
        Padding = new Padding(9),
    };
    readonly Panel body = new() { Dock = DockStyle.Fill },
        work = new() { Dock = DockStyle.Fill, BackColor = Ui.Paper };
    readonly FlowLayoutPanel top = Ui.Bar(),
        strip = Ui.Bar(),
        sideTabs = Ui.Bar();
    readonly FlowLayoutPanel devices = new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        BackColor = Ui.Pine,
    };
    readonly Panel transferBox = new() { Dock = DockStyle.Fill, Visible = false };
    readonly ListView transferList = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        HeaderStyle = ColumnHeaderStyle.None,
        VirtualMode = true,
        FullRowSelect = true,
        MultiSelect = false,
        BackColor = Ui.Pine,
        ForeColor = Color.White,
        BorderStyle = BorderStyle.None,
    };
    readonly Label transferDetail = new()
    {
        Dock = DockStyle.Bottom,
        Height = 72,
        ForeColor = Ui.Mint,
        AutoEllipsis = true,
    };
    readonly Label sessionStatus = Ui.Label("");
    readonly Button leaveFocus;
    readonly Button transferTab,
        deviceTab;
    readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 450 };
    readonly Dictionary<Guid, Location> locations = [];
    readonly Dictionary<Guid, DesktopView> desktops = [];
    readonly Dictionary<Guid, TerminalView> terminals = [];
    readonly Dictionary<Guid, FileView> files = [];
    readonly Dictionary<Guid, DeviceButton> deviceRows = [];
    readonly HashSet<Guid> restoringPaths = [];
    readonly HashSet<Guid> restoringShell = [];
    Device? selected;
    Transfer? selectedTransfer;
    ViewKind tab;
    bool focus,
        sideBefore,
        closing,
        closed;
    FormWindowState beforeFocus;
    Rectangle normalBounds;

    record Choice(string Name, Action Run);

    public MainWindow(WorkspaceStore store, Workspace state)
    {
        this.store = store;
        this.state = state;
        access = new(this);
        transfers = new(this, access);
        Text = "RelayDesk";
        Icon = new Icon(typeof(MainWindow), "Assets.RelayDesk.ico");
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1200, 740);
        MinimumSize = new Size(780, 480);
        if (state.Window is { } w)
        {
            var saved = new Rectangle(w.X, w.Y, w.Width, w.Height);
            // 저장 당시 모니터가 빠져 창이 화면 밖에 놓이면 기본 위치를 쓴다.
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = saved;
                if (w.Maximized)
                    WindowState = FormWindowState.Maximized;
            }
        }
        BackColor = Ui.Paper;
        var brand = Ui.Label("◈  RelayDesk", true);
        brand.ForeColor = Ui.Accent;
        var search = Ui.Button("빠른 검색   Ctrl K", Search);
        leaveFocus = Ui.Button("집중 보기 종료  Esc", () => FocusMode(false));
        leaveFocus.Visible = false;
        leaveFocus.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        work.Controls.Add(leaveFocus);
        work.Resize += (_, _) =>
        {
            leaveFocus.Location = new Point(work.Width - leaveFocus.Width - 12, 8);
            LayoutFiles();
        };
        var caption = Ui.Label("개인 원격 작업 공간");
        top.Controls.AddRange([brand, caption, search]);
        void AlignSearch()
        {
            int spacer =
                top.ClientSize.Width
                - top.Padding.Horizontal
                - brand.Width
                - brand.Margin.Horizontal
                - caption.Width
                - caption.Margin.Horizontal
                - search.Width
                - 8;
            search.Margin = new Padding(Math.Max(2, spacer), 2, 2, 2);
        }
        top.SizeChanged += (_, _) => AlignSearch();
        Shown += (_, _) => AlignSearch();
        deviceTab = Ui.Button("장치", () => Side(false), true);
        transferTab = Ui.Button("전송  0", () => Side(true), true);
        sideTabs.BackColor = Ui.Dark;
        sideTabs.Controls.AddRange([deviceTab, transferTab]);
        transferList.Columns.Add("파일", 125);
        transferList.Columns.Add("상태", 66);
        transferList.RetrieveVirtualItem += (_, e) =>
        {
            if ((uint)e.ItemIndex >= (uint)transfers.Items.Count)
            {
                e.Item = new ListViewItem();
                return;
            }
            var t = transfers.Items[e.ItemIndex];
            e.Item = new ListViewItem([
                (t.Upload ? "↑ " : "↓ ") + Path.GetFileName(t.Local),
                t.StateText,
            ]);
        };
        transferList.SelectedIndexChanged += (_, _) =>
        {
            int index =
                transferList.SelectedIndices.Count == 0 ? -1 : transferList.SelectedIndices[0];
            selectedTransfer =
                (uint)index < (uint)transfers.Items.Count ? transfers.Items[index] : null;
            ShowTransfer();
        };
        var tb = Ui.Bar(DockStyle.Bottom);
        tb.BackColor = Ui.Pine;
        tb.Controls.AddRange([
            Ui.Button("취소", () => ChosenTransfer()?.Cancellation?.Cancel(), true),
            Ui.Button("재시도", Retry, true),
        ]);
        transferBox.Controls.AddRange([transferList, transferDetail, tb]);
        sidebar.Controls.AddRange([devices, transferBox, sideTabs]);
        body.Controls.AddRange([work, strip]);
        Controls.AddRange([body, sidebar, top]);
        transfers.ItemsChanged += () =>
        {
            var previous = selectedTransfer;
            transferTab.Text = $"전송  {transfers.Items.Count}";
            transferList.VirtualListSize = transfers.Items.Count;
            if (previous != null)
            {
                int index = transfers.Items.IndexOf(previous);
                transferList.SelectedIndices.Clear();
                if (index >= 0)
                    transferList.SelectedIndices.Add(index);
                selectedTransfer = index >= 0 ? previous : null;
                ShowTransfer();
            }
        };
        transfers.Updated += t =>
        {
            if (transferBox.Visible)
            {
                transferList.Invalidate();
                ShowTransfer();
            }
            if (
                t.State == TransferState.Complete
                && t.Upload
                && files.TryGetValue(t.Device.Id, out var f)
                && f.Visible
                && f.CurrentPath == RemotePath.Parent(t.Remote)
            )
                f.ScheduleRefresh();
        };
        saveTimer.Tick += (_, _) => Save();
        ResizeEnd += (_, _) => CurrentDesktop()?.FlushSize();
        Resize += (_, _) => CurrentDesktop()?.QueueSize();
        LocationChanged += (_, _) => CurrentDesktop()?.QueueSize();
        FormClosing += OnClosing;
        Application.AddMessageFilter(this);
        foreach (var d in state.Devices)
            locations[d.Id] = new(d.Id, d.DefaultView);
        Side(false);
        SelectDevice(
            state.Devices.FirstOrDefault(d => d.Id == state.Selected)
                ?? state.Devices.FirstOrDefault(),
            null,
            false,
            rebuildDevices: true
        );
    }

    void Side(bool showTransfers)
    {
        transferBox.Visible = showTransfers;
        devices.Visible = !showTransfers;
        deviceTab.BackColor = showTransfers ? Ui.Dark : Ui.Pine;
        transferTab.BackColor = showTransfers ? Ui.Pine : Ui.Dark;
        if (showTransfers)
            ShowTransfer();
    }

    Transfer? ChosenTransfer() => selectedTransfer;

    void ShowTransfer()
    {
        var t = ChosenTransfer();
        transferDetail.Text =
            t == null
                ? (transfers.Items.Count == 0 ? "최근 파일 전송이 없다." : "")
                : $"{t.Device.Name} · {(t.Upload ? "업로드" : "다운로드")} · {t.StateText}\n{t.Done:N0} / {t.Total:N0} B\n{t.Detail}";
    }

    void Retry()
    {
        var t = ChosenTransfer();
        if (
            t is { State: TransferState.Cancelled or TransferState.Failed }
            && state.Devices.Any(x => ReferenceEquals(x, t.Device))
        )
            transfers.Start(t);
    }

    void RefreshDevices()
    {
        devices.SuspendLayout();
        Ui.Clear(devices);
        deviceRows.Clear();
        void Heading(string text)
        {
            var l = Ui.Label(text, true);
            l.ForeColor = Ui.Mint;
            devices.Controls.Add(l);
        }
        Heading($"내 장치   {state.Devices.Count}");
        devices.Controls.Add(Ui.Button("＋ 장치 추가", () => Edit(null), true));
        foreach (var d in state.Devices)
        {
            var b = new DeviceButton(d, selected?.Id == d.Id, () => SelectDevice(d, null, true));
            b.Size = new Size(
                sidebar.ClientSize.Width - sidebar.Padding.Horizontal - 8,
                LogicalToDeviceUnits(52)
            );
            var menu = new ContextMenuStrip();
            menu.Items.Add("장치 편집", null, (_, _) => Edit(d));
            menu.Items.Add("장치 삭제", null, (_, _) => Delete(d));
            b.ContextMenuStrip = menu;
            b.Disposed += (_, _) => menu.Dispose();
            devices.Controls.Add(b);
            deviceRows[d.Id] = b;
            UpdateConnectionIndicator(d);
        }
        Heading("작업 도구");
        devices.Controls.AddRange([
            Ui.Button("▤  작업 세트", Sets, true),
            Ui.Button("＋  현재 세트 저장", SaveSet, true),
            Ui.Button("◷  명령 기록", History, true),
        ]);
        if (selected != null)
            devices.Controls.Add(Ui.Button("장치 편집", () => Edit(selected), true));
        devices.ResumeLayout();
    }

    void Edit(Device? old)
    {
        try
        {
            var next = Dialogs.Profile(this, state.Devices, old);
            if (next == null)
                return;
            if (old != null)
            {
                DropViews(old.Id);
                _ = transfers.CancelAll(old.Id);
                state.Replace(old, next);
            }
            else
                state.Devices.Add(next);
            if (!locations.TryGetValue(next.Id, out var l) || !next.Supports(l.Tab))
                locations[next.Id] = new(next.Id, next.DefaultView);
            Side(false);
            SelectDevice(next, null, false, rebuildDevices: true);
            if (Save() && old != null)
                foreach (string service in new[] { "ssh", "rdp" })
                    if (old.Credential(service) != next.Credential(service))
                        Vault.Delete(old.Credential(service));
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
        }
    }

    async void Delete(Device d)
    {
        if (!Ui.Confirm(this, $"‘{d.Name}’ 장치와 이 장치의 명령 기록을 삭제할까?"))
            return;
        try
        {
            await transfers.CancelAll(d.Id);
            DropViews(d.Id);
            state.Remove(d.Id);
            locations.Remove(d.Id);
            restoringPaths.Remove(d.Id);
            restoringShell.Remove(d.Id);
            SelectDevice(
                selected?.Id == d.Id ? state.Devices.FirstOrDefault() : selected,
                null,
                false,
                rebuildDevices: true
            );
            if (!Save())
                return;
            Vault.Delete(d.Credential("ssh"));
            Vault.Delete(d.Credential("rdp"));
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
        }
    }

    void DropViews(Guid id)
    {
        if (desktops.Remove(id, out var r))
            r.Dispose();
        if (terminals.Remove(id, out var t))
            t.Dispose();
        if (files.Remove(id, out var f))
            f.Dispose();
    }

    internal bool Trust(Device d, string fingerprint, string algorithm)
    {
        if (closing || IsDisposed || !state.Devices.Any(x => ReferenceEquals(x, d)))
            return false;
        if (d.HostKey == fingerprint)
            return true;
        var message =
            d.HostKey == null
                ? "처음 연결하는 SSH 호스트다."
                : "SSH 호스트 키가 변경됐다.\n기존 키  " + d.HostKey;
        if (
            !Ui.Confirm(
                this,
                $"{message}\n{d.Address}:{d.SshPort}  {algorithm}\n새 키  {fingerprint}\n확인한 지문을 신뢰하고 저장할까?"
            )
        )
            return false;
        string? previous = d.HostKey;
        d.HostKey = fingerprint;
        if (Save())
            return true;
        d.HostKey = previous;
        return false;
    }

    bool Save()
    {
        saveTimer.Stop();
        try
        {
            store.Save(state);
            return true;
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
            return false;
        }
    }

    void ScheduleSave()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    void CaptureLocation(Device d)
    {
        if (!locations.TryGetValue(d.Id, out var l))
            return;
        if (
            files.TryGetValue(d.Id, out var f)
            && f.CurrentPath != null
            && !restoringPaths.Contains(d.Id)
        )
            l = l with { Path = f.CurrentPath };
        if (
            terminals.TryGetValue(d.Id, out var t)
            && t.Cwd != null
            && !restoringShell.Contains(d.Id)
        )
            l = l with { ShellPath = t.Cwd };
        locations[d.Id] = l;
    }

    DesktopView? CurrentDesktop() =>
        selected != null && tab == ViewKind.Desktop
            ? desktops.GetValueOrDefault(selected.Id)
            : null;

    void SelectDevice(Device? d, ViewKind? target, bool activate, bool rebuildDevices = false)
    {
        var previous = selected;
        if (previous != null)
            CaptureLocation(previous);
        selected = d;
        state.Selected = d?.Id;
        if (d != null)
        {
            var location = locations[d.Id];
            tab = target ?? location.Tab;
            if (!d.Supports(tab))
                tab = d.DefaultView;
            locations[d.Id] = location with { Tab = tab };
        }
        if (
            previous is { ReleaseHidden: true }
            && (d?.Id != previous.Id || tab != ViewKind.Desktop)
            && desktops.GetValueOrDefault(previous.Id) is { Active: true } hidden
        )
            hidden.Disconnect();
        foreach (Control view in work.Controls)
            view.Hide();
        ClearEmpty();
        BuildStrip();
        if (rebuildDevices)
            RefreshDevices();
        else if (previous?.Id != d?.Id)
        {
            if (previous != null)
                deviceRows.GetValueOrDefault(previous.Id)?.SetSelected(false);
            if (d != null)
                deviceRows.GetValueOrDefault(d.Id)?.SetSelected(true);
        }
        if (d == null)
        {
            var center = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Tag = "empty",
                ColumnCount = 1,
                RowCount = 1,
            };
            center.ColumnStyles.Add(new(SizeType.Percent, 100));
            center.RowStyles.Add(new(SizeType.Percent, 100));
            var intro = new FlowLayoutPanel
            {
                Anchor = AnchorStyles.None,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
            };
            var title = Ui.Label("원격 작업 공간", true);
            title.Font = new Font(Font.FontFamily, 20, FontStyle.Bold);
            intro.Controls.AddRange([
                title,
                Ui.Label("Windows PC 또는 SSH 호스트를 등록해 작업을 시작한다."),
                Ui.Button("＋ 첫 장치 추가", () => Edit(null)),
            ]);
            center.Controls.Add(intro);
            work.Controls.Add(center);
            return;
        }
        Control viewControl;
        switch (tab)
        {
            case ViewKind.Desktop:
                if (!desktops.TryGetValue(d.Id, out var desktop))
                {
                    desktop = new(d, () => StatusChanged(d));
                    work.Controls.Add(desktop);
                    desktops.Add(d.Id, desktop);
                }
                viewControl = desktop;
                break;
            case ViewKind.Terminal:
                if (!terminals.TryGetValue(d.Id, out var terminal))
                {
                    terminal = new(
                        d,
                        access,
                        (c, fav) =>
                        {
                            state.Remember(
                                d.Id,
                                c,
                                fav
                                    || state.History.Any(x =>
                                        x.DeviceId == d.Id && x.Command == c && x.Favorite
                                    )
                            );
                            ScheduleSave();
                        },
                        History,
                        () => SelectDevice(d, ViewKind.Files, true),
                        () => StatusChanged(d)
                    );
                    terminal.FolderChanged += p => Follow(d, p);
                    terminals[d.Id] = terminal;
                    work.Controls.Add(terminal);
                }
                viewControl = terminal;
                break;
            default:
                var file = FilePanel(d);
                file.Dock = DockStyle.Fill;
                file.SetFollow(locations[d.Id].Follow);
                viewControl = file;
                break;
        }
        if (tab == ViewKind.Terminal)
            LayoutFiles();
        viewControl.Show();
        viewControl.BringToFront();
        if (activate)
        {
            if (tab == ViewKind.Desktop && CurrentDesktop() is { Active: false } r)
                r.Connect();
            if (tab == ViewKind.Terminal)
            {
                var term = terminals[d.Id];
                if (restoringShell.Remove(d.Id) && locations[d.Id].ShellPath is { } path)
                    term.OpenDirectory(path);
                else
                    term.Start();
            }
            if (tab == ViewKind.Files)
            {
                var f = files[d.Id];
                bool restore = restoringPaths.Remove(d.Id);
                if (
                    restore
                    || !f.Loaded && !f.Loading
                    || f.CurrentPath != locations[d.Id].Path && !f.Loading
                )
                    f.Browse(locations[d.Id].Path, restore);
            }
            ScheduleSave();
        }
        StatusChanged(d);
    }

    FileView FilePanel(Device d)
    {
        if (files.TryGetValue(d.Id, out var existing))
            return existing;
        var file = new FileView(
            d,
            access,
            transfers,
            p =>
            {
                SelectDevice(d, ViewKind.Terminal, false);
                terminals[d.Id].OpenDirectory(p);
            },
            follow =>
            {
                locations[d.Id] = locations[d.Id] with { Follow = follow };
                if (follow && terminals.GetValueOrDefault(d.Id)?.Cwd is { } path)
                    Follow(d, path);
            }
        );
        files[d.Id] = file;
        work.Controls.Add(file);
        return file;
    }

    void LayoutFiles()
    {
        if (
            selected is not { } d
            || !d.Supports(ViewKind.Files)
            || tab != ViewKind.Terminal
            || !terminals.TryGetValue(d.Id, out var terminal)
        )
            return;
        bool wide = work.Width >= LogicalToDeviceUnits(950);
        if (!wide)
        {
            if (files.TryGetValue(d.Id, out var narrow))
                narrow.Hide();
            return;
        }
        var file = FilePanel(d);
        file.Dock = DockStyle.Right;
        file.Width = work.Width * 40 / 100;
        file.SetFollow(locations[d.Id].Follow);
        file.Show();
        terminal.BringToFront();
    }

    void ClearEmpty()
    {
        foreach (
            var c in work.Controls.Cast<Control>().Where(c => Equals(c.Tag, "empty")).ToArray()
        )
            c.Dispose();
    }

    void Follow(Device d, string path)
    {
        if (!locations.TryGetValue(d.Id, out var l) || !l.Follow)
            return;
        locations[d.Id] = l with { Path = path, ShellPath = path };
        if (files.TryGetValue(d.Id, out var f) && f.Visible && f.Loaded && f.CurrentPath != path)
            f.Browse(path);
        else
            restoringPaths.Add(d.Id);
    }

    static string TabName(ViewKind t) =>
        t switch
        {
            ViewKind.Desktop => "원격 화면",
            ViewKind.Terminal => "SSH 터미널",
            _ => "파일",
        };

    void BuildStrip()
    {
        strip.Controls.Remove(sessionStatus);
        Ui.Clear(strip);
        strip.Controls.Add(Ui.Button("☰", () => sidebar.Visible = !sidebar.Visible));
        if (selected is not { } d)
            return;
        strip.Controls.Add(Ui.Label(d.Name, true));
        foreach (var v in Enum.GetValues<ViewKind>().Where(d.Supports))
        {
            var b = Ui.Button(TabName(v), () => SelectDevice(d, v, true));
            if (v == tab)
                b.BackColor = Ui.Mint;
            strip.Controls.Add(b);
        }
        strip.Controls.Add(sessionStatus);
        if (tab == ViewKind.Desktop)
        {
            strip.Controls.AddRange([
                Ui.Button("세션 설정", Options),
                Ui.Button("집중 보기", () => FocusMode(true)),
            ]);
            if (d.QuickReturn)
                strip.Controls.Add(Ui.Button("빠른 복귀", () => CurrentDesktop()?.Connect()));
        }
    }

    void StatusChanged(Device d)
    {
        if (closing || IsDisposed)
            return;
        if (selected?.Id == d.Id)
            sessionStatus.Text = CurrentDesktop() is { } view
                ? view.Status + (view.AgentId.HasValue ? " · AI 화면 공유 중" : "")
                : "";
        UpdateConnectionIndicator(d);
    }

    void UpdateConnectionIndicator(Device d)
    {
        deviceRows
            .GetValueOrDefault(d.Id)
            ?.SetConnected(
                desktops.GetValueOrDefault(d.Id)?.Connected == true
                    || terminals.GetValueOrDefault(d.Id)?.Connected == true
            );
    }

    void Options()
    {
        if (selected is not { } d || CurrentDesktop() is not { } r)
            return;
        using var dlg = new EntryDialog("RDP 세션 설정");
        var auto = dlg.Check("원격 해상도 자동 맞춤", d.AutoSize);
        var quick = dlg.Check("이 PC에서 빠른 복귀", d.QuickReturn);
        var idle = dlg.Check("다른 탭을 열면 연결 해제", d.ReleaseHidden);
        var awake = dlg.Check("원격 자동 잠금 방지", d.KeepAwakeMinutes > 0);
        var minutes = dlg.Row(
            "마우스 이동 간격 (분)",
            new NumericUpDown
            {
                Minimum = 1,
                Maximum = 60,
                Value = d.KeepAwakeMinutes > 0 ? d.KeepAwakeMinutes : 5,
                Enabled = awake.Checked,
            }
        );
        awake.CheckedChanged += (_, _) => minutes.Enabled = awake.Checked;
        dlg.Row("세션", Ui.Label(r.Status));
        dlg.Row("화면 배치", Ui.Label("단일 모니터"));
        Action? after = null;
        void Button(string name, Action action)
        {
            dlg.Row("", Ui.Button(name, () =>
                {
                    after = action;
                    dlg.DialogResult = DialogResult.OK;
                }));
        }
        if (r.Connected)
        {
            Button("원격 PC 잠금", r.LockRemote);
            if (r.AgentId.HasValue)
                Button("AI 화면 공유 종료", () => r.StopAgent());
            else
                Button("AI 화면 확인 허용", () => r.StartObservation(Guid.NewGuid()));
        }
        if (r.Active)
            Button("연결 해제", () => r.Disconnect());
        Button(d.QuickReturn ? "빠른 복귀" : "재연결", r.Connect);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            d.AutoSize = auto.Checked;
            d.QuickReturn = quick.Checked;
            d.ReleaseHidden = idle.Checked;
            d.KeepAwakeMinutes = awake.Checked ? (int)minutes.Value : 0;
            r.OptionsChanged();
            Save();
            try
            {
                after?.Invoke();
            }
            catch (Exception ex)
            {
                Ui.Error(this, ex);
            }
        }
        BuildStrip();
        StatusChanged(d);
    }

    void Search()
    {
        var choices = new List<Choice>
        {
            new("＋ 장치 추가", () => Edit(null)),
            new("작업 세트", Sets),
            new("명령 기록", History),
            new("전송", () =>
            {
                sidebar.Show();
                Side(true);
            }),
        };
        foreach (var d in state.Devices)
        {
            foreach (var v in Enum.GetValues<ViewKind>().Where(d.Supports))
                choices.Add(
                    new($"{d.Name}  ·  {TabName(v)}   {d.Address}", () => SelectDevice(d, v, true))
                );
            if (locations[d.Id].Path is { } p && d.Supports(ViewKind.Files))
                choices.Add(new($"{d.Name}  ·  {p}", () => SelectDevice(d, ViewKind.Files, true)));
        }
        Dialogs.Pick(this, "빠른 검색", _ => choices, c => c.Name)?.Run();
    }

    void History()
    {
        var c = Dialogs.Pick(
            this,
            "SSH 명령 기록",
            all =>
                state
                    .History.Where(x =>
                        (all || x.DeviceId == selected?.Id)
                        && state.Devices.Any(d =>
                            d.Id == x.DeviceId && d.Supports(ViewKind.Terminal)
                        )
                    )
                    .OrderByDescending(x => x.Favorite),
            x =>
                $"{(x.Favorite ? "★ " : "")}{x.Command}   ·   {state.Devices.First(d => d.Id == x.DeviceId).Name}",
            true
        );
        if (c == null)
            return;
        var d = state.Devices.First(x => x.Id == c.DeviceId);
        SelectDevice(d, ViewKind.Terminal, false);
        terminals[d.Id].Edit(c.Command);
    }

    void SaveSet()
    {
        if (selected == null)
            return;
        var name = Dialogs.Input(this, "작업 세트 저장", "세트 이름", "개발 작업");
        if (name == null)
            return;
        int index = state.Sets.FindIndex(s =>
            s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
        );
        if (index >= 0 && !Ui.Confirm(this, "같은 이름의 작업 세트를 교체할까?"))
            return;
        foreach (var d in state.Devices)
            CaptureLocation(d);
        var set = new WorkSet(name, selected.Id, locations.Values.ToList());
        if (index >= 0)
            state.Sets[index] = set;
        else
            state.Sets.Add(set);
        Save();
    }

    void Sets()
    {
        if (state.Sets.Count == 0)
        {
            if (
                selected != null
                && Ui.Confirm(this, "저장된 작업 세트가 없다. 현재 구성을 저장할까?")
            )
                SaveSet();
            return;
        }
        var set = Dialogs.Pick(
            this,
            "작업 세트",
            _ => state.Sets,
            s => $"{s.Name}   ·   장치 {s.Views.Count}대"
        );
        if (set == null)
            return;
        foreach (var l in set.Views)
        {
            var d = state.Devices.FirstOrDefault(d => d.Id == l.DeviceId);
            if (d == null)
                continue;
            locations[d.Id] = l with { Tab = d.Supports(l.Tab) ? l.Tab : d.DefaultView };
            restoringPaths.Add(d.Id);
            restoringShell.Add(d.Id);
        }
        var dest = state.Devices.FirstOrDefault(d => d.Id == set.Selected)
            ?? state.Devices.FirstOrDefault(d => set.Views.Any(l => l.DeviceId == d.Id));
        if (dest != null)
            SelectDevice(dest, null, true);
    }

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    void FocusMode(bool enter)
    {
        if (focus == enter)
            return;
        focus = enter;
        if (enter)
        {
            sideBefore = sidebar.Visible;
            beforeFocus = WindowState;
            normalBounds = RestoreBounds;
            var bounds = Screen.FromControl(this).Bounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = bounds;
            top.Hide();
            sidebar.Hide();
            strip.Hide();
            RegisterHotKey(Handle, 81, 0, (uint)Keys.Escape);
        }
        else
        {
            UnregisterHotKey(Handle, 81);
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = normalBounds;
            WindowState = beforeFocus;
            top.Show();
            sidebar.Visible = sideBefore;
            strip.Show();
        }
        leaveFocus.Visible = enter;
        if (enter)
            leaveFocus.BringToFront();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        if (focus)
            UnregisterHotKey(Handle, 81);
        base.OnDeactivate(e);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (focus)
            RegisterHotKey(Handle, 81, 0, (uint)Keys.Escape);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == 81)
        {
            FocusMode(false);
            return;
        }
        base.WndProc(ref m);
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (Form.ActiveForm != this || m.Msg != 0x100)
            return false;
        if ((Keys)m.WParam == Keys.Escape && focus)
        {
            FocusMode(false);
            return true;
        }
        if ((Keys)m.WParam == Keys.K && ModifierKeys == Keys.Control)
        {
            if (focus)
                FocusMode(false);
            Search();
            return true;
        }
        return false;
    }

    async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (closed)
            return;
        if (closing)
        {
            e.Cancel = true;
            return;
        }
        if (
            transfers.Items.Any(t => t.Busy)
            && !Ui.Confirm(this, "진행 중인 전송을 취소하고 종료할까?")
        )
        {
            e.Cancel = true;
            return;
        }
        closing = true;
        var bounds = focus ? normalBounds
            : WindowState == FormWindowState.Normal ? Bounds
            : RestoreBounds;
        state.Window = new(
            bounds.X,
            bounds.Y,
            bounds.Width,
            bounds.Height,
            focus ? beforeFocus == FormWindowState.Maximized
                : WindowState == FormWindowState.Maximized
        );
        if (!Save())
        {
            closing = false;
            e.Cancel = true;
            return;
        }
        if (transfers.Items.Any(t => t.Busy))
        {
            e.Cancel = true;
            await transfers.CancelAll();
            closed = true;
            BeginInvoke(Close);
        }
        else
            closed = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.RemoveMessageFilter(this);
            saveTimer.Dispose();
            if (focus && IsHandleCreated)
                UnregisterHotKey(Handle, 81);
        }
        base.Dispose(disposing);
    }
}
