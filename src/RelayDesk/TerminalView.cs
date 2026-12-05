using System.Text;
using System.Threading.Channels;
using Renci.SshNet;

namespace RelayDesk;

internal sealed class TerminalCanvas : Control
{
    public readonly TerminalBuffer Buffer = new(80, 24);
    public event Action<string>? Input;
    public event Action? GridResized;
    int cellWidth = 9,
        cellHeight = 18,
        offset;
    Point? anchor,
        end;
    int dirtyStart = int.MaxValue,
        dirtyEnd = -1;

    public TerminalCanvas()
    {
        Dock = DockStyle.Fill;
        TabStop = true;
        ImeMode = ImeMode.On;
        Font = new Font("Consolas", 11);
        SetStyle(
            ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.Selectable,
            true
        );
        BackColor = TerminalBuffer.DefaultBack;
        ForeColor = TerminalBuffer.DefaultFore;
        Buffer.Dirty += (a, b) =>
        {
            dirtyStart = Math.Min(a, dirtyStart);
            dirtyEnd = Math.Max(b, dirtyEnd);
        };
        Buffer.Reply += s => Input?.Invoke(s);
    }

    public void Receive(ReadOnlySpan<char> chunk)
    {
        Buffer.Feed(chunk);
        if (dirtyEnd < 0)
            return;
        if (Visible)
        {
            if (offset > 0)
                Invalidate();
            else
                Invalidate(
                    new Rectangle(
                        0,
                        dirtyStart * cellHeight,
                        Width,
                        (dirtyEnd - dirtyStart + 1) * cellHeight
                    )
                );
        }
        dirtyStart = int.MaxValue;
        dirtyEnd = -1;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Buffer == null || Width < 1 || Height < 1)
            return;
        cellWidth = Math.Max(
            1,
            TextRenderer.MeasureText("M", Font, Size.Empty, TextFormatFlags.NoPadding).Width
        );
        cellHeight = Font.Height + 1;
        int cols = Math.Clamp(Width / cellWidth, 2, 600),
            rows = Math.Clamp(Height / cellHeight, 2, 300);
        if (cols != Buffer.Cols || rows != Buffer.Rows)
        {
            Buffer.Resize(cols, rows);
            offset = 0;
            anchor = end = null;
            GridResized?.Invoke();
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var lines = Buffer.View(offset);
        int first = Math.Max(0, e.ClipRectangle.Top / cellHeight);
        for (
            int y = first;
            y < Math.Min(lines.Length, e.ClipRectangle.Bottom / cellHeight + 1);
            y++
        )
        {
            var line = lines[y];
            for (int x = 0; x < Math.Min(line.Length, Buffer.Cols); x++)
            {
                var cell = line[x];
                if (cell.WideTail)
                    continue;
                var box = new Rectangle(
                    x * cellWidth,
                    y * cellHeight,
                    cellWidth * (x + 1 < line.Length && line[x + 1].WideTail ? 2 : 1),
                    cellHeight
                );
                var back = Selected(x, y) ? Ui.Accent : cell.Back;
                if (!back.IsEmpty && back != BackColor)
                {
                    using var brush = new SolidBrush(back);
                    e.Graphics.FillRectangle(brush, box);
                }
                if (cell.Text != null)
                    TextRenderer.DrawText(
                        e.Graphics,
                        cell.Text,
                        Font,
                        box,
                        cell.Fore,
                        TextFormatFlags.NoPadding
                            | TextFormatFlags.NoPrefix
                            | TextFormatFlags.SingleLine
                    );
            }
        }
        if (Focused && Buffer.CursorVisible && offset == 0)
            e.Graphics.DrawLine(
                Pens.LightGreen,
                Buffer.CursorX * cellWidth,
                (Buffer.CursorY + 1) * cellHeight - 2,
                (Buffer.CursorX + 1) * cellWidth - 1,
                (Buffer.CursorY + 1) * cellHeight - 2
            );
    }

    Point At(Point p) =>
        new(
            Math.Clamp(p.X / cellWidth, 0, Buffer.Cols - 1),
            Math.Clamp(p.Y / cellHeight, 0, Buffer.Rows - 1)
        );

    int Index(Point p) => p.Y * Buffer.Cols + p.X;

    bool Selected(int x, int y) =>
        anchor is { } a
        && end is { } b
        && Index(new(x, y)) >= Math.Min(Index(a), Index(b))
        && Index(new(x, y)) <= Math.Max(Index(a), Index(b));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        anchor = At(e.Location);
        end = null;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button == MouseButtons.Left && anchor != null)
        {
            end = At(e.Location);
            Invalidate();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        offset = Math.Clamp(offset - Math.Sign(e.Delta) * 3, 0, Buffer.HistoryCount);
        anchor = end = null;
        Invalidate();
    }

    void Copy()
    {
        if (anchor == null || end == null)
            return;
        var lines = Buffer.View(offset);
        List<string> rows = [];
        for (int y = 0; y < lines.Length; y++)
        {
            var s = new StringBuilder();
            bool any = false;
            for (int x = 0; x < Math.Min(lines[y].Length, Buffer.Cols); x++)
                if (Selected(x, y))
                {
                    any = true;
                    var c = lines[y][x];
                    if (!c.WideTail)
                        s.Append(c.Text ?? " ");
                }
            if (any)
                rows.Add(s.ToString().TrimEnd());
        }
        var value = string.Join(Environment.NewLine, rows);
        if (value.Length > 0)
            Clipboard.SetText(value);
    }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Control && e.Shift && e.KeyCode == Keys.C)
        {
            Copy();
            e.SuppressKeyPress = true;
            return;
        }
        if ((e.Control && e.Shift && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
        {
            string value = Clipboard.GetText();
            if (value.Length <= 1_048_576)
                Input?.Invoke(Buffer.BracketedPaste ? "\x1b[200~" + value + "\x1b[201~" : value);
            e.SuppressKeyPress = true;
            return;
        }
        string arrow = Buffer.ApplicationCursor ? "\x1bO" : "\x1b[";
        string? seq = e.KeyCode switch
        {
            Keys.Up => arrow + "A",
            Keys.Down => arrow + "B",
            Keys.Right => arrow + "C",
            Keys.Left => arrow + "D",
            Keys.Home => arrow + "H",
            Keys.End => arrow + "F",
            Keys.PageUp => "\x1b[5~",
            Keys.PageDown => "\x1b[6~",
            Keys.Insert => "\x1b[2~",
            Keys.Delete => "\x1b[3~",
            Keys.Back => "\x7f",
            Keys.Enter => "\r",
            Keys.Escape => "\x1b",
            Keys.Tab => e.Shift ? "\x1b[Z" : "\t",
            >= Keys.F1 and <= Keys.F4 => "\x1bO" + (char)('P' + e.KeyCode - Keys.F1),
            >= Keys.F5 and <= Keys.F12 => "\x1b["
                + new[] { 15, 17, 18, 19, 20, 21, 23, 24 }[e.KeyCode - Keys.F5]
                + "~",
            _ when e.Control && !e.Alt && e.KeyCode is >= Keys.A and <= Keys.Z => (
                (char)(e.KeyCode - Keys.A + 1)
            ).ToString(),
            _ => null,
        };
        if (seq != null)
        {
            Input?.Invoke(seq);
            e.SuppressKeyPress = true;
        }
        else
            base.OnKeyDown(e);
        if (offset != 0)
        {
            offset = 0;
            Invalidate();
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        Input?.Invoke(((ModifierKeys & Keys.Alt) != 0 ? "\x1b" : "") + e.KeyChar);
        e.Handled = true;
    }

    // An IME may emit WM_IME_CHAR instead of the ordinary translated WM_CHAR.
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0286)
        {
            Input?.Invoke(((char)m.WParam).ToString());
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }
}

internal sealed class TerminalView : Panel
{
    readonly TerminalCanvas canvas = new();
    readonly Device device;
    readonly SshAccess access;
    readonly Label state = Ui.Label("미연결");
    readonly TextBox command = new()
    {
        Dock = DockStyle.Fill,
        PlaceholderText = "명령 편집",
        MaxLength = 4096,
    };
    readonly CheckBox favorite = new() { Text = "즐겨찾기", AutoSize = true };
    readonly Action<string, bool> remember;
    readonly Action changed;
    CancellationTokenSource? lifetime;

    sealed record WriteRequest(string? Text, Size Cells = default, Size Pixels = default);

    Channel<WriteRequest>? writer;
    string? pendingDirectoryCommand;
    ShellStream? shell;
    public string? Cwd { get; private set; }
    public bool Connected => shell != null;
    internal Task SessionEnded { get; private set; } = Task.CompletedTask;
    public event Action<string>? FolderChanged;

    public TerminalView(
        Device device,
        SshAccess access,
        Action<string, bool> remember,
        Action history,
        Action files,
        Action changed
    )
    {
        this.device = device;
        this.access = access;
        this.remember = remember;
        this.changed = changed;
        Dock = DockStyle.Fill;
        var bar = Ui.Bar();
        bar.WrapContents = true;
        bar.Controls.AddRange([
            Ui.Label("SSH 터미널", true),
            state,
            Ui.Button("연결", () => Start()),
            Ui.Button("연결 해제", Stop),
            Ui.Button("명령 기록", history),
        ]);
        if (device.Supports(ViewKind.Files))
            bar.Controls.Add(Ui.Button("파일 탐색기", files));
        var editor = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 37,
            Padding = new Padding(5),
        };
        var actions = Ui.Bar(DockStyle.Right);
        actions.Controls.AddRange([favorite, Ui.Button("기록 저장", () =>
            {
                if (command.Text.Trim().Length > 0)
                {
                    remember(command.Text, favorite.Checked);
                    state.Text = "명령 저장됨";
                }
            }), Ui.Button("실행", RunCommand)]);
        editor.Controls.Add(command);
        editor.Controls.Add(actions);
        Controls.Add(canvas);
        Controls.Add(editor);
        Controls.Add(bar);
        canvas.Input += Send;
        canvas.GridResized += () =>
        {
            if (shell != null)
                ResizePty();
        };
        canvas.Buffer.DirectoryReported += p =>
        {
            if (Cwd != p)
            {
                Cwd = p;
                FolderChanged?.Invoke(p);
            }
        };
        canvas.Buffer.CommandFinished += c => remember(c, false);
        command.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                RunCommand();
            }
        };
    }

    public void Edit(string value)
    {
        command.Text = value;
        command.Focus();
        command.SelectionStart = command.TextLength;
    }

    void RunCommand()
    {
        if (shell == null)
        {
            state.Text = "먼저 SSH 연결을 열어야 한다.";
            return;
        }
        Send(command.Text + "\r");
        command.Clear();
        canvas.Focus();
    }

    public void OpenDirectory(string path)
    {
        if (path.Any(char.IsControl))
            throw new InvalidDataException("제어 문자가 있는 경로는 터미널에서 열 수 없다.");
        // Windows SSH may also be configured with cmd.exe. Launch PowerShell explicitly, with the path passed as encoded script data.
        string shellPath =
            path.Length > 3 && path[0] == '/' && char.IsAsciiLetter(path[1]) && path[2] == ':'
                ? path[1..]
                : path;
        string script = "Set-Location -LiteralPath '" + shellPath.Replace("'", "''") + "'";
        string cd = device.EffectiveShell switch
        {
            ShellKind.Posix => "cd -- '" + path.Replace("'", "'\\''") + "'",
            ShellKind.PowerShell => script,
            _ => "powershell.exe -NoLogo -NoExit -EncodedCommand "
                + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
        };
        if (shell == null)
        {
            pendingDirectoryCommand = cd;
            Start();
            return;
        }
        Send(cd + "\r");
    }

    void Send(string value)
    {
        if (writer != null && !writer.Writer.TryWrite(new(value)))
            state.Text = "입력 대기열이 가득 찼다.";
    }

    void ResizePty()
    {
        writer?.Writer.TryWrite(
            new(null, new(canvas.Buffer.Cols, canvas.Buffer.Rows), canvas.ClientSize)
        );
    }

    public void Start()
    {
        if (lifetime != null)
            return;
        Cwd = null;
        var owner = new CancellationTokenSource();
        lifetime = owner;
        state.Text = "연결 중";
        changed();
        SessionEnded = Session(owner);
    }

    async Task Session(CancellationTokenSource owner)
    {
        var token = owner.Token;
        SshClient? client = null;
        ShellStream? stream = null;
        var outgoing = Channel.CreateBounded<WriteRequest>(128);
        Task? input = null,
            receiver = null;
        CancellationTokenRegistration wakeOnCancel = default;
        var stopped = new TaskCompletionSource<Exception?>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        void OnError(object? sender, Renci.SshNet.Common.ExceptionEventArgs e) =>
            stopped.TrySetResult(e.Exception);
        try
        {
            client = await Task.Run(() => access.Shell(device, token), token);
            client.ErrorOccurred += OnError;
            token.ThrowIfCancellationRequested();
            uint cols = (uint)canvas.Buffer.Cols,
                rows = (uint)canvas.Buffer.Rows;
            stream = await Task.Run(
                () => client.CreateShellStream("xterm-256color", cols, rows, 0, 0, 32768),
                token
            );
            token.ThrowIfCancellationRequested();
            shell = stream;
            stream.ErrorOccurred += OnError;
            writer = outgoing;
            ResizePty();
            state.Text = "연결됨";
            changed();
            canvas.Focus();
            if (pendingDirectoryCommand != null)
            {
                Send(pendingDirectoryCommand + "\r");
                pendingDirectoryCommand = null;
            }
            input = Task.Run(
                async () =>
                {
                    var encoder = Encoding.UTF8.GetEncoder();
                    await foreach (var item in outgoing.Reader.ReadAllAsync(token))
                    {
                        if (item.Text == null)
                        {
                            stream.ChangeWindowSize(
                                (uint)item.Cells.Width,
                                (uint)item.Cells.Height,
                                (uint)item.Pixels.Width,
                                (uint)item.Pixels.Height
                            );
                            continue;
                        }
                        byte[] bytes = new byte[Encoding.UTF8.GetMaxByteCount(item.Text.Length)];
                        int size = encoder.GetBytes(item.Text.AsSpan(), bytes, false);
                        if (size > 0)
                        {
                            await stream.WriteAsync(bytes.AsMemory(0, size), token);
                            stream.Flush();
                        }
                    }
                },
                token
            );
            var decoder = Encoding.UTF8.GetDecoder();
            // SSH.NET grows its receive buffer when the renderer falls behind. Apply backpressure on
            // its data callback, after the packet is buffered and outside the library's read lock.
            var drain = new object();
            void WakeReader()
            {
                lock (drain)
                    Monitor.PulseAll(drain);
            }
            stream.DataReceived += (_, _) =>
            {
                lock (drain)
                {
                    while (!token.IsCancellationRequested && stream.Length > 131072)
                        Monitor.Wait(drain);
                }
            };
            wakeOnCancel = token.Register(() =>
            {
                WakeReader();
                stopped.TrySetResult(null);
            });
            receiver = Task.Run(
                () =>
                {
                    byte[] bytes = new byte[32768];
                    char[] chars = new char[32768];
                    while (!token.IsCancellationRequested)
                    {
                        int n = stream.Read(bytes, 0, bytes.Length);
                        WakeReader();
                        if (n == 0)
                            break;
                        int length = decoder.GetChars(bytes, 0, n, chars, 0, false);
                        InvokeAsync(
                                () =>
                                {
                                    if (lifetime == owner)
                                        canvas.Receive(chars.AsSpan(0, length));
                                },
                                token
                            )
                            .GetAwaiter()
                            .GetResult();
                    }
                },
                token
            );
            var finished = await Task.WhenAny(receiver, input, stopped.Task);
            await finished;
            if (
                finished == stopped.Task
                && await stopped.Task is { } error
                && !token.IsCancellationRequested
            )
                state.Text = Errors.Status("SSH 연결 실패", error);
        }
        catch (Exception ex)
        {
            if (lifetime == owner && !token.IsCancellationRequested)
                state.Text = Errors.Status("SSH 연결 실패", ex);
        }
        finally
        {
            bool current = lifetime == owner;
            if (current)
            {
                shell = null;
                writer = null;
                lifetime = null;
                if (state.Text is "연결됨" or "연결 중")
                    state.Text = "연결 끊김";
                if (!IsDisposed)
                    changed();
            }
            owner.Cancel();
            outgoing.Writer.TryComplete();
            if (stream != null)
                stream.ErrorOccurred -= OnError;
            if (client != null)
                client.ErrorOccurred -= OnError;
            try
            {
                await Task.Run(() =>
                {
                    try
                    {
                        stream?.Dispose();
                    }
                    finally
                    {
                        client?.Dispose();
                    }
                });
            }
            catch (Exception ex)
            {
                Errors.Record("SSH 세션 종료", ex);
            }
            finally
            {
                try
                {
                    await Task.WhenAll(input ?? Task.CompletedTask, receiver ?? Task.CompletedTask);
                }
                catch (Exception) when (token.IsCancellationRequested) { }
                wakeOnCancel.Dispose();
                owner.Dispose();
            }
        }
    }

    public void Stop()
    {
        var old = lifetime;
        lifetime = null;
        shell = null;
        writer = null;
        old?.Cancel();
        state.Text = "미연결";
        if (!IsDisposed)
            changed();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lifetime?.Cancel();
            lifetime = null;
        }
        base.Dispose(disposing);
    }
}
