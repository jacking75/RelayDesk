using System.IO.Pipes;
using System.Text;
using RelayDesk;

internal static partial class Checks
{
    static async Task RdpAgentChecks(Form form, Device device)
    {
        Guid id = Guid.NewGuid();
        var size = new Size(12, 8);
        Bitmap Capture()
        {
            var bitmap = new Bitmap(size.Width, size.Height);
            bitmap.SetPixel(1, 1, Color.White);
            return bitmap;
        }
        async Task<string> Request(string command)
        {
            using var client = new NamedPipeClientStream(
                ".",
                RdpAgentBridge.Prefix + id.ToString("N"),
                PipeDirection.InOut,
                PipeOptions.Asynchronous
            );
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(deadline.Token);
            await client.WriteAsync(Encoding.ASCII.GetBytes(command + "\n"), deadline.Token);
            using var reader = new StreamReader(client);
            return await reader.ReadLineAsync(deadline.Token) ?? "";
        }
        using (
            var observe = new RdpAgentBridge(form, device, () => size, Capture, null, _ => { }, id)
        )
        {
            Check(
                "agent discovery binds device and observe permission",
                (await Request("info")).Contains(device.Id.ToString())
                    && await Request("status") == "ok|observe"
            );
            var parts = (await Request("snapshot")).Split('|');
            using var bytes = new MemoryStream(Convert.FromBase64String(parts[4]));
            using var image = new Bitmap(bytes);
            Check(
                "snapshot returns actual PNG pixels",
                image.Size == size && image.GetPixel(1, 1).ToArgb() == Color.White.ToArgb()
            );
            Check(
                "observe rejects input with its own frame",
                (await Request($"click|{parts[1]}|1|1")).StartsWith("error|")
            );
        }
        using var stale = new NamedPipeClientStream(
            ".",
            RdpAgentBridge.Prefix + id.ToString("N"),
            PipeDirection.InOut,
            PipeOptions.Asynchronous
        );
        try
        {
            await stale.ConnectAsync(100);
            Check("revoked endpoint is gone", false);
        }
        catch (TimeoutException)
        {
            Check("revoked endpoint is gone", true);
        }

        id = Guid.NewGuid();
        var inputs = new List<string>();
        Task Input(string op, string value, Point at, CancellationToken token)
        {
            inputs.Add(op + value);
            return Task.CompletedTask;
        }
        using var control = new RdpAgentBridge(
            form,
            device,
            () => size,
            Capture,
            Input,
            _ => { },
            id
        );
        async Task<string> Frame() => (await Request("snapshot")).Split('|')[1];
        Check(
            "new control session rejects foreign frame",
            (await Request($"click|{Guid.NewGuid():N}|1|2")).StartsWith("error|")
        );
        string ticket = await Frame();
        string text = $"text|{ticket}|" + Convert.ToBase64String(Encoding.UTF8.GetBytes("한글"));
        Check(
            "Unicode input consumes exactly one frame",
            await Request(text) == "ok|sent"
                && (await Request(text)).StartsWith("error|")
                && inputs.SequenceEqual(["text한글"])
        );
        ticket = await Frame();
        size = new(24, 16);
        Check(
            "resize invalidates pending input",
            (await Request($"click|{ticket}|1|2")).StartsWith("error|") && inputs.Count == 1
        );
    }
}
