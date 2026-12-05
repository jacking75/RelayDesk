using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RelayDesk;

internal static partial class Checks
{
    static void DisplayScaling()
    {
        var first = new DisplayRequest(new(1920, 1080), 96, "DISPLAY1");
        var moved = first with { Monitor = "DISPLAY2" };
        var scaled = moved with { Dpi = 144 };
        Check(
            "same pixel dimensions on a different monitor invalidate the RDP request",
            first != moved
        );
        Check("DPI change alone invalidates the request", moved != scaled);
        Check(
            "portrait monitor preserves physical axes and reports 90 degrees",
            MonitorLayout.Calculate(new(540, 960), 144, new(1080, 1920), new(300, 530), 1)
                == new MonitorLayout(150, 265, 90)
        );
        Check(
            "missing physical dimensions use destination monitor DPI",
            MonitorLayout.Calculate(new(1440, 720), 144, Size.Empty, Size.Empty, 0)
                == new MonitorLayout(254, 127, 0)
        );
        Check(
            "invalid orientation and extreme millimeters remain within protocol limits",
            MonitorLayout.Calculate(new(1, 8192), 96, new(10, 10), new(1, 1000), 4)
                == new MonitorLayout(10, 10000, 0)
        );
        Check(
            "return to original monitor and DPI restores the same parameters",
            (scaled with { Dpi = 96, Monitor = "DISPLAY1" }) == first
        );
        foreach (
            var (dpi, desktop, device) in new[]
            {
                (72, 100, 100),
                (96, 100, 100),
                (120, 125, 100),
                (144, 150, 140),
                (192, 200, 180),
                (480, 500, 180),
                (576, 500, 180),
            }
        )
        {
            var request = first with { Dpi = dpi };
            Check(
                $"display request {dpi} DPI sends {desktop}/{device} percent",
                request.DesktopScale == desktop && request.DeviceScale == device
            );
        }
    }

    [DllImport("user32.dll")]
    static extern uint GetGuiResources(IntPtr process, uint flag);

    static async Task MixedSessions(string directory, Device ssh)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var devices = Enumerable
            .Range(1, 3)
            .Select(i => new Device
            {
                Name = $"RDP fixture {i}",
                Address = "127.0.0.1",
                RdpPort = port,
                RdpUser = "fixture",
            })
            .ToArray();
        var state = new Workspace();
        state.Devices.AddRange(devices);
        state.Devices.Add(ssh);
        state.Selected = devices[0].Id;
        using var window = new MainWindow(
            new WorkspaceStore(Path.Combine(directory, "mixed")),
            state
        );
        var sockets = new List<TcpClient>();
        var views = new List<DesktopView>();
        window.Show();
        void Select(Device device) =>
            All(window)
                .OfType<DeviceButton>()
                .Single(b => b.AccessibleName == device.Name)
                .PerformClick();
        var release = Path.Combine(directory, "release");
        var queue = new TransferQueue(window, new SshAccess(window));
        try
        {
            foreach (var device in devices)
            {
                Vault.Write(device.Credential("rdp"), "fixture", "loopback-only");
                Select(device);
                sockets.Add(
                    await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5))
                );
                views.Add(All(window).OfType<DesktopView>().Single(v => v.Visible));
            }
            Select(ssh);
            var terminal = All(window).OfType<TerminalView>().Single(v => v.Visible);
            await Until(() => terminal.Cwd == "/ready", "fourth session SSH login");
            Check(
                "three pending native RDP transports retained while authenticated SSH is visible",
                views.Distinct().Count() == 3 && views.All(v => v.Active && !v.Visible)
            );

            string local = Path.Combine(directory, "held-result");
            byte[] payload = new byte[256 * 1024 + 17];
            Random.Shared.NextBytes(payload);
            await File.WriteAllBytesAsync(
                Path.Combine(directory, "remote", "held-download"),
                payload
            );
            queue.Add(ssh, false, local, "/held-download");
            var transfer = queue.Items.Single();
            await Until(
                () => File.Exists(Path.Combine(directory, "reading")) || !transfer.Busy,
                "SFTP reached held read"
            );
            var staged = new Transfer(ssh, true, local, "/staged")
            {
                State = TransferState.Failed,
                RemoteStaging = "/fixture.part",
            };
            queue.Items.Add(staged);
            for (int i = 0; i < TransferQueue.HistoryLimit + 5; i++)
                queue.Add(ssh, false, local, "/held-download");
            Check(
                "history cap preserves running transfer and outstanding remote staging",
                queue.Items.Count == TransferQueue.HistoryLimit + 2
                    && queue.Items.Contains(staged)
                    && queue.Items.Contains(transfer)
                    && transfer.Busy
            );
            var buttons = All(window).OfType<DeviceButton>().ToArray();
            for (int i = 0; i < 12; i++)
            {
                int selected = i % 3;
                Select(devices[selected]);
                Check(
                    $"pending SFTP permits RDP device selection {i + 1}",
                    transfer.State == TransferState.Running
                        && views[selected].Visible
                        && views.Count(v => v.Visible) == 1
                        && views.All(v => v.Active)
                );
            }
            Select(ssh);
            Check(
                "switching sessions retains sidebar controls",
                buttons.All(button => !button.IsDisposed)
            );
            terminal.Edit("ping-mixed");
            Click(terminal, "실행");
            await Until(() => terminal.Cwd == "/ping-mixed", "SSH echo during blocked SFTP");
            Check(
                "UI and remote SSH command complete before held SFTP can finish",
                transfer.State == TransferState.Running
            );
            File.WriteAllText(release, "");
            await transfer.Work!.WaitAsync(TimeSpan.FromSeconds(10));
            Check(
                "released SFTP transfer delivers exact bytes",
                transfer.State == TransferState.Complete
                    && (await File.ReadAllBytesAsync(local)).SequenceEqual(payload)
            );
            Select(devices[0]);
            devices[0].ReleaseHidden = true;
            Select(devices[1]);
            Check(
                "release-hidden disconnects only the device being left",
                !views[0].Active && views[1].Active && views[2].Active
            );
            sockets[2].Close();
            await Until(() => !views[2].Active, "background disconnect");
            Check(
                "late background disconnect preserves foreground transport",
                views[1].Active && views[1].Visible
            );
            views[1].Connect();
            views[1].Disconnect();
            await Task.Delay(180);
            Check(
                "cancelling a queued reconnect prevents another connection",
                !views[1].Active && !listener.Pending()
            );
            using var process = Process.GetCurrentProcess();
            async Task<(int Handles, uint User, uint Gdi, long Memory)> Sample()
            {
                await Task.Delay(200);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(100);
                process.Refresh();
                return (
                    process.HandleCount,
                    GetGuiResources(process.Handle, 1),
                    GetGuiResources(process.Handle, 0),
                    process.PrivateMemorySize64
                );
            }
            var baseline = await Sample();
            var native = views[1].Controls.OfType<RdpHost>().Single();
            int baseSemaphores = SemaphoreCount();
            Console.WriteLine($"RDP local baseline {baseline}");
            for (int i = 1; i <= 50; i++)
            {
                views[1].Connect();
                using var socket = await listener
                    .AcceptTcpClientAsync()
                    .WaitAsync(TimeSpan.FromSeconds(5));
                views[1].Disconnect();
                if (i % 10 == 0)
                {
                    var sample = await Sample();
                    Console.WriteLine(
                        $"RDP local lifecycle {i} handles={sample.Handles} USER={sample.User} GDI={sample.Gdi} private={sample.Memory}"
                    );
                    Check(
                        $"cycle {i} disconnects and retains the same hidden native control",
                        !views[1].Active
                            && native.Parent == views[1]
                            && !native.Visible
                            && !native.IsDisposed
                    );
                }
            }
            await Task.Delay(2500);
            var settled = await Sample();
            int semaphores = SemaphoreCount();
            views[1].Dispose();
            await Task.Delay(300);
            int disposedSemaphores = SemaphoreCount();
            Check(
                $"RDP semaphores before={baseSemaphores} after={semaphores} disposed={disposedSemaphores}",
                native.IsDisposed
                    && semaphores <= baseSemaphores + 8
                    && disposedSemaphores <= baseSemaphores + 8
            );
            Console.WriteLine($"RDP local settled {settled}");
            Check(
                "RDP GUI resources settle after asynchronous teardown",
                settled.User <= baseline.User + 16 && settled.Gdi <= baseline.Gdi + 16
            );
            Check(
                "50 cancellations stay inside process handle and private memory regression bounds",
                settled.Handles < baseline.Handles + 100
                    && settled.Memory < baseline.Memory + 16 * 1024 * 1024
            );
        }
        finally
        {
            File.WriteAllText(release, "");
            foreach (var item in queue.Items)
            {
                item.Cancellation?.Cancel();
                if (item.Work != null)
                    await item.Work.WaitAsync(TimeSpan.FromSeconds(10));
            }
            foreach (var socket in sockets)
                socket.Dispose();
            foreach (var device in devices)
                Vault.Delete(device.Credential("rdp"));
            window.Dispose();
        }
    }
}
