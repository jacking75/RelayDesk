using System.Drawing.Imaging;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Rdp = Devolutions.IronRdp;

namespace RelayDesk;

// Owns one outbound RDP connection. Decoding, snapshots and input preparation run on the
// worker's message loop. The connection has no clipboard, drive or local input redirection.
internal sealed class AgentRdpConnection : IDisposable
{
    readonly TcpClient tcp = new();
    readonly Rdp.InputDatabase inputState = Rdp.InputDatabase.New();
    SslStream? tls;
    Rdp.Framed<SslStream>? wire;
    Rdp.DecodedImage? image;
    public Size Size => image == null ? Size.Empty : new(image.Width, image.Height);

    public async Task Run(
        Device device,
        string password,
        string? pin,
        Action ready,
        CancellationToken stop
    )
    {
        var account = device.RdpUser.Split('\\', 2);
        var builder = Rdp.ConfigBuilder.New();
        builder.WithUsernameAndPassword(account[^1], password);
        if (account.Length == 2)
            builder.Domain = account[0];
        builder.EnableCredssp = true;
        builder.EnableTls = false; // Require NLA. CredSSP still runs inside authenticated TLS.
        builder.ClientName = "RelayDesk";
        builder.ClientDir = @"C:\";
        builder.SetDesktopSize(720, 1024);
        builder.PerformanceFlags = Rdp.PerformanceFlags.NewDefault();
        await tcp.ConnectAsync(device.Address, device.RdpPort!.Value, stop);
        var connector = Rdp.ClientConnector.New(
            builder.Build(),
            tcp.Client.LocalEndPoint!.ToString()!
        );
        var stream = tcp.GetStream();
        var negotiation = new Rdp.Framed<NetworkStream>(stream);
        using var buffer = Rdp.WriteBuf.New();
        while (!connector.ShouldPerformSecurityUpgrade())
            await Rdp.Connection.SingleSequenceStep(connector, buffer, negotiation, stop);

        tls = new SslStream(stream, false, (_, cert, _, errors) =>
            cert != null
            && (
                pin == null
                    ? errors == SslPolicyErrors.None
                    : string.Equals(
                        cert.GetCertHashString(HashAlgorithmName.SHA256),
                        pin,
                        StringComparison.OrdinalIgnoreCase
                    )
            )
        );
        await tls.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions { TargetHost = device.Address },
            stop
        );
        wire = new Rdp.Framed<SslStream>(tls);
        connector.MarkSecurityUpgradeAsDone();
        if (!connector.ShouldPerformCredssp())
            throw new AuthenticationException("서버가 NLA를 협상하지 않았다.");
        await Authenticate(
            connector,
            device.Address,
            tls.RemoteCertificate!.GetPublicKey(),
            wire,
            buffer,
            stop
        );
        while (!connector.DynState.IsTerminal())
            await Rdp.Connection.SingleSequenceStep(connector, buffer, wire, stop);
        var state = connector.ConsumeAndCastToClientConnectorState();
        if (state.EnumType != Rdp.ClientConnectorStateType.Connected)
            throw new IOException("지정한 RDP 서버에 연결할 수 없다.");
        using var result = state.GetConnectedResult();
        var size = result.DesktopSize;
        if (size.Width == 0 || size.Height == 0 || (long)size.Width * size.Height > 16777216)
            throw new IOException("캡처 가능한 RDP 해상도를 초과했다.");
        using var pixels = Rdp.DecodedImage.New(Rdp.PixelFormat.BgrX32, size.Width, size.Height);
        using var stage = Rdp.ActiveStage.New(result);
        image = pixels;
        bool started = false;
        try
        {
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                var (action, payload) = await wire.ReadPdu(stop);
                using var outputs = stage.Process(pixels, action, payload);
                while (!outputs.IsEmpty())
                {
                    using var output = outputs.Next()!;
                    switch (output.EnumType)
                    {
                        case Rdp.ActiveStageOutputType.GraphicsUpdate when !started:
                            started = true;
                            ready();
                            break;
                        case Rdp.ActiveStageOutputType.ResponseFrame:
                            using (var frame = output.ResponseFrame)
                                await wire.Write(Rdp.Utils.VecU8ToByte(frame));
                            break;
                        case Rdp.ActiveStageOutputType.Terminate:
                        case Rdp.ActiveStageOutputType.DeactivateAll:
                        case Rdp.ActiveStageOutputType.ServerRedirection:
                            return;
                    }
                }
                // Allow pending UI messages (including pipe commands) during a burst of graphics PDUs.
                await Task.Yield();
            }
        }
        finally
        {
            image = null;
        }
    }

    static async Task Authenticate(
        Rdp.ClientConnector connector,
        string host,
        byte[] publicKey,
        Rdp.Framed<SslStream> wire,
        Rdp.WriteBuf buffer,
        CancellationToken stop
    )
    {
        var init = Rdp.CredsspSequence.Init(
            connector,
            host,
            publicKey,
            Rdp.CredsspPackage.Ntlm,
            null
        );
        var sequence = init.GetCredsspSequence();
        var request = init.GetTsRequest();
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            Rdp.ClientState clientState;
            using (var generator = sequence.ProcessTsRequest(request))
            {
                var state = generator.Start();
                if (!state.IsCompleted())
                    throw new AuthenticationException(
                        "이 계정에는 지원하지 않는 추가 인증이 필요하다."
                    );
                clientState = state.ClientStateIfCompleted;
            }
            buffer.Clear();
            var written = sequence.HandleProcessResult(clientState, buffer);
            if (written.Size.IsSome())
                await wire.Write(buffer);
            var hint = sequence.NextPduHint();
            if (hint == null)
                return;
            var pdu = await wire.ReadByHint(hint, stop);
            request = sequence.DecodeServerMessage(pdu);
            if (request == null)
                return;
        }
    }

    public Bitmap Capture()
    {
        var source = image ?? throw new IOException("RDP 세션이 종료됐다.");
        int length = checked(source.Width * source.Height * 4);
        if (source.DataSize != (nuint)length)
            throw new IOException("RDP 비트맵 크기가 일치하지 않는다.");
        var bytes = new byte[length];
        source.FillData(bytes);
        var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppRgb);
        try
        {
            var data = bitmap.LockBits(
                new Rectangle(Point.Empty, bitmap.Size),
                ImageLockMode.WriteOnly,
                bitmap.PixelFormat
            );
            try
            {
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public async Task Input(string action, string value, Point at, CancellationToken stop)
    {
        if (image == null || wire == null)
            throw new IOException("RDP 세션이 종료됐다.");
        stop.ThrowIfCancellationRequested();
        using var bytes = new MemoryStream();
        void Add(Rdp.Operation operation)
        {
            var events = inputState.Apply(operation);
            using var frame = events.Encode();
            bytes.Write(Rdp.Utils.VecU8ToByte(frame));
        }
        switch (action)
        {
            case "click":
                if (!new Rectangle(Point.Empty, Size).Contains(at))
                    throw new ArgumentOutOfRangeException(nameof(at));
                Add(Rdp.MousePosition.New((ushort)at.X, (ushort)at.Y).AsMoveOperation());
                var button = Rdp.MouseButton.New(Rdp.MouseButtonType.Left);
                Add(button.AsOperationMouseButtonPressed());
                Add(button.AsOperationMouseButtonReleased());
                break;
            case "text":
                foreach (var rune in value.EnumerateRunes())
                {
                    var key = Rdp.Char.New((uint)rune.Value);
                    Add(key.AsOperationUnicodeKeyPressed());
                    Add(key.AsOperationUnicodeKeyReleased());
                }
                break;
            case "key":
                ushort scan = value switch
                {
                    "Enter" => 0x1c,
                    "Escape" => 1,
                    "Tab" => 0x0f,
                    "Backspace" => 0x0e,
                    "Space" => 0x39,
                    "Left" => 0xe04b,
                    "Up" => 0xe048,
                    "Right" => 0xe04d,
                    "Down" => 0xe050,
                    _ => throw new ArgumentException("지원하지 않는 키다."),
                };
                var code = Rdp.Scancode.FromU8(scan > 255, (byte)scan);
                Add(code.AsOperationKeyPressed());
                Add(code.AsOperationKeyReleased());
                break;
            default:
                throw new ArgumentException("지원하지 않는 입력이다.");
        }
        await wire.Write(bytes.ToArray());
    }

    public void Dispose()
    {
        tcp.Dispose();
        tls?.Dispose();
    }
}
