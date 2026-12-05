using System.Text.Json;

namespace RelayDesk;

internal sealed class RdpAgentWindow : ApplicationContext
{
    internal sealed record Options(
        Guid Session,
        string Mode,
        string? Workspace,
        Guid? Device,
        string? Host,
        int Port,
        string? Account,
        string? CertificateSha256
    );

    internal static RdpAgentWindow Open(string json)
    {
        var o = JsonSerializer.Deserialize<Options>(
            json,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        ) ?? throw new ArgumentException("세션 옵션이 없다.");
        if (o.Session == Guid.Empty || o.Mode is not ("observe" or "control"))
            throw new ArgumentException("세션 ID와 권한을 확인해야 한다.");
        if (
            o.CertificateSha256 != null
            && (o.CertificateSha256.Length != 64 || !o.CertificateSha256.All(Uri.IsHexDigit))
        )
            throw new ArgumentException("서버 인증서 SHA-256 지문 형식이 잘못됐다.");
        Device d;
        if (o.Device is Guid id)
        {
            var store = new WorkspaceStore(
                o.Workspace
                    ?? Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "RelayDesk"
                    )
            );
            d = store.Load().Devices.Single(x => x.Id == id && x.Supports(ViewKind.Desktop));
        }
        else
        {
            if (
                string.IsNullOrWhiteSpace(o.Host)
                || string.IsNullOrWhiteSpace(o.Account)
                || o.Port is < 1 or > 65535
            )
                throw new ArgumentException("RDP 주소, 계정 또는 포트를 확인해야 한다.");
            d = new Device
            {
                Name = o.Host,
                Address = o.Host,
                RdpPort = o.Port,
                RdpUser = o.Account,
            };
        }
        var password = Environment.GetEnvironmentVariable("RELAYDESK_AGENT_PASSWORD");
        Environment.SetEnvironmentVariable("RELAYDESK_AGENT_PASSWORD", null);
        password ??= o.Device.HasValue ? Vault.Read(d.Credential("rdp")) : null;
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("RDP 자격 증명이 필요하다.");
        return new RdpAgentWindow(o, d, password);
    }

    // The hidden control is only a Windows message dispatcher. No form is shown or activated.
    sealed class Dispatcher : Control
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.Parent = new IntPtr(-3); // HWND_MESSAGE
                return parameters;
            }
        }
    }

    readonly Dispatcher dispatcher = new();
    readonly CancellationTokenSource stop = new();
    readonly AgentRdpConnection connection = new();
    RdpAgentBridge? bridge;
    bool disposed;

    RdpAgentWindow(Options o, Device device, string password)
    {
        _ = dispatcher.Handle;
        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await connection.Run(
                    device,
                    password,
                    o.CertificateSha256,
                    () =>
                    {
                        bridge = new(
                            dispatcher,
                            device,
                            () => connection.Size,
                            connection.Capture,
                            o.Mode == "control" ? connection.Input : null,
                            _ => Stop(),
                            o.Session
                        );
                    },
                    stop.Token
                );
            }
            catch (Exception ex)
                when (stop.IsCancellationRequested
                    && ex is OperationCanceledException or IOException or ObjectDisposedException
                ) { }
            catch (Exception ex)
            {
                Errors.Record("AI RDP 연결", ex);
                Environment.ExitCode =
                    ex is System.Security.Authentication.AuthenticationException ? 2 : 1;
            }
            finally
            {
                bridge?.Dispose();
                bridge = null;
                ExitThread();
            }
        });
    }

    void Stop()
    {
        stop.Cancel();
        connection.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            Stop();
            stop.Dispose();
            dispatcher.Dispose();
        }
        base.Dispose(disposing);
    }
}
