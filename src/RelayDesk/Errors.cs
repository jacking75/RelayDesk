using System.ComponentModel;
using System.Net.Sockets;
using System.Text;
using Renci.SshNet.Common;

namespace RelayDesk;

internal static class Errors
{
    static readonly object Gate = new();
    static bool showing;
    const long MaxBytes = 512 * 1024;
    public static string LogDirectory { get; set; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RelayDesk",
            "logs"
        );

    public static string Describe(Exception error) =>
        error switch
        {
            SshAuthenticationException =>
                "SSH 인증에 실패했다. 계정과 비밀번호 또는 개인 키를 확인한 뒤 다시 연결할 수 있다.",
            SftpPermissionDeniedException =>
                "원격 서버가 접근을 거부했다. 해당 경로의 읽기·쓰기 권한을 확인해야 한다.",
            SftpPathNotFoundException =>
                "원격 경로를 찾을 수 없다. 상위 폴더를 새로 고쳐 경로를 확인할 수 있다.",
            SshOperationTimeoutException or TimeoutException =>
                "응답 시간이 초과됐다. 네트워크 상태와 서비스 포트를 확인한 뒤 다시 시도할 수 있다.",
            SocketException or SshConnectionException =>
                "서버에 연결할 수 없다. 호스트 주소, 포트, 서비스 상태를 확인해야 한다.",
            UnauthorizedAccessException =>
                "파일에 접근할 권한이 없다. 접근 가능한 경로를 선택해야 한다.",
            System.Text.Json.JsonException =>
                "작업 공간 JSON을 읽을 수 없다. workspace.json을 백업하고 마지막 정상 사본에서 복원해야 한다.",
            _ => error.GetBaseException().Message,
        };

    public static string Record(string operation, Exception error)
    {
        // Only exception types, native error codes and stack frames are logged. Server responses,
        // command text, credential material and file contents never enter the diagnostic file.
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDirectory);
                var path = Path.Combine(LogDirectory, "errors.log");
                if (File.Exists(path) && new FileInfo(path).Length >= MaxBytes)
                    File.Move(path, path + ".1", true);
                var entry = new StringBuilder()
                    .Append(DateTimeOffset.Now.ToString("O"))
                    .Append("  ")
                    .AppendLine(operation);
                for (Exception? e = error; e != null; e = e.InnerException)
                {
                    entry
                        .Append(e.GetType().FullName)
                        .Append(" 0x")
                        .Append(e.HResult.ToString("X8"));
                    if (e is Win32Exception native)
                        entry.Append(" Win32=").Append(native.NativeErrorCode);
                    entry.AppendLine().AppendLine(e.StackTrace);
                }
                File.AppendAllText(path, entry.ToString());
                return path;
            }
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            )
        {
            return "";
        }
    }

    public static void Show(IWin32Window? owner, string operation, Exception error)
    {
        if (error is OperationCanceledException)
            return;
        string log = Record(operation, error);
        if (showing)
            return;
        showing = true;
        try
        {
            string detail = Describe(error);
            if (log.Length > 0)
                detail += "\n\n진단 로그\n" + log;
            MessageBox.Show(
                owner,
                detail,
                "RelayDesk · " + operation,
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning
            );
        }
        finally
        {
            showing = false;
        }
    }

    public static string Status(string operation, Exception error)
    {
        if (error is OperationCanceledException)
            return "취소됨";
        Record(operation, error);
        return operation + " · " + Describe(error);
    }

    public static void Install()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            Show(Form.ActiveForm, "화면 작업 실패", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Record("프로세스 종료", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Record("백그라운드 작업 실패", e.Exception);
            e.SetObserved();
        };
    }
}
