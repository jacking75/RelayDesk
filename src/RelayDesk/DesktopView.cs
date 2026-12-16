using System.Runtime.InteropServices;

namespace RelayDesk;

internal sealed class RdpHost()
    : AxHost(WindowsRdpInterop.ClientClassId)
{
    public object Instance =>
        GetOcx() ?? throw new InvalidOperationException("Windows RDP 컨트롤을 초기화할 수 없다.");
}

internal sealed class DesktopView : Panel
{
    readonly Device device;
    readonly Action notify;
    readonly System.Windows.Forms.Timer debounce = new() { Interval = 150 },
        acknowledgement = new() { Interval = 1500 },
        keepAwake = new();
    readonly List<(int Id, Delegate Handler)> events = [];
    RdpHost? host,
        retained;
    Control? landing;
    readonly System.Windows.Forms.Timer closingTimer = new() { Interval = 30 };
    long closeDeadline;
    bool resumeAfterClose;
    IMsRdpClient9? client;
    Size confirmed;
    DisplayRequest? requested;
    bool pending,
        fallback,
        online;
    int generation;
    RdpAgentBridge? agent;
    internal Guid? AgentId => agent?.Id;
    string status = "미연결";
    public bool Active => client != null || resumeAfterClose;
    public bool Connected => online;
    public string Status =>
        !online || confirmed.IsEmpty
            ? status
            : $"{(fallback ? "로컬 맞춤" : device.AutoSize ? "자동" : "고정")} · {confirmed.Width} × {confirmed.Height}";

    public DesktopView(Device device, Action notify)
    {
        this.device = device;
        this.notify = notify;
        Dock = DockStyle.Fill;
        BackColor = Ui.Dark;
        closingTimer.Tick += (_, _) => FinishClose();
        debounce.Tick += (_, _) => FlushSize();
        keepAwake.Tick += (_, _) => KeepAwake();
        acknowledgement.Tick += (_, _) =>
        {
            acknowledgement.Stop();
            pending = false;
            if (client == null)
                return;
            ReadReportedSize();
            fallback = device.AutoSize && confirmed != requested?.Size;
            ArrangeHost();
            notify();
            QueueSize();
        };
        SizeChanged += (_, _) =>
        {
            agent?.InvalidateFrame();
            ArrangeHost();
            QueueSize();
        };
        DpiChangedAfterParent += (_, _) => QueueSize();
        VisibleChanged += (_, _) => { agent?.InvalidateFrame(); QueueSize(); };
        Landing();
    }

    void Landing()
    {
        landing?.Dispose();
        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = BackColor,
        };
        var name = Ui.Label(device.Name, true);
        name.ForeColor = Color.White;
        var detail = Ui.Label(
            status == "미연결" ? $"{device.Address}  ·  RDP {device.RdpPort}" : status
        );
        detail.ForeColor = Ui.Mint;
        detail.MaximumSize = new Size(540, 0);
        actions.Controls.AddRange([
            name,
            detail,
            Ui.Button(device.QuickReturn ? "빠른 복귀" : "원격 화면 연결", Connect),
        ]);
        var center = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 1,
        };
        center.ColumnStyles.Add(new(SizeType.Percent, 100));
        center.RowStyles.Add(new(SizeType.Percent, 100));
        actions.Anchor = AnchorStyles.None;
        center.Controls.Add(actions);
        Controls.Add(center);
        landing = center;
        center.BringToFront();
    }

    public void Connect()
    {
        CloseClient();
        if (closingTimer.Enabled)
        {
            resumeAfterClose = true;
            status = "재연결 대기";
            notify();
            return;
        }
        try
        {
            landing?.Dispose();
            landing = null;
            requested = null;
            fallback = false;
            status = "연결 중";
            host = retained ?? new RdpHost();
            retained = null;
            host.Bounds = ClientRectangle;
            if (host.Parent == null)
                Controls.Add(host);
            host.Show();
            host.CreateControl();
            client = (IMsRdpClient9)host.Instance;
            var target = !device.AutoSize && !confirmed.IsEmpty ? confirmed : Target();
            client.Server = device.Address;
            var account = device.RdpUser.Split('\\', 2);
            client.Domain = account.Length == 2 ? account[0] : "";
            client.UserName = account[^1];
            client.DesktopWidth = target.Width;
            client.DesktopHeight = target.Height;
            client.ColorDepth = 32;
            var advanced = client.AdvancedSettings9;
            try
            {
                advanced.RDPPort = device.RdpPort!.Value;
                advanced.AuthenticationLevel = 2;
                advanced.EnableCredSspSupport = true;
                advanced.SmartSizing = true;
                advanced.EnableAutoReconnect = true;
            }
            finally
            {
                Marshal.ReleaseComObject(advanced);
            }
            var security = (IMsRdpClientNonScriptable5)host.Instance;
            security.AllowPromptingForCredentials = true;
            security.PromptForCredsOnClient = true;
            string? password = Vault.Read(device.Credential("rdp"));
            if (password != null)
                security.ClearTextPassword = password;
            int epoch = generation;
            void Post(Action action)
            {
                if (!IsDisposed && IsHandleCreated)
                    BeginInvoke(() =>
                    {
                        if (epoch == generation)
                            action();
                    });
            }
            void On(int id, Delegate handler)
            {
                ComEventsHelper.Combine(host.Instance, WindowsRdpInterop.EventsId, id, handler);
                events.Add((id, handler));
            }
            void Ready()
            {
                online = true;
                status = "연결됨";
                ReadReportedSize();
                ScheduleKeepAwake();
                notify();
                QueueSize();
            }
            On(
                2,
                (Action)(
                    () =>
                        Post(() =>
                        {
                            status = "인증 중";
                            notify();
                        })
                )
            );
            On(3, (Action)(() => Post(Ready)));
            On(33, (Action)(() => Post(Ready)));
            On(
                34,
                (Action<int, bool, int, int>)(
                    (_, _, attempt, _) =>
                        Post(() =>
                        {
                            online = false;
                            StopAgent();
                            status = $"재연결 중 · {attempt}";
                            notify();
                        })
                )
            );
            On(
                12,
                (Action<int, int>)(
                    (w, h) =>
                        Post(() =>
                        {
                            if (w <= 0 || h <= 0)
                                return;
                            agent?.InvalidateFrame();
                            confirmed = new(w, h);
                            if (!pending || confirmed == requested?.Size)
                            {
                                pending = false;
                                acknowledgement.Stop();
                            }
                            fallback =
                                device.AutoSize
                                && requested.HasValue
                                && confirmed != requested.Value.Size;
                            ArrangeHost();
                            notify();
                            QueueSize();
                        })
                )
            );
            On(
                4,
                (Action<int>)(
                    reason =>
                        Post(() =>
                        {
                            string message = "";
                            try
                            {
                                if (client != null)
                                    message = client.GetErrorDescription(
                                        (uint)reason,
                                        (uint)client.ExtendedDisconnectReason
                                    );
                            }
                            catch (COMException ex)
                            {
                                Errors.Record("RDP 종료 사유 조회", ex);
                            }
                            Disconnect($"연결 끊김 · {reason}  {message}");
                        })
                )
            );
            client.Connect();
            notify();
        }
        catch (Exception ex)
        {
            Disconnect(Errors.Status("RDP 연결 실패", ex));
        }
    }

    void ReadReportedSize()
    {
        if (client == null)
            return;
        try
        {
            if (client.DesktopWidth > 0 && client.DesktopHeight > 0)
                confirmed = new(client.DesktopWidth, client.DesktopHeight);
        }
        catch (COMException) { }
    }

    internal void StartObservation(Guid id)
    {
        if (!online || host == null || client == null)
            throw new InvalidOperationException("연결된 RDP 세션이 필요하다.");
        StopAgent();
        var surface = new RdpAgentSurface(host);
        agent = new(this, device, surface.Geometry, surface.Capture, null, StopAgent, id);
        notify();
    }

    internal void StopAgent(RdpAgentBridge? expected = null)
    {
        if (agent == null || (expected != null && agent != expected)) return;
        var old = agent;
        agent = null;
        old.Dispose();
        notify();
    }

    Size Target()
    {
        Size pixels = ClientSize;
        if (
            !fallback
            && device.AutoSize
            && host is { IsHandleCreated: true }
            && GetClientRect(host.Handle, out var rect)
        )
            pixels = new(rect.Right - rect.Left, rect.Bottom - rect.Top);
        return new(Math.Clamp(pixels.Width, 200, 8192) & ~1, Math.Clamp(pixels.Height, 200, 8192));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left,
            Top,
            Right,
            Bottom;
    }

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    void ArrangeHost()
    {
        // Minimizing reports an empty area. A zero-sized control maps every mouse position to (0, 0).
        if (host == null || ClientSize.Width == 0 || ClientSize.Height == 0)
            return;
        var bounds = ClientRectangle;
        if (
            (!device.AutoSize || fallback)
            && !confirmed.IsEmpty
            && bounds.Width > 0
            && bounds.Height > 0
        )
        {
            double scale = Math.Min(
                (double)bounds.Width / confirmed.Width,
                (double)bounds.Height / confirmed.Height
            );
            var size = new Size((int)(confirmed.Width * scale), (int)(confirmed.Height * scale));
            bounds = new(
                (bounds.Width - size.Width) / 2,
                (bounds.Height - size.Height) / 2,
                size.Width,
                size.Height
            );
        }
        host.Bounds = bounds;
    }

    public void OptionsChanged()
    {
        requested = null;
        fallback = false;
        ArrangeHost();
        ScheduleKeepAwake();
        QueueSize();
        notify();
    }

    public void QueueSize()
    {
        debounce.Stop();
        if (CanResize())
            debounce.Start();
    }

    bool CanResize() =>
        online
        && Visible
        && device.AutoSize
        && Width > 0
        && Height > 0
        && FindForm()?.WindowState != FormWindowState.Minimized;

    public void FlushSize()
    {
        debounce.Stop();
        if (!CanResize() || pending || client == null)
            return;
        var target = Target();
        int dpi = DeviceDpi;
        string monitor = Screen.FromControl(this).DeviceName;
        var request = new DisplayRequest(target, dpi, monitor);
        if (requested == request)
            return;
        requested = request;
        pending = true;
        try
        {
            var physical = MonitorLayout.Read(this, target);
            client.UpdateSessionDisplaySettings(
                (uint)target.Width,
                (uint)target.Height,
                physical.WidthMm,
                physical.HeightMm,
                physical.Rotation,
                request.DesktopScale,
                request.DeviceScale
            );
            acknowledgement.Start();
        }
        catch (COMException)
        {
            pending = false;
            fallback = true;
            ArrangeHost();
            notify();
        }
    }

    public void LockRemote()
    {
        if (!online || host == null)
            return;
        host.Focus();
        try
        {
            ((IMsRdpClientNonScriptable)host.Instance).SendKeys(
                4,
                [0, 0, -1, -1],
                [0x015B0001, 0x00260001, unchecked((int)0xC0260001), unchecked((int)0xC15B0001)]
            );
        }
        catch (COMException ex)
        {
            Errors.Record("원격 잠금 키 전송", ex);
            if (
                Ui.Confirm(
                    this,
                    "Windows가 원격 잠금 키를 거부했다. 대신 RDP 연결을 종료할까?\n"
                        + "연결 종료 후 잠금은 원격 Windows 정책에 따른다."
                )
            )
                Disconnect("사용자가 연결을 종료했다.");
        }
    }

    void ScheduleKeepAwake()
    {
        keepAwake.Stop();
        if (online && device.KeepAwakeMinutes > 0)
            RunKeepAwakeIn(device.KeepAwakeMinutes * 60000);
    }

    void RunKeepAwakeIn(int milliseconds)
    {
        keepAwake.Interval = milliseconds;
        keepAwake.Start();
    }

    // Moves the remote pointer by one pixel and back once the remote PC has had no input for the
    // configured time. The local focus, cursor and foreground window stay as they are.
    void KeepAwake()
    {
        keepAwake.Stop();
        if (!online || host == null)
            return;
        int period = device.KeepAwakeMinutes * 60000;
        var input = RdpInputWindow.Find(host.Handle);
        bool focused = RdpInputWindow.HasFocus(input);
        int idle = RdpInputWindow.LocalIdle();
        if (focused && Form.ActiveForm == FindForm() && idle < period)
        {
            RunKeepAwakeIn(period - idle);
            return;
        }
        // Gaining focus copies held modifier keys to the remote PC, where they would stay pressed.
        if (!focused && RdpInputWindow.ModifierHeld())
        {
            RunKeepAwakeIn(1000);
            return;
        }
        var at = host.PointToClient(Cursor.Position);
        if (!host.ClientRectangle.Contains(at))
            at = new(host.Width / 2, host.Height / 2);
        RdpInputWindow.Nudge(input, at, focused);
        RunKeepAwakeIn(period);
    }

    private void CloseClient()
    {
        StopAgent();
        keepAwake.Stop();
        generation++;
        debounce.Stop();
        acknowledgement.Stop();
        pending = online = false;
        if (host == null)
            return;
        var source = host.GetOcx();
        foreach (var (id, handler) in events)
        {
            try
            {
                if (source != null)
                    ComEventsHelper.Remove(source, WindowsRdpInterop.EventsId, id, handler);
            }
            catch (COMException ex)
            {
                Errors.Record("RDP 이벤트 해제", ex);
            }
        }
        events.Clear();
        retained = host;
        host = null;
        var closingClient = client;
        client = null;
        // Reparenting a live AxHost on each reconnect accumulates native semaphores.
        retained.Hide();
        try
        {
            if (closingClient == null)
                DiscardRetained();
            else if (closingClient.Connected > 0)
            {
                closingClient.Disconnect();
                // A disconnect event may already be queued. Drain it before
                // attaching the next generation's handlers to the same control.
                closeDeadline = Environment.TickCount64 + 5000;
                closingTimer.Start();
            }
            else
                ClearRetainedPassword();
        }
        catch (COMException)
        {
            DiscardRetained();
        }
    }

    void FinishClose()
    {
        try
        {
            if (retained?.GetOcx() is IMsRdpClient9 r && r.Connected != 0)
            {
                if (Environment.TickCount64 < closeDeadline)
                    return;
                DiscardRetained();
            }
            else
                ClearRetainedPassword();
        }
        catch (COMException)
        {
            DiscardRetained();
        }
        closingTimer.Stop();
        if (resumeAfterClose)
        {
            resumeAfterClose = false;
            Connect();
        }
    }

    void ClearRetainedPassword()
    {
        if (retained?.GetOcx() is IMsRdpClientNonScriptable security)
            security.ResetPassword();
    }

    void DiscardRetained()
    {
        retained?.Dispose();
        retained = null;
    }

    public void Disconnect(string reason = "미연결")
    {
        resumeAfterClose = false;
        CloseClient();
        status = reason;
        Landing();
        notify();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            resumeAfterClose = false;
            CloseClient();
            closingTimer.Dispose();
            DiscardRetained();
            debounce.Dispose();
            acknowledgement.Dispose();
            keepAwake.Dispose();
        }
        base.Dispose(disposing);
    }
}
