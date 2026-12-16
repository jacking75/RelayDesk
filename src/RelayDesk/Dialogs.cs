namespace RelayDesk;

internal static class Ui
{
    public static readonly Font Bold = new(SystemFonts.MessageBoxFont!, FontStyle.Bold);
    public static readonly Color Pine = Color.FromArgb(35, 56, 49),
        Dark = Color.FromArgb(20, 36, 30),
        Accent = Color.FromArgb(31, 112, 79),
        Mint = Color.FromArgb(216, 239, 223),
        Paper = Color.FromArgb(246, 249, 246),
        Ink = Color.FromArgb(32, 49, 41);

    public static Button Button(string text, Action action, bool dark = false)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            BackColor = dark ? Pine : Paper,
            ForeColor = dark ? Color.White : Ink,
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(2),
            Cursor = Cursors.Hand,
        };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => action();
        return b;
    }

    public static Label Label(string text, bool bold = false) =>
        new()
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(3, 6, 4, 6),
            Font = bold ? Bold : SystemFonts.MessageBoxFont,
        };

    public static FlowLayoutPanel Bar(DockStyle dock = DockStyle.Top) =>
        new()
        {
            Dock = dock,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = Paper,
            Padding = new Padding(4, 2, 4, 2),
        };

    public static void Clear(Control c)
    {
        while (c.Controls.Count > 0)
            c.Controls[0].Dispose();
    }

    public static void Error(IWin32Window owner, Exception ex) =>
        Errors.Show(owner, "작업 실패", ex);

    public static bool Confirm(IWin32Window owner, string message) =>
        MessageBox.Show(
            owner,
            message,
            "RelayDesk",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2
        ) == DialogResult.Yes;
}

internal sealed class EntryDialog : Form
{
    private readonly TableLayoutPanel grid = new()
    {
        AutoSize = true,
        ColumnCount = 2,
        Padding = new Padding(14),
        GrowStyle = TableLayoutPanelGrowStyle.AddRows,
    };
    public readonly Button Ok = new() { Text = "확인", AutoSize = true };
    public Func<string?>? ValidateInput;

    public EntryDialog(string title)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Ui.Paper;
        grid.ColumnStyles.Add(new(SizeType.AutoSize));
        grid.ColumnStyles.Add(new(SizeType.Absolute, 270));
        var bar = Ui.Bar(DockStyle.None);
        bar.Anchor = AnchorStyles.Right;
        bar.FlowDirection = FlowDirection.RightToLeft;
        var cancel = new Button
        {
            Text = "취소",
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
        };
        bar.Controls.AddRange([cancel, Ok]);
        // An auto-sized form ignores the width of docked children, which cut off the fields.
        var stack = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
        };
        stack.Controls.AddRange([grid, bar]);
        Controls.Add(stack);
        AcceptButton = Ok;
        CancelButton = cancel;
        Ok.Click += (_, _) =>
        {
            var error = ValidateInput?.Invoke();
            if (error != null)
                MessageBox.Show(this, error, Text);
            else
                DialogResult = DialogResult.OK;
        };
    }

    public T Row<T>(string name, T control)
        where T : Control
    {
        int index = grid.RowCount++;
        control.Dock = DockStyle.Fill;
        control.AccessibleName = name;
        grid.Controls.Add(Ui.Label(name), 0, index);
        grid.Controls.Add(control, 1, index);
        return control;
    }

    public TextBox Field(string label, string value = "", bool secret = false) =>
        Row(label, new TextBox { Text = value, UseSystemPasswordChar = secret });

    public CheckBox Check(string label, bool value) =>
        Row(label, new CheckBox { Checked = value, AutoSize = true });
}

internal static class Dialogs
{
    public static string? Input(IWin32Window owner, string title, string label, string initial = "")
    {
        using var dlg = new EntryDialog(title);
        var field = dlg.Field(label, initial);
        field.MaxLength = 4096;
        dlg.ValidateInput = () =>
            string.IsNullOrWhiteSpace(field.Text) ? "값을 입력해야 한다." : null;
        return dlg.ShowDialog(owner) == DialogResult.OK ? field.Text.Trim() : null;
    }

    public static string? Secret(IWin32Window owner, Device d)
    {
        using var dlg = new EntryDialog(d.Name + " · SSH 인증");
        var p = dlg.Field(d.SshUser + " 비밀번호", secret: true);
        var save = dlg.Check("이 PC에 저장", false);
        if (dlg.ShowDialog(owner) != DialogResult.OK)
            return null;
        if (save.Checked)
            Vault.Write(d.Credential("ssh"), d.SshUser, p.Text);
        return p.Text;
    }

    public static Device? Profile(IWin32Window owner, List<Device> devices, Device? original)
    {
        var d = original ?? new Device();
        using var dlg = new EntryDialog(original == null ? "장치 추가" : "장치 편집");
        var name = dlg.Field("표시 이름", d.Name);
        name.MaxLength = 64;
        var address = dlg.Field("호스트 이름 또는 IP", d.Address);
        address.MaxLength = 253;
        var os = dlg.Row(
            "연결 프로필",
            new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }
        );
        os.Items.AddRange(["Windows", "SSH"]);
        os.SelectedIndex = d.SshOnly ? 1 : 0;
        // A device uses one service. A device saved earlier with both starts with neither selected,
        // so that saving cannot drop one of them without an explicit choice.
        bool hasRdp = original == null || d.Supports(ViewKind.Desktop),
            hasSsh = original != null && d.SshPort.HasValue;
        RadioButton Service(string text, bool value) =>
            dlg.Row(text, new RadioButton { Checked = value, AutoSize = true });
        var rdp = Service("원격 화면 사용", hasRdp && !hasSsh);
        NumericUpDown Port(string text, int value) =>
            dlg.Row(
                text,
                new NumericUpDown
                {
                    Minimum = 1,
                    Maximum = 65535,
                    Value = value,
                }
            );
        var rp = Port("RDP 포트", d.RdpPort ?? 3389);
        var ru = dlg.Field("Windows 계정", d.RdpUser);
        var rs = dlg.Field("새 RDP 비밀번호", secret: true);
        var ssh = Service("SSH / SFTP 사용", hasSsh && !hasRdp);
        var services = dlg.Row(
            "SSH 서비스",
            new FlowLayoutPanel { AutoSize = true, WrapContents = false }
        );
        var enableTerminal = new CheckBox
        {
            Text = "터미널",
            Checked = d.EnableTerminal,
            AutoSize = true,
        };
        var enableFiles = new CheckBox
        {
            Text = "SFTP 파일",
            Checked = d.EnableFiles,
            AutoSize = true,
        };
        services.Controls.AddRange([enableTerminal, enableFiles]);
        var sp = Port("SSH 포트", d.SshPort ?? 22);
        var su = dlg.Field("SSH 계정", d.SshUser);
        var shell = dlg.Row(
            "SSH 기본 셸",
            new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }
        );
        shell.Items.AddRange(["POSIX (sh / bash / zsh)", "PowerShell", "Windows 기본 셸"]);
        shell.SelectedIndex = (int)d.EffectiveShell;
        var key = dlg.Field("개인 키 파일 (선택)", d.KeyPath);
        var ss = dlg.Field("새 SSH 암호 / 키 암호", secret: true);
        var clear = dlg.Check("저장된 암호 지우기", false);
        void Toggle()
        {
            rdp.Enabled = os.SelectedIndex == 0;
            rp.Enabled = ru.Enabled = rs.Enabled = rdp.Enabled && rdp.Checked;
            sp.Enabled =
                su.Enabled =
                ss.Enabled =
                key.Enabled =
                shell.Enabled =
                services.Enabled =
                    ssh.Checked;
        }
        os.SelectedIndexChanged += (_, _) =>
        {
            rdp.Checked = os.SelectedIndex == 0;
            if (os.SelectedIndex == 1)
                ssh.Checked = true;
            shell.SelectedIndex = (int)(
                os.SelectedIndex == 1 ? ShellKind.Posix : ShellKind.WindowsDefault
            );
            Toggle();
        };
        rdp.CheckedChanged += (_, _) => Toggle();
        ssh.CheckedChanged += (_, _) => Toggle();
        Toggle();
        dlg.ValidateInput = () =>
        {
            if (
                name.Text.Trim().Length == 0
                || Uri.CheckHostName(address.Text.Trim()) == UriHostNameType.Unknown
            )
                return "이름과 유효한 호스트 주소를 입력해야 한다.";
            if (
                devices.Any(x =>
                    x.Id != d.Id
                    && x.Name.Equals(name.Text.Trim(), StringComparison.OrdinalIgnoreCase)
                )
            )
                return "이미 등록한 장치 이름이다.";
            if (!rp.Enabled && !sp.Enabled)
                return "원격 화면과 SSH / SFTP 중 하나를 선택해야 한다.";
            if (sp.Enabled && !enableTerminal.Checked && !enableFiles.Checked)
                return "사용할 SSH 서비스를 선택해야 한다.";
            if (sp.Enabled && string.IsNullOrWhiteSpace(su.Text))
                return "SSH 계정을 입력해야 한다.";
            if (key.Enabled && key.Text.Trim().Length > 0 && !File.Exists(key.Text.Trim()))
                return "개인 키 파일을 찾을 수 없다.";
            return null;
        };
        if (dlg.ShowDialog(owner) != DialogResult.OK)
            return null;
        var next = d with
        {
            Name = name.Text.Trim(),
            Address = address.Text.Trim(),
            SshOnly = os.SelectedIndex == 1,
            RdpPort = rp.Enabled ? (int)rp.Value : null,
            SshPort = sp.Enabled ? (int)sp.Value : null,
            SshUser = su.Text.Trim(),
            RdpUser = ru.Text.Trim(),
            KeyPath = key.Text.Trim(),
            Shell = (ShellKind)shell.SelectedIndex,
            EnableTerminal = enableTerminal.Checked,
            EnableFiles = enableFiles.Checked,
        };
        bool moved = !next.Address.Equals(d.Address, StringComparison.OrdinalIgnoreCase);
        if (moved || next.SshPort != d.SshPort)
            next.HostKey = null;
        void Update(string service, string user, string password, bool forget)
        {
            if (password.Length > 0)
                Vault.Write(next.Credential(service), user, password);
            else if (original != null && (forget || moved || clear.Checked))
                Vault.Delete(next.Credential(service));
        }
        Update(
            "ssh",
            next.SshUser,
            ss.Enabled ? ss.Text : "",
            next.SshPort != d.SshPort || next.SshUser != d.SshUser || next.KeyPath != d.KeyPath
        );
        Update(
            "rdp",
            next.RdpUser,
            rs.Enabled ? rs.Text : "",
            next.RdpPort != d.RdpPort || next.RdpUser != d.RdpUser
        );
        return next;
    }

    public static T? Pick<T>(
        IWin32Window owner,
        string title,
        Func<bool, IEnumerable<T>> source,
        Func<T, string> label,
        bool scope = false
    )
        where T : class
    {
        using var dlg = new Form
        {
            Text = title,
            ClientSize = new(530, 360),
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Padding = new Padding(12),
            BackColor = Ui.Paper,
            KeyPreview = true,
        };
        var query = new TextBox { PlaceholderText = "검색어 입력", Dock = DockStyle.Top };
        var all = new CheckBox
        {
            Text = "모든 PC",
            Dock = DockStyle.Top,
            Visible = scope,
        };
        var list = new ListView
        {
            Dock = DockStyle.Fill,
            VirtualMode = true,
            View = View.Details,
            FullRowSelect = true,
            HeaderStyle = ColumnHeaderStyle.None,
        };
        list.Columns.Add("", 470);
        List<T> values = [];
        void Filter()
        {
            var next = source(all.Checked)
                .Where(x => label(x).Contains(query.Text, StringComparison.OrdinalIgnoreCase))
                .ToList();
            list.BeginUpdate();
            try
            {
                list.SelectedIndices.Clear();
                list.VirtualListSize = 0;
                values = next;
                list.VirtualListSize = values.Count;
                if (values.Count > 0)
                    list.SelectedIndices.Add(0);
            }
            finally
            {
                list.EndUpdate();
            }
        }
        list.RetrieveVirtualItem += (_, e) =>
            e.Item = new ListViewItem(
                (uint)e.ItemIndex < (uint)values.Count ? label(values[e.ItemIndex]) : ""
            );
        T? selected = null;
        void SelectItem()
        {
            if (list.SelectedIndices.Count == 0)
                return;
            selected = values[list.SelectedIndices[0]];
            dlg.DialogResult = DialogResult.OK;
        }
        var choose = Ui.Button("선택", SelectItem);
        choose.Dock = DockStyle.Bottom;
        dlg.Controls.AddRange([list, all, query, choose]);
        dlg.AcceptButton = choose;
        query.TextChanged += (_, _) => Filter();
        all.CheckedChanged += (_, _) => Filter();
        list.DoubleClick += (_, _) => SelectItem();
        dlg.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
                dlg.Close();
            if (e.KeyCode == Keys.Down && query.Focused)
                list.Focus();
        };
        dlg.Shown += (_, _) =>
        {
            Filter();
            query.Focus();
        };
        return dlg.ShowDialog(owner) == DialogResult.OK ? selected : null;
    }
}
