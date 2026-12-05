using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RelayDesk;

internal static class Vault
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags,
            Type;
        public string TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist,
            AttributeCount;
        public IntPtr Attributes,
            Alias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint flags, out IntPtr result);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential value, uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    public static string? Read(string target)
    {
        if (!CredReadW(target, 1, 0, out var result))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 1168)
                return null;
            throw new Win32Exception(error);
        }
        try
        {
            var item = Marshal.PtrToStructure<Credential>(result);
            return Marshal.PtrToStringUni(item.Blob, checked((int)item.BlobSize / 2));
        }
        finally
        {
            CredFree(result);
        }
    }

    public static void Write(string target, string user, string secret)
    {
        var blob = Marshal.StringToCoTaskMemUni(secret);
        try
        {
            var item = new Credential
            {
                Type = 1,
                TargetName = target,
                UserName = user,
                Blob = blob,
                BlobSize = (uint)Encoding.Unicode.GetByteCount(secret),
                Persist = 2,
            };
            if (!CredWriteW(ref item, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    public static void Delete(string target)
    {
        if (!CredDeleteW(target, 1, 0) && Marshal.GetLastWin32Error() != 1168)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}

internal sealed class SshAccess(MainWindow window)
{
    // A handshake can call back on the receive thread. All trust decisions and profile writes belong to the UI thread.
    private async Task<T> Connect<T>(
        Device device,
        Func<ConnectionInfo, T> factory,
        CancellationToken token
    )
        where T : BaseClient
    {
        token.ThrowIfCancellationRequested();
        var secret = Vault.Read(device.Credential("ssh"));
        if (secret == null && device.KeyPath.Length == 0)
        {
            secret = await window.InvokeAsync(() => Dialogs.Secret(window, device), token);
            if (secret == null)
                throw new OperationCanceledException("인증을 취소했다.");
        }
        using PrivateKeyFile? key =
            device.KeyPath.Length == 0 ? null : new PrivateKeyFile(device.KeyPath, secret);
        using AuthenticationMethod auth =
            key == null
                ? new PasswordAuthenticationMethod(device.SshUser, secret!)
                : new PrivateKeyAuthenticationMethod(device.SshUser, key);
        var info = new ConnectionInfo(device.Address, device.SshPort!.Value, device.SshUser, auth)
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        var client = factory(info);
        void Verify(object? sender, HostKeyEventArgs e)
        {
            e.CanTrust = false;
            if (token.IsCancellationRequested || window.IsDisposed)
                return;
            string fingerprint =
                "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = window
                .InvokeAsync(() => window.Trust(device, fingerprint, e.HostKeyName), token)
                .GetAwaiter()
                .GetResult();
        }
        client.HostKeyReceived += Verify;
        try
        {
            await client.ConnectAsync(token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
        finally
        {
            client.HostKeyReceived -= Verify;
        }
    }

    public Task<SshClient> Shell(Device d, CancellationToken ct) =>
        Connect(d, i => new SshClient(i), ct);

    public Task<SftpClient> Files(Device d, CancellationToken ct) =>
        Connect(d, i => new SftpClient(i) { OperationTimeout = TimeSpan.FromSeconds(30) }, ct);
}
