using Renci.SshNet;

namespace RelayDesk;

// The library pipelines SFTP writes. Bound the distance between reading the source and remote
// acknowledgements. On cancellation return EOF and drain already submitted writes before cleanup.
internal sealed class UploadStream(
    FileStream source,
    IProgress<(long, long)> progress,
    CancellationToken stop
) : Stream, IProgress<UploadFileProgressReport>
{
    const int Window = 2 * 1024 * 1024;
    readonly object gate = new();
    long acknowledged,
        position,
        lastUi = Environment.TickCount64;
    TaskCompletionSource? credit;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position
    {
        get => Interlocked.Read(ref position);
        set => throw new NotSupportedException();
    }

    public void Report(UploadFileProgressReport value)
    {
        lock (gate)
        {
            acknowledged = Math.Max(acknowledged, (long)value.TotalBytesUploaded);
            if (position - acknowledged < Window / 2)
            {
                credit?.TrySetResult();
                credit = null;
            }
            long now = Environment.TickCount64;
            if (now - lastUi >= 200)
            {
                lastUi = now;
                progress.Report((acknowledged, Length));
            }
        }
    }

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        Task? wait = null;
        lock (gate)
        {
            if (position - acknowledged >= Window)
                wait = (credit ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        try
        {
            if (wait != null)
                await wait.WaitAsync(TimeSpan.FromSeconds(30), stop).ConfigureAwait(false);
            if (stop.IsCancellationRequested)
                return 0;
            int n = await source.ReadAsync(buffer, stop).ConfigureAwait(false);
            Interlocked.Add(ref position, n);
            return n;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken ct
    ) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
