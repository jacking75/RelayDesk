using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using RelayDesk;

internal static partial class Checks
{
    static int failures;

    [System.Runtime.InteropServices.DllImport(
        "user32.dll",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode
    )]
    static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr key, IntPtr flags);

    [STAThread]
    static int Main(string[] args)
    {
        // Keep real modal dialogs on a private desktop throughout unattended UI checks.
        if (args.LastOrDefault() != "--private-desktop")
            return PrivateDesktop.Run(args);
        args = args[..^1];
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            failures++;
            Application.ExitThread();
        };
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args is ["--store-screenshots", var python, var fixture, var output])
            return StoreScreenshots(python, fixture, output);
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RelayDesk-checks-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        Errors.LogDirectory = Path.Combine(directory, "logs");
        var store = new WorkspaceStore(directory);
        var state = new Workspace();
        var rdp = new Device
        {
            Name = "시험 Windows",
            Address = "127.0.0.1",
            SshUser = "fixture",
            RdpUser = "fixture",
        };
        state.Devices.Add(rdp);
        state.Selected = rdp.Id;
        using var form = new MainWindow(store, state);
        bool finished = false;
        form.Shown += async (_, _) =>
        {
            try
            {
                Check("startup has no native RDP host", !All(form).OfType<RdpHost>().Any());
                Check(
                    "device navigation is available",
                    All(form).OfType<Button>().Any(b => b.AccessibleName == rdp.Name && b.Visible)
                );
                using var demo = new RdpHost();
                form.Controls.Add(demo);
                demo.CreateControl();
                Check("system RDP COM instance is hosted on STA", demo.Instance != null);
                demo.Dispose();
                Click(form, "집중 보기");
                Check("focus view hides toolbar", form.FormBorderStyle == FormBorderStyle.None);
                Click(form, "집중 보기 종료  Esc");
                Check(
                    "focus exit restores normal frame",
                    form.FormBorderStyle == FormBorderStyle.Sizable
                );
                var before = All(form).OfType<DesktopView>().First().Height;
                Click(form, "전송  0");
                Check(
                    "transfer sidebar preserves RDP height",
                    All(form).OfType<DesktopView>().First().Height == before
                );
                Terminal();
                DisplayScaling();
                Persistence(directory);
                await RdpAgentChecks(form, rdp);
                await TestRdp(form);
                DialogFlows(form, state);
                Check(
                    "error message box and redacted diagnostic stack",
                    ErrorDialogCheck.Run(form)
                );
                if (
                    Environment.GetEnvironmentVariable("RELAYDESK_PUBLISHED_EXE") is
                    { Length: > 0 } exe
                )
                {
                    string profile = Path.Combine(directory, "release-smoke");
                    new WorkspaceStore(profile).Save(state);
                    var startup = new ProcessStartInfo(exe) { UseShellExecute = false };
                    startup.ArgumentList.Add("--workspace");
                    startup.ArgumentList.Add(profile);
                    using var product = Process.Start(startup)!;
                    try
                    {
                        await Until(
                            () =>
                            {
                                product.Refresh();
                                return !product.HasExited && product.MainWindowTitle == "RelayDesk";
                            },
                            "published app ready"
                        );
                        product.CloseMainWindow();
                        await product.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
                        Check(
                            "published executable opens and closes isolated workspace",
                            product.ExitCode == 0
                                && new WorkspaceStore(profile).Load().Devices.Count
                                    == state.Devices.Count
                        );
                    }
                    finally
                    {
                        if (!product.HasExited)
                            product.Kill();
                    }
                }
                if (
                    Environment.GetEnvironmentVariable("RELAYDESK_PREVIEW") is
                    { Length: > 0 } preview
                )
                {
                    using var bitmap = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                    bitmap.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
                }
                if (args.Length >= 2)
                    await Loopback(
                        form,
                        state,
                        directory,
                        args[0],
                        args[1],
                        args.ElementAtOrDefault(2),
                        args.Contains("--transfers-only")
                    );
                finished = true;
                Console.WriteLine("PASS all selected checks");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                failures++;
            }
            finally
            {
                form.Close();
            }
        };
        try
        {
            Application.Run(form);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
        return failures == 0 && finished ? 0 : 1;
    }

    static void Check(string name, bool ok)
    {
        if (!ok)
            throw new InvalidOperationException("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }

    static IEnumerable<Control> All(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    static void Click(Control c, string text) =>
        All(c).OfType<Button>().First(b => b.Text == text && b.Visible).PerformClick();

    static async Task Until(Func<bool> condition, string name, int timeout = 15000)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.ElapsedMilliseconds > timeout)
                throw new TimeoutException(name);
            await Task.Delay(20);
        }
    }

    static void Terminal()
    {
        foreach (int cols in new[] { 120, 600 })
        {
            var scrolling = new TerminalBuffer(cols, 24);
            for (int i = 0; i < 5100; i++)
                scrolling.Feed("x\r\n");
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
                scrolling.Feed("y\r\n");
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            int cellSize = System.Runtime.CompilerServices.Unsafe.SizeOf<Cell>();
            Check(
                $"scrollback {cols} columns, cell={cellSize} bytes, 1000 lines allocated={allocated}",
                scrolling.HistoryCount == 5000 && allocated < 8192 && cellSize <= 24
            );
            Check(
                "discarded lines are recycled without overwriting older history",
                scrolling.View(5000)[0][0].Text == "x" && scrolling.View(1)[0][0].Text == "y"
            );
            scrolling.Resize(cols / 2, 5);
            scrolling.Feed("\x1b[3S");
            Check(
                "scrolling after resize uses the new row width",
                scrolling.View(0).All(row => row.Length == cols / 2)
            );
        }
        var t = new TerminalBuffer(20, 5);
        t.Feed("A한B");
        var line = t.View(0)[0];
        Check(
            "wide glyph occupies two cells",
            line[1].Text == "한" && line[2].WideTail && line[3].Text == "B"
        );
        t.Feed("\x1b[?1049h\x1b[31mX");
        Check(
            "alternate screen and SGR",
            t.View(0)[0][0].Text == "X" && t.View(0)[0][0].Fore != TerminalBuffer.DefaultFore
        );
        t.Feed("\x1b[?1049l");
        Check("primary screen restored", t.View(0)[0][0].Text == "A");
        string? command = null;
        t.CommandFinished += v => command = v;
        t.Feed("Password: private\r\n");
        Check("raw terminal input excluded from history", command == null);
        t.Feed("\x1b]633;E;git\\x20status\a\x1b]633;C\a");
        Check("unfinished commands excluded", command == null);
        t.Feed("\x1b]633;D;0\a");
        Check("confirmed shell command decoded", command == "git status");
        for (int i = 0; i < 6000; i++)
            t.Feed("x\r\n");
        Check("bounded scrollback", t.HistoryCount == 5000);
    }

    static void Persistence(string directory)
    {
        var store = new WorkspaceStore(Path.Combine(directory, "persist"));
        var ws = new Workspace();
        var a = new Device { Name = "A", Address = "a.test" };
        var b = new Device
        {
            Name = "B",
            Address = "b.test",
            RdpPort = null,
            SshOnly = true,
        };
        ws.Devices.AddRange([a, b]);
        ws.Sets.Add(
            new("개발", a.Id, [new(a.Id, ViewKind.Desktop), new(b.Id, ViewKind.Files, "/한글")])
        );
        for (int i = 0; i < 520; i++)
            ws.Remember(a.Id, $"command {i}", false);
        store.Save(ws);
        var read = store.Load();
        Check(
            "profiles, paths and bounded history survive restart",
            read.Sets[0].Views[1].Path == "/한글"
                && read.History.Count == 500
                && read.Devices[1].Id == b.Id
        );
        read.Remove(a.Id);
        store.Save(read);
        read = store.Load();
        Check(
            "device removal repairs references",
            read.Sets[0].Selected == b.Id
                && read.Sets[0].Views.Count == 1
                && read.History.Count == 0
        );
    }

    static async Task TestRdp(MainWindow form)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var d = new Device
        {
            Name = "local RDP rejection",
            Address = "127.0.0.1",
            RdpPort = ((IPEndPoint)listener.LocalEndpoint).Port,
            RdpUser = "fixture",
        };
        using var r = new DesktopView(d, () => { });
        form.Controls.Add(r);
        r.BringToFront();
        try
        {
            Vault.Write(d.Credential("rdp"), "fixture", "local-fixture-only");
            var incoming = listener.AcceptTcpClientAsync();
            r.Connect();
            Check("native RDP connection attempt started: " + r.Status, r.Active);
            using var socket = await incoming.WaitAsync(TimeSpan.FromSeconds(10));
            socket.Close();
            await Until(() => !r.Active, "RDP disconnect event");
            Check("RDP disconnect event returns to retry screen", r.Status.Contains("끊김"));
        }
        finally
        {
            Vault.Delete(d.Credential("rdp"));
        }
    }

    static void DialogFlows(MainWindow form, Workspace state)
    {
        static T Field<T>(Control root, string name)
            where T : Control => All(root).OfType<T>().Single(c => c.AccessibleName == name);
        void Modal(Action open, Action<Form> act)
        {
            Exception? failure = null;
            using var timer = new System.Windows.Forms.Timer { Interval = 30 };
            timer.Tick += (_, _) =>
            {
                var dlg = Application
                    .OpenForms.Cast<Form>()
                    .LastOrDefault(f => f.Modal && f.Visible);
                if (dlg == null)
                    return;
                timer.Stop();
                try
                {
                    act(dlg);
                }
                catch (Exception ex)
                {
                    failure = ex;
                    dlg.DialogResult = DialogResult.Cancel;
                }
            };
            timer.Start();
            open();
            if (failure != null)
                throw failure;
        }
        Click(form, "장치");
        Modal(
            () => Click(form, "＋ 장치 추가"),
            dlg =>
            {
                Field<TextBox>(dlg, "표시 이름").Text = "SSH 메뉴 시험";
                Field<TextBox>(dlg, "호스트 이름 또는 IP").Text = "localhost";
                Field<ComboBox>(dlg, "연결 프로필").SelectedIndex = 1;
                Field<TextBox>(dlg, "SSH 계정").Text = "fixture";
                Check("SSH profile disables RDP", !Field<NumericUpDown>(dlg, "RDP 포트").Enabled);
                Click(dlg, "확인");
            }
        );
        var d = state.Devices.Single(x => x.Name == "SSH 메뉴 시험");
        var terminal = All(form).OfType<TerminalView>().Single(t => t.Visible);
        Check(
            "new SSH profile starts disconnected",
            d.SshOnly && d.RdpPort == null && !terminal.Connected
        );
        terminal.Edit("pwd");
        Click(terminal, "기록 저장");
        Check(
            "explicit command history",
            state.History.Any(c => c.DeviceId == d.Id && c.Command == "pwd")
        );
        Modal(
            () => Click(form, "＋  현재 세트 저장"),
            dlg =>
            {
                Field<TextBox>(dlg, "세트 이름").Text = "내 작업";
                Click(dlg, "확인");
            }
        );
        Check("work set captures device IDs", state.Sets.Single().Selected == d.Id);
        Modal(
            () => Click(form, "장치 편집"),
            dlg =>
            {
                Field<TextBox>(dlg, "표시 이름").Text = "SSH 편집 시험";
                Click(dlg, "확인");
            }
        );
        Check(
            "profile edit retains ID and set reference",
            state.Devices.Single(x => x.Id == d.Id).Name == "SSH 편집 시험"
                && state.Sets[0].Views.Any(v => v.DeviceId == d.Id)
        );
        Modal(
            () => Click(form, "빠른 검색   Ctrl K"),
            dlg =>
            {
                All(dlg).OfType<TextBox>().First().Text = "SSH 편집 시험";
                Check(
                    "quick search filters SSH actions",
                    All(dlg).OfType<ListView>().Single().VirtualListSize == 2
                );
                dlg.DialogResult = DialogResult.Cancel;
            }
        );
        Modal(
            () => Click(form, "◷  명령 기록"),
            dlg =>
            {
                Check(
                    "searchable history contains saved item",
                    All(dlg).OfType<ListView>().Single().VirtualListSize == 1
                );
                Click(dlg, "선택");
            }
        );
        Check(
            "history selection opens editable command",
            All(form).OfType<TextBox>().Any(c => c.Visible && c.Text == "pwd")
        );
    }

    static async Task Loopback(
        MainWindow form,
        Workspace state,
        string directory,
        string python,
        string fixture,
        string? performanceLog,
        bool transferOnly
    )
    {
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(fixture);
        start.ArgumentList.Add(directory);
        using var server = Process.Start(start)!;
        try
        {
            string ready = Path.Combine(directory, "ready.json");
            await Until(() => File.Exists(ready) || server.HasExited, "loopback fixture ready");
            if (server.HasExited)
                throw new Exception("SSH fixture exited.");
            using var config = JsonDocument.Parse(await File.ReadAllTextAsync(ready));
            var data = config.RootElement;
            var d = new Device
            {
                Name = "SSH 시험",
                Address = "127.0.0.1",
                RdpPort = null,
                SshOnly = true,
                SshPort = data.GetProperty("port").GetInt32(),
                SshUser = "fixture",
                KeyPath = data.GetProperty("key").GetString()!,
                HostKey = data.GetProperty("pin").GetString()!,
            };
            var acl = new System.Security.AccessControl.FileSecurity();
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            acl.SetOwner(sid);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(
                new System.Security.AccessControl.FileSystemAccessRule(
                    sid,
                    System.Security.AccessControl.FileSystemRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow
                )
            );
            new FileInfo(d.KeyPath).SetAccessControl(acl);
            state.Devices.Add(d);
            var access = new SshAccess(form);
            var queue = new TransferQueue(form, access);
            await MixedSessions(directory, d);
            using var files = new FileView(d, access, queue, _ => { }, _ => { });
            form.Controls.Add(files);
            files.BringToFront();
            files.Browse("/한글 폴더");
            await Until(() => !files.Loading, "SFTP browse");
            Check(
                "real SFTP navigation: "
                    + string.Join(" ", All(files).OfType<Label>().Select(l => l.Text)),
                files.CurrentPath == "/한글 폴더"
            );
            string listCounter = Path.Combine(directory, "count-sftp-opens");
            File.WriteAllText(listCounter, "");
            File.WriteAllText(Path.Combine(directory, "remote", "한글 폴더", "refresh-check"), "");
            var list = All(files).OfType<ListView>().Single();
            for (int i = 0; i < 12; i++)
                files.ScheduleRefresh();
            await Until(() => !files.Loading && list.VirtualListSize == 1, "batched SFTP refresh");
            Check(
                "twelve refresh notifications open one SFTP session",
                File.ReadAllLines(listCounter).Length == 1
            );
            files.ScheduleRefresh();
            files.Browse("/gone", true);
            await Until(() => !files.Loading, "missing saved folder");
            Check("missing workspace path falls back to home", files.CurrentPath == "/");
            await Task.Delay(350);
            Check(
                "pending refresh does not displace navigation",
                files.CurrentPath == "/" && File.ReadAllLines(listCounter).Length == 2
            );
            File.Delete(listCounter);
            string local = Path.Combine(directory, "원본.bin"),
                download = Path.Combine(directory, "수신.bin"),
                remote = "/한글 폴더/왕복.bin";
            await File.WriteAllBytesAsync(
                local,
                RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 17)
            );
            queue.Add(d, true, local, remote);
            var upload = queue.Items[0];
            await upload.Work!;
            Check(
                "temporary upload committed: " + upload.Detail,
                upload.State == TransferState.Complete
            );
            queue.Add(d, false, download, remote);
            var get = queue.Items[0];
            await get.Work!;
            Check(
                "Unicode SFTP round trip SHA-256",
                get.State == TransferState.Complete
                    && SHA256
                        .HashData(File.ReadAllBytes(local))
                        .SequenceEqual(SHA256.HashData(File.ReadAllBytes(download)))
            );
            queue.Add(d, false, download + ".missing", "/missing");
            var failed = queue.Items[0];
            await failed.Work!;
            Check(
                "failed transfer preserves destination",
                failed.State == TransferState.Failed && !File.Exists(failed.Local)
            );
            File.WriteAllText(Path.Combine(directory, "remote", "missing"), "retry");
            queue.Start(failed);
            await failed.Work!;
            Check(
                "failed transfer retries",
                failed.State == TransferState.Complete && File.ReadAllText(failed.Local) == "retry"
            );
            string big = Path.Combine(directory, "large.bin");
            using (var large = File.Create(big))
                large.SetLength(64L * 1024 * 1024);
            queue.Add(d, true, big, "/cancel.bin");
            var cancelled = queue.Items[0];
            await Until(
                () =>
                    Directory.EnumerateFiles(Path.Combine(directory, "remote"), "*.part").Any()
                    || !cancelled.Busy,
                "upload staging",
                30000
            );
            cancelled.Cancellation?.Cancel();
            await cancelled.Work!;
            Check(
                "active transfer cancellation cleans staging",
                cancelled.State == TransferState.Cancelled
                    && !File.Exists(Path.Combine(directory, "remote", "cancel.bin"))
                    && !Directory.EnumerateFiles(Path.Combine(directory, "remote"), "*.part").Any()
            );
            using var term = new TerminalView(
                d,
                access,
                (_, _) => { },
                () => { },
                () => { },
                () => { }
            );
            form.Controls.Add(term);
            term.BringToFront();
            term.Start();
            await Until(() => term.Cwd == "/ready", "PTY login and OSC 7");
            var canvas = All(term).OfType<TerminalCanvas>().Single();
            foreach (char letter in "한글 확인")
                SendMessageW(
                    canvas.Handle,
                    letter > 127 ? 0x0286u : 0x0102u,
                    (IntPtr)letter,
                    IntPtr.Zero
                );
            SendMessageW(canvas.Handle, 0x0102, (IntPtr)'\r', IntPtr.Zero);
            await Until(() => term.Cwd == "/echo-ok", "UTF-8 round trip");
            Check("native IME character messages and UTF-8 PTY round trip", true);
            term.Dock = DockStyle.None;
            term.Size = new(840, 420);
            await Task.Delay(150);
            var buffer = All(term).OfType<TerminalCanvas>().Single().Buffer;
            term.Edit("size");
            Click(term, "실행");
            await Until(() => term.Cwd == $"/{buffer.Cols}x{buffer.Rows}", "PTY resize");
            Check("remote PTY resize matches cell grid", true);
            term.Edit("flood");
            Click(term, "실행");
            await Until(() => term.Cwd == "/flood-ok", "PTY output flood", 60000);
            Check("live scrollback stays bounded", buffer.HistoryCount == 5000);
            term.Edit("abort-after-output");
            Click(term, "실행");
            await term.SessionEnded.WaitAsync(TimeSpan.FromSeconds(8));
            term.Start();
            await Until(() => term.Cwd == "/ready", "reconnect after SSH transport abort");
            Check("SSH session workers finish after transport abort and reconnect", term.Connected);
            if (performanceLog != null)
                await LocalPerformance.Run(term, d, queue, directory, performanceLog, transferOnly);
            term.Stop();
        }
        finally
        {
            server.StandardInput.Close();
            await server.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
