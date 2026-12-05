using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using RelayDesk;

internal static class LocalPerformance
{
    public static async Task Run(
        TerminalView terminal,
        Device device,
        TransferQueue queue,
        string dir,
        string output,
        bool transferOnly
    )
    {
        Directory.CreateDirectory(output);
        var file = Path.Combine(output, "protocols.csv");
        using var log = new StreamWriter(file) { AutoFlush = true };
        log.WriteLine("Test,Iteration,ElapsedSeconds,PrivateBytes,Handles,Result");
        var watch = Stopwatch.StartNew();
        using var proc = Process.GetCurrentProcess();
        void Sample(string test, int i, double value)
        {
            proc.Refresh();
            log.WriteLine(
                FormattableString.Invariant(
                    $"{test},{i},{watch.Elapsed.TotalSeconds:F3},{proc.PrivateMemorySize64},{proc.HandleCount},{value:F3}"
                )
            );
        }
        var canvas = terminal.Controls.OfType<TerminalCanvas>().Single();
        void Command(string command)
        {
            terminal.Edit(command);
            static IEnumerable<Control> Children(Control c) =>
                c.Controls.Cast<Control>().SelectMany(x => Children(x).Prepend(x));
            Children(terminal).OfType<Button>().Single(b => b.Text == "실행").PerformClick();
        }
        async Task<double> Observe(string path, Action action, int timeout = 10000)
        {
            var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFolder(string p)
            {
                if (p == path)
                    seen.TrySetResult();
            }
            terminal.FolderChanged += OnFolder;
            try
            {
                var w = Stopwatch.StartNew();
                action();
                await seen.Task.WaitAsync(TimeSpan.FromMilliseconds(timeout));
                return w.Elapsed.TotalMilliseconds;
            }
            finally
            {
                terminal.FolderChanged -= OnFolder;
            }
        }
        async Task Replay()
        {
            Console.WriteLine("Starting 600-second terminal replay");
            var replay = Observe("/replay-done", () => Command("replay"), 625000);
            for (int i = 0; !replay.IsCompleted; i++)
            {
                string ping = "ping-" + i;
                Sample("replay-roundtrip-ms", i, await Observe("/" + ping, () => Command(ping)));
                await Task.WhenAny(replay, Task.Delay(5000));
            }
            await replay;
            if (canvas.Buffer.HistoryCount != 5000)
                throw new InvalidOperationException("scrollback limit");
            Console.WriteLine("PASS 10 minute replay and interactive input");
            terminal.Stop();
            for (int i = 1; i <= 50; i++)
            {
                await Observe("/ready", () => terminal.Start());
                terminal.Stop();
                await Task.Delay(80);
                if (i % 10 == 0)
                {
                    await Task.Delay(500);
                    Sample("ssh-open-close", i, 0);
                }
            }
            Console.WriteLine("PASS 50 SSH open/close cycles");
        }
        if (!transferOnly)
            await Replay();
        var source = Path.Combine(dir, "throughput.bin");
        using (var f = File.Create(source))
            f.SetLength(1024L * 1024 * 1024);
        string checksum;
        using (var input = File.OpenRead(source))
            checksum = Convert.ToHexString(await SHA256.HashDataAsync(input));
        const string remote = "/throughput.bin";
        string localRemote = Path.Combine(dir, "remote", "throughput.bin");
        string download = Path.Combine(dir, "download.bin");

        async Task Verify(string path)
        {
            using var data = File.OpenRead(path);
            if (Convert.ToHexString(await SHA256.HashDataAsync(data)) != checksum)
                throw new IOException("SFTP checksum mismatch");
        }

        async Task<double> Relay(bool upload, Transfer? retry = null)
        {
            var elapsed = Stopwatch.StartNew();
            if (retry == null)
                queue.Add(device, upload, upload ? source : download, remote);
            else
                queue.Start(retry);
            var job = retry ?? queue.Items[0];
            await job.Work!;
            elapsed.Stop();
            if (job.State != TransferState.Complete)
                throw new IOException(job.Detail);
            return 1024 / elapsed.Elapsed.TotalSeconds;
        }

        async Task<Transfer> CancelDownload()
        {
            void Cancel(Transfer t)
            {
                if (t.Local == download && t.State == TransferState.Running && t.Done > 0)
                    t.Cancellation!.Cancel();
            }
            queue.Updated += Cancel;
            try
            {
                queue.Add(device, false, download, remote);
                var t = queue.Items[0];
                await t.Work!;
                if (
                    t.State != TransferState.Cancelled
                    || File.Exists(download)
                    || Directory.EnumerateFiles(dir, ".relaydesk-*.part").Any()
                )
                    throw new IOException("Cancelled download left a file or completed unexpectedly.");
                Console.WriteLine("PASS active download cancellation cleans staging");
                return t;
            }
            finally
            {
                queue.Updated -= Cancel;
            }
        }

        async Task<double> OpenSsh(string command)
        {
            var info = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "OpenSSH", "sftp.exe")
            )
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
                WorkingDirectory = dir,
            };
            foreach (
                var arg in new[]
                {
                    "-F",
                    "NUL",
                    "-b",
                    "-",
                    "-i",
                    device.KeyPath,
                    "-P",
                    device.SshPort!.Value.ToString(CultureInfo.InvariantCulture),
                    "-o",
                    "UserKnownHostsFile=known_hosts",
                    "-o",
                    "StrictHostKeyChecking=yes",
                    "-o",
                    "IdentitiesOnly=yes",
                    "-o",
                    "Compression=no",
                    "-c",
                    "aes128-ctr",
                    "fixture@127.0.0.1",
                }
            )
                info.ArgumentList.Add(arg);
            var elapsed = Stopwatch.StartNew();
            using var cli = Process.Start(info)!;
            var error = cli.StandardError.ReadToEndAsync();
            var stdout = cli.StandardOutput.ReadToEndAsync();
            await cli.StandardInput.WriteLineAsync(command);
            cli.StandardInput.Close();
            await cli.WaitForExitAsync();
            elapsed.Stop();
            await stdout;
            if (cli.ExitCode != 0)
                throw new IOException(await error);
            return 1024 / elapsed.Elapsed.TotalSeconds;
        }

        for (int i = 0; i < 3; i++)
        {
            Sample("relay-upload-MiBps", i, await Relay(true));
            await Verify(localRemote);
            File.Delete(localRemote);

            Sample("openssh-upload-MiBps", i, await OpenSsh("put throughput.bin /throughput.bin"));
            await Verify(localRemote);

            var retry = i == 0 ? await CancelDownload() : null;
            Sample("relay-download-MiBps", i, await Relay(false, retry));
            await Verify(download);
            File.Delete(download);

            Sample("openssh-download-MiBps", i, await OpenSsh("get /throughput.bin download.bin"));
            await Verify(download);
            File.Delete(download);
            File.Delete(localRemote);
        }
        Console.WriteLine("PASS 1 GiB uploads and downloads, three runs per client, SHA-256");
    }
}
