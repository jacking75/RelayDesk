using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Text.Json;
using RelayDesk;

// Renders the Microsoft Store screenshots at 1920 x 1080 against tests/store_demo_server.py.
// Runs on the private desktop like the checks, so the user's screen, focus and input stay untouched.
internal static partial class Checks
{
    static int StoreScreenshots(string python, string fixture, string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RelayDesk-store-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        Errors.LogDirectory = Path.Combine(directory, "logs");
        // Nobody can answer an unexpected dialog on the private desktop, so give up instead of hanging.
        using var watchdog = new System.Threading.Timer(
            _ =>
            {
                Console.Error.WriteLine("Store screenshots timed out.");
                Environment.Exit(3);
            },
            null,
            TimeSpan.FromMinutes(3),
            Timeout.InfiniteTimeSpan
        );
        var start = new ProcessStartInfo(
            python.IndexOfAny(['\\', '/']) >= 0 ? Path.GetFullPath(python) : python
        )
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.GetFullPath(fixture));
        start.ArgumentList.Add(directory);
        using var server = Process.Start(start)!;
        bool done = false;
        try
        {
            string ready = Path.Combine(directory, "ready.json");
            var wait = Stopwatch.StartNew();
            while (!File.Exists(ready))
            {
                if (server.HasExited || wait.Elapsed > TimeSpan.FromSeconds(30))
                    throw new Exception("The demo SSH server did not start.");
                Thread.Sleep(50);
            }
            Thread.Sleep(100);
            using var config = JsonDocument.Parse(File.ReadAllText(ready));
            var data = config.RootElement;
            string key = data.GetProperty("key").GetString()!;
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
            new FileInfo(key).SetAccessControl(acl);

            // build-01.localhost resolves to loopback, so the device list shows a host name, not an IP.
            var build = new Device
            {
                Name = "빌드 서버",
                Address = "build-01.localhost",
                SshOnly = true,
                RdpPort = null,
                SshPort = data.GetProperty("port").GetInt32(),
                SshUser = "dev",
                KeyPath = key,
                HostKey = data.GetProperty("pin").GetString()!,
            };
            var state = new Workspace { Selected = build.Id };
            state.Devices.AddRange([
                build,
                new()
                {
                    Name = "QA 워크스테이션",
                    Address = "qa-ws01.example.test",
                    RdpUser = "qa",
                    SshPort = null,
                },
                new()
                {
                    Name = "로그 서버",
                    Address = "logs-01.example.test",
                    SshOnly = true,
                    RdpPort = null,
                    SshUser = "dev",
                },
                new()
                {
                    Name = "스테이징 서버",
                    Address = "staging.example.test",
                    SshOnly = true,
                    RdpPort = null,
                    SshUser = "deploy",
                },
                new()
                {
                    Name = "디자인 PC",
                    Address = "design-07.example.test",
                    RdpUser = "artist",
                    SshPort = null,
                },
            ]);
            using var form = new MainWindow(new WorkspaceStore(Path.Combine(directory, "ws")), state)
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Location = Point.Empty,
            };
            form.ClientSize = new Size(1920, 1080);
            form.Shown += async (_, _) =>
            {
                try
                {
                    await Scenes(form, build, directory, output);
                    done = true;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                }
                finally
                {
                    // A busy transfer makes closing ask for confirmation, which nobody can answer here.
                    File.WriteAllText(Path.Combine(directory, "release"), "");
                    foreach (var open in Application.OpenForms.Cast<Form>().Where(f => f != form).ToArray())
                        open.DialogResult = DialogResult.Cancel;
                    try
                    {
                        await Transfers(form).CancelAll().WaitAsync(TimeSpan.FromSeconds(20));
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine(ex);
                    }
                    form.Close();
                }
            };
            Application.Run(form);
        }
        finally
        {
            server.StandardInput.Close();
            if (!server.WaitForExit(10000))
                server.Kill(true);
            try
            {
                Directory.Delete(directory, true);
            }
            catch (IOException) { }
        }
        return done && failures == 0 ? 0 : 1;
    }

    static async Task Scenes(MainWindow form, Device build, string directory, string output)
    {
        // 1. SSH terminal with the SFTP browser following the shell's folder.
        Click(form, "SSH 터미널");
        var term = All(form).OfType<TerminalView>().Single();
        await Until(() => term.Cwd == "/home/dev", "demo shell login", 30000);
        async Task Run(string command, string? cwd = null)
        {
            term.Edit(command);
            Click(term, "실행");
            if (cwd != null)
                await Until(() => term.Cwd == cwd, command);
            await Task.Delay(500);
        }
        await Run("cd /srv/builds/nightly", "/srv/builds/nightly");
        var files = All(form).OfType<FileView>().Single();
        if (files.CurrentPath != "/srv/builds/nightly")
            files.Browse("/srv/builds/nightly");
        await Until(() => files.Loaded && !files.Loading, "folder sync");
        await Run("cat manifest.json");
        await Run("tail -n 6 build.log");
        await Run("sha256sum -c checksums.txt");
        await Run("ls -l");
        Save(form, null, Path.Combine(output, "1-ssh-sftp.png"));

        // 3. Quick search over devices, views and saved folders.
        await WithDialog(
            form,
            () => Click(form, "빠른 검색   Ctrl K"),
            "빠른 검색",
            dialog =>
            {
                All(dialog).OfType<TextBox>().Single().Text = "서버";
                return Path.Combine(output, "3-quick-search.png");
            }
        );

        // 4. Adding a Windows PC for remote desktop.
        await WithDialog(
            form,
            () => Click(form, "＋ 장치 추가"),
            "장치 추가",
            dialog =>
            {
                TextBox Field(string name) =>
                    All(dialog).OfType<TextBox>().Single(t => t.AccessibleName == name);
                Field("표시 이름").Text = "QA 워크스테이션 2";
                Field("호스트 이름 또는 IP").Text = "qa-ws02.example.test";
                Field("Windows 계정").Text = "qa";
                return Path.Combine(output, "4-add-device.png");
            }
        );

        // 2. Transfers beside the shell: an upload and a report download finished, an archive
        // download in progress. The file browser follows the shell into artifacts.
        await Run("clear");
        await Run("tail -n 24 /var/log/game-server/server.log");
        await Run("cd artifacts", "/srv/builds/nightly/artifacts");
        await Until(
            () => !files.Loading && files.CurrentPath == "/srv/builds/nightly/artifacts",
            "folder sync to artifacts"
        );
        var queue = Transfers(form);
        string notes = Path.Combine(directory, "release-notes.md");
        await File.WriteAllTextAsync(
            notes,
            "# 1.8.42\n\n- 로그인 대기열 개선\n- 매치메이킹 시간 초과 수정\n"
        );
        queue.Add(build, true, notes, "/srv/builds/nightly/artifacts/release-notes.md");
        await queue.Items[0].Work!;
        string downloads = Directory.CreateDirectory(Path.Combine(directory, "downloads")).FullName;
        queue.Add(
            build,
            false,
            Path.Combine(downloads, "smoke-test.html"),
            "/srv/builds/nightly/reports/smoke-test.html"
        );
        await queue.Items[0].Work!;
        queue.Add(
            build,
            false,
            Path.Combine(downloads, "game-server-1.8.42-win-x64.zip"),
            "/srv/builds/nightly/artifacts/game-server-1.8.42-win-x64.zip"
        );
        var held = queue.Items[0];
        await Until(
            () => held.Total > 0 && held.Done * 100 / held.Total >= 38,
            "held download",
            60000
        );
        await Run("ls -lh");
        Click(form, "전송  3");
        var list = All(form)
            .OfType<ListView>()
            .Single(l => l.Columns.Count == 2 && l.Columns[1].Text == "상태");
        list.SelectedIndices.Add(0);
        await Task.Delay(800);
        Save(form, null, Path.Combine(output, "2-transfers.png"));
        held.Cancellation?.Cancel();
        File.WriteAllText(Path.Combine(directory, "release"), "");
        await held.Work!.WaitAsync(TimeSpan.FromSeconds(20));
    }

    static TransferQueue Transfers(MainWindow form) =>
        (TransferQueue)
            typeof(MainWindow)
                .GetField("transfers", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(form)!;

    // Opens a modal dialog from the message loop, fills it, saves the composite and cancels it.
    static async Task WithDialog(Form owner, Action open, string title, Func<Form, string> fill)
    {
        owner.BeginInvoke(open);
        Form? dialog = null;
        await Until(
            () =>
                (
                    dialog = Application
                        .OpenForms.Cast<Form>()
                        .FirstOrDefault(f => f.Text == title && f.Visible)
                ) != null,
            title
        );
        string path = fill(dialog!);
        await Task.Delay(500);
        Save(owner, dialog, path);
        dialog!.DialogResult = DialogResult.Cancel;
        await Until(() => !dialog.Visible, title + " closed");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Rect value, int size);

    struct Rect
    {
        public int Left,
            Top,
            Right,
            Bottom;
    }

    // Draws the borderless main window and, if given, the dialog at its on-screen offset.
    static void Save(Form form, Form? dialog, string path)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        if (dialog != null)
        {
            // DrawToBitmap paints a classic caption. DWM's own rendering shows the Windows 11 frame.
            using var full = new Bitmap(dialog.Width, dialog.Height);
            using (var g = Graphics.FromImage(full))
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    PrintWindow(dialog.Handle, hdc, 2); // PW_RENDERFULLCONTENT
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            // DWM's copy can lag behind a list that just repainted, so the client area comes from
            // the window's own painting and only the frame from DWM.
            using (var drawn = new Bitmap(dialog.Width, dialog.Height))
            using (var g = Graphics.FromImage(full))
            {
                dialog.DrawToBitmap(drawn, new Rectangle(Point.Empty, dialog.Size));
                var client = dialog.RectangleToScreen(dialog.ClientRectangle);
                client.Offset(-dialog.Left, -dialog.Top);
                g.DrawImage(drawn, client, client, GraphicsUnit.Pixel);
            }
            // The window rectangle includes invisible resize borders; keep the visible frame only.
            DwmGetWindowAttribute(
                dialog.Handle,
                9, // DWMWA_EXTENDED_FRAME_BOUNDS
                out var frame,
                System.Runtime.InteropServices.Marshal.SizeOf<Rect>()
            );
            var visible = new Rectangle(
                frame.Left - dialog.Left,
                frame.Top - dialog.Top,
                frame.Right - frame.Left,
                frame.Bottom - frame.Top
            );
            using var top = Graphics.FromImage(bitmap);
            top.DrawImage(
                full,
                new Rectangle(frame.Left - form.Left, frame.Top - form.Top, visible.Width, visible.Height),
                visible,
                GraphicsUnit.Pixel
            );
        }
        bitmap.Save(path, ImageFormat.Png);
        Console.WriteLine("SAVED " + path);
    }
}
