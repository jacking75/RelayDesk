using System.Buffers;
using System.Diagnostics;
using Renci.SshNet;

namespace RelayDesk;

internal enum TransferState
{
    Waiting,
    Running,
    Complete,
    Cancelled,
    Failed,
}

internal sealed class Transfer(Device device, bool upload, string local, string remote)
{
    public Device Device { get; } = device;
    public bool Upload { get; } = upload;
    public string Local { get; } = local;
    public string Remote { get; } = remote;
    public long Done,
        Total;
    public TransferState State;
    public string Detail = "";
    public string? RemoteStaging;
    public CancellationTokenSource? Cancellation;
    public Task? Work;
    public bool Busy => State is TransferState.Waiting or TransferState.Running;
    public string StateText =>
        State switch
        {
            TransferState.Waiting => "대기",
            TransferState.Complete => "완료",
            TransferState.Failed => "실패",
            TransferState.Cancelled => "취소",
            _ => Total > 0 ? $"{Math.Min(100, Done * 100d / Total):0}%" : "전송 중",
        };
}

internal sealed class TransferQueue(MainWindow window, SshAccess access)
{
    const int FileBufferSize = 1024 * 1024;
    internal const int HistoryLimit = 200;
    readonly SemaphoreSlim slots = new(2);
    readonly HashSet<Transfer> active = [];
    public List<Transfer> Items { get; } = [];
    public event Action? ItemsChanged;
    public event Action<Transfer>? Updated;

    public void Add(Device device, bool upload, string local, string remote)
    {
        var t = new Transfer(device, upload, local, remote);
        Items.Insert(0, t);
        ItemsChanged?.Invoke();
        Start(t);
    }

    public void Start(Transfer t)
    {
        if (t.Cancellation != null)
            return;
        string target = t.Upload ? t.Remote : Path.GetFullPath(t.Local);
        if (
            active.Any(other =>
                other != t
                && other.Busy
                && other.Upload == t.Upload
                && (
                    t.Upload
                        ? other.Device.Address.Equals(
                            t.Device.Address,
                            StringComparison.OrdinalIgnoreCase
                        )
                            && other.Device.SshPort == t.Device.SshPort
                            && string.Equals(
                                other.Remote,
                                target,
                                t.Device.SshOnly
                                    ? StringComparison.Ordinal
                                    : StringComparison.OrdinalIgnoreCase
                            )
                        : Path.GetFullPath(other.Local)
                            .Equals(target, StringComparison.OrdinalIgnoreCase)
                )
            )
        )
        {
            t.State = TransferState.Failed;
            t.Detail = "같은 경로에 전송 중인 파일이 있다.";
            Finish(t);
            return;
        }
        t.Cancellation = new();
        active.Add(t);
        t.State = TransferState.Waiting;
        t.Done = t.Total = 0;
        t.Detail = "";
        Updated?.Invoke(t);
        t.Work = Run(t, t.Cancellation);
    }

    async Task Run(Transfer t, CancellationTokenSource owner)
    {
        var ct = owner.Token;
        bool entered = false;
        try
        {
            await slots.WaitAsync(ct);
            entered = true;
            t.State = TransferState.Running;
            Updated?.Invoke(t);
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                if (t.Cancellation != owner || !t.Busy)
                    return;
                t.Done = p.Done;
                t.Total = p.Total;
                Updated?.Invoke(t);
            });
            long length = await Task.Run(
                async () =>
                {
                    using var client = await access.Files(t.Device, ct);
                    return t.Upload
                        ? await Upload(client, t, progress, ct)
                        : await Download(client, t, progress, ct);
                },
                ct
            );
            t.State = TransferState.Complete;
            t.Done = t.Total = length;
        }
        catch (OperationCanceledException)
        {
            t.State = TransferState.Cancelled;
        }
        catch (Exception ex)
        {
            t.State = ct.IsCancellationRequested ? TransferState.Cancelled : TransferState.Failed;
            if (t.State == TransferState.Failed)
                t.Detail = Errors.Status(t.Upload ? "업로드 실패" : "다운로드 실패", ex);
        }
        finally
        {
            if (entered)
                slots.Release();
            t.Cancellation = null;
            owner.Dispose();
            Finish(t);
        }
    }

    void Finish(Transfer t)
    {
        active.Remove(t);
        if (Items.Count > HistoryLimit)
        {
            int count = 0;
            if (
                Items.RemoveAll(item =>
                    !item.Busy && item.RemoteStaging == null && ++count > HistoryLimit
                ) > 0
            )
                ItemsChanged?.Invoke();
        }
        Updated?.Invoke(t);
    }

    Task<bool> Replace(string path, CancellationToken token) =>
        window.InvokeAsync(() => Ui.Confirm(window, "기존 파일을 교체할까?\n" + path), token);

    async Task<long> Upload(
        SftpClient client,
        Transfer t,
        IProgress<(long, long)> progress,
        CancellationToken ct
    )
    {
        string temp = RemotePath.Combine(
            RemotePath.Parent(t.Remote),
            ".relaydesk-" + Guid.NewGuid().ToString("N") + ".part"
        );
        if (t.RemoteStaging is { } previous)
        {
            if (await client.ExistsAsync(previous, ct))
                await client.DeleteFileAsync(previous, ct);
            t.RemoteStaging = null;
        }
        bool exists = await client.ExistsAsync(t.Remote, ct);
        if (exists && !await Replace(t.Remote, ct))
            throw new OperationCanceledException();
        bool owned = false;
        try
        {
            await using var source = new FileStream(
                t.Local,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                FileBufferSize,
                true
            );
            long length = source.Length;
            await using (
                var dest = await client.OpenAsync(temp, FileMode.CreateNew, FileAccess.Write, ct)
            )
            {
                owned = true;
                t.RemoteStaging = temp;
                if (length < 4 * 1024 * 1024)
                    await Copy(source, dest, length, progress, ct);
            }
            if (length >= 4 * 1024 * 1024)
            {
                using var input = new UploadStream(source, progress, ct);
                await client.UploadFileAsync(input, temp, true, input, CancellationToken.None);
                ct.ThrowIfCancellationRequested();
                if (input.Position != length)
                    throw new IOException("전송 중 원본 파일 크기가 변경됐다.");
            }
            ct.ThrowIfCancellationRequested();
            // OpenSSH posix-rename can replace atomically. Preserve the original if the server refuses it.
            if (exists)
                client.RenameFile(temp, t.Remote, true);
            else
                await client.RenameFileAsync(temp, t.Remote, ct);
            owned = false;
            t.RemoteStaging = null;
            return length;
        }
        finally
        {
            if (owned && client.IsConnected)
            {
                try
                {
                    await client.DeleteFileAsync(temp, CancellationToken.None);
                    t.RemoteStaging = null;
                }
                catch (Exception) when (t.RemoteStaging != null)
                { /* Retry cleans this item's unique staging name after reconnect. */
                }
            }
        }
    }

    async Task<long> Download(
        SftpClient client,
        Transfer t,
        IProgress<(long, long)> progress,
        CancellationToken ct
    )
    {
        string temp = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(t.Local))!,
            ".relaydesk-" + Guid.NewGuid().ToString("N") + ".part"
        );
        bool exists = File.Exists(t.Local);
        if (exists && !await Replace(t.Local, ct))
            throw new OperationCanceledException();
        client.BufferSize = 64 * 1024;
        long length;
        await using (
            var source = await client.OpenAsync(t.Remote, FileMode.Open, FileAccess.Read, ct)
        )
            length = source.Length;
        bool owned = false;
        try
        {
            await using (
                var dest = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    FileBufferSize,
                    true
                )
            )
            {
                owned = true;
                await client.DownloadFileAsync(
                    t.Remote,
                    dest,
                    new DownloadProgress(length, progress),
                    ct
                );
                if (dest.Position != length)
                    throw new IOException("전송 중 원본 파일 크기가 변경됐다.");
                await dest.FlushAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, t.Local, exists);
            owned = false;
            return length;
        }
        finally
        {
            if (owned)
                File.Delete(temp);
        }
    }

    sealed class DownloadProgress(long length, IProgress<(long, long)> progress)
        : IProgress<DownloadFileProgressReport>
    {
        readonly Stopwatch timer = Stopwatch.StartNew();

        public void Report(DownloadFileProgressReport value)
        {
            if (timer.ElapsedMilliseconds < 200)
                return;
            timer.Restart();
            progress.Report(((long)value.TotalBytesDownloaded, length));
        }
    }

    internal static async Task Copy(
        Stream source,
        Stream dest,
        long length,
        IProgress<(long, long)> progress,
        CancellationToken ct
    )
    {
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            long done = 0;
            var timer = Stopwatch.StartNew();
            while (true)
            {
                int n = await source.ReadAsync(buffer.AsMemory(0, 65536), ct);
                if (n == 0)
                    break;
                await dest.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                if (timer.ElapsedMilliseconds >= 200)
                {
                    progress.Report((done, length));
                    timer.Restart();
                }
            }
            if (done != length)
                throw new IOException("전송 중 원본 파일 크기가 변경됐다.");
            await dest.FlushAsync(ct);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public Task CancelAll(Guid? id = null)
    {
        var tasks = Items
            .Where(t => t.Cancellation != null && (id == null || t.Device.Id == id))
            .ToArray();
        foreach (var item in tasks)
            item.Cancellation!.Cancel();
        return Task.WhenAll(tasks.Select(t => t.Work ?? Task.CompletedTask));
    }
}

internal static class RemotePath
{
    public static string Combine(string folder, string name) => folder.TrimEnd('/') + "/" + name;

    public static string Parent(string path)
    {
        int i = path.TrimEnd('/').LastIndexOf('/');
        return i > 0 ? path[..i] : "/";
    }
}
