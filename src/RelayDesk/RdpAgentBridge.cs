using System.Drawing.Imaging;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace RelayDesk;

// One current-user pipe and one outstanding request for this particular login.
// A new grant always has a new name, including after a reconnect or manual takeover.
internal sealed class RdpAgentBridge : IDisposable
{
    internal static string Prefix => $"RelayDesk.Rdp.{WindowsIdentity.GetCurrent().User!.Value}.";
    readonly Control owner;
    readonly Action<RdpAgentBridge> endSession;
    readonly Device device;
    readonly CancellationTokenSource lifetime = new();
    readonly NamedPipeServerStream pipe;
    readonly Func<Size> geometry;
    readonly Func<Bitmap> capture;
    readonly Func<string, string, Point, CancellationToken, Task>? input;
    Guid? lastFrame;
    long capturedAt;
    Size capturedSize;
    int generation;
    public Guid Id { get; }

    public RdpAgentBridge(
        Control owner,
        Device device,
        Func<Size> geometry,
        Func<Bitmap> capture,
        Func<string, string, Point, CancellationToken, Task>? input,
        Action<RdpAgentBridge> endSession,
        Guid id
    )
    {
        this.owner = owner;
        this.device = device;
        this.endSession = endSession;
        this.geometry = geometry;
        this.capture = capture;
        this.input = input;
        Id = id;
        pipe = new NamedPipeServerStream(
            Prefix + Id.ToString("N"),
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance
        );
        _ = Serve(lifetime.Token);
    }

    async Task Serve(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    var token = timeout.Token;
                    // The client writes one bounded ASCII line; non-ASCII text travels as UTF-8/base64.
                    var buffer = new byte[1024];
                    int n = 0;
                    while (n < buffer.Length && Array.IndexOf(buffer, (byte)10, 0, n) < 0)
                    {
                        int read = await pipe.ReadAsync(buffer.AsMemory(n), token)
                            .ConfigureAwait(false);
                        if (read == 0)
                            break;
                        n += read;
                    }
                    string answer;
                    bool ending = false;
                    try
                    {
                        int end = Array.IndexOf(buffer, (byte)10, 0, n);
                        if (end < 0)
                            throw new InvalidDataException("요청 길이 또는 형식 오류");
                        string command = Encoding.ASCII.GetString(buffer, 0, end).TrimEnd('\r');
                        ending = command == "end";
                        answer = await owner
                            .InvokeAsync(async ct => await Dispatch(command, ct), token)
                            .ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        answer =
                            "error|"
                            + (
                                ex is OperationCanceledException
                                    ? "응답 시간 초과. 현재 화면을 다시 확인해야 한다."
                                    : ex.GetBaseException()
                                        .Message.Replace('\n', ' ')
                                        .Replace('\r', ' ')
                            );
                    }
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 16384, true);
                    using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    writeTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                    await writer
                        .WriteLineAsync(answer.AsMemory(), writeTimeout.Token)
                        .ConfigureAwait(false);
                    await writer.FlushAsync(writeTimeout.Token).ConfigureAwait(false);
                    if (ending && answer == "ok|end")
                        await owner.InvokeAsync(() => endSession(this), stop).ConfigureAwait(false);
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                finally
                {
                    if (!stop.IsCancellationRequested && pipe.IsConnected)
                        pipe.Disconnect();
                }
            }
        }
        catch (Exception ex)
            when (stop.IsCancellationRequested
                && ex is OperationCanceledException or IOException or ObjectDisposedException
            ) { }
        catch (Exception ex)
        {
            Errors.Record("RDP 에이전트 파이프", ex);
        }
    }

    async Task<string> Dispatch(string command, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (lifetime.IsCancellationRequested)
            throw new IOException("RDP 세션이 종료됐다.");
        if (command == "info")
            return "ok|"
                + JsonSerializer.Serialize(
                    new
                    {
                        session = Id,
                        device = device.Id,
                        name = device.Name,
                        host = device.Address,
                        account = device.RdpUser,
                        port = device.RdpPort,
                        mode = input != null ? "control" : "observe",
                    }
                );
        if (command == "end")
        {
            // Flush the acknowledgement before the UI tears down the pipe.
            return "ok|end";
        }
        if (command == "status")
            return input != null ? "ok|control" : "ok|observe";
        if (command == "snapshot")
        {
            InvalidateFrame();
            int epoch = generation;
            var size = geometry();
            using var bitmap = capture();
            string png = await Task.Run(() => Encode(bitmap), token);
            token.ThrowIfCancellationRequested();
            if (epoch != generation || geometry() != size)
                throw new IOException("RDP 화면 크기가 바뀌었다. 다시 확인해야 한다.");
            lastFrame = Guid.NewGuid();
            capturedSize = size;
            capturedAt = Environment.TickCount64;
            return $"image|{lastFrame:N}|{bitmap.Width}|{bitmap.Height}|{png}";
        }
        var args = command.Split('|');
        if (input == null || args[0] is not ("click" or "text" or "key"))
            throw new InvalidOperationException("이 세션에서는 해당 동작을 허용하지 않는다.");
        if (
            args.Length < 3
            || !Guid.TryParseExact(args[1], "N", out var ticket)
            || lastFrame != ticket
            || Environment.TickCount64 - capturedAt > 60000
            || geometry() != capturedSize
        )
            throw new InvalidOperationException("이 세션의 새 화면을 확인한 뒤 입력해야 한다.");
        InvalidateFrame();
        Point at = default;
        string value = args[2];
        switch (args[0])
        {
            case "click"
                when args.Length == 4
                    && int.TryParse(value, out int x)
                    && int.TryParse(args[3], out int y):
                at = new Point(x, y);
                break;
            case "text" when args.Length == 3:
                value = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value));
                if (value.Length is < 1 or > 128 || value.Any(char.IsControl))
                    throw new ArgumentException("텍스트는 제어 문자 없이 1~128자여야 한다.");
                break;
            case "key" when args.Length == 3:
                break;
            default:
                throw new ArgumentException("입력 형식을 확인해야 한다.");
        }
        await input(args[0], value, at, token);
        return "ok|sent";
    }

    static string Encode(Bitmap image)
    {
        using var output = new MemoryStream();
        image.Save(output, ImageFormat.Png);
        if (output.Length > 12 * 1024 * 1024)
            throw new IOException("RDP 창 크기를 줄여야 한다.");
        return Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
    }

    internal void InvalidateFrame()
    {
        generation++;
        lastFrame = null;
    }

    public void Dispose()
    {
        lifetime.Cancel();
        InvalidateFrame();
        pipe.Dispose();
        lifetime.Dispose();
    }
}
