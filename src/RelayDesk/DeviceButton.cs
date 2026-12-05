using System.Drawing.Drawing2D;

namespace RelayDesk;

internal sealed class DeviceButton : Button
{
    readonly Device device;
    bool selected;
    bool connected;

    public DeviceButton(Device device, bool selected, Action select)
    {
        this.device = device;
        this.selected = selected;
        Text = device.Name;
        AccessibleName = device.Name;
        AccessibleDescription = device.Address;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Ui.Pine;
        ForeColor = Color.White;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 1, 0, 1);
        Click += (_, _) => select();
        SetStyle(
            ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw,
            true
        );
    }

    public void SetSelected(bool value)
    {
        if (selected == value)
            return;
        selected = value;
        Invalidate();
    }

    public void SetConnected(bool value)
    {
        if (connected == value)
            return;
        connected = value;
        AccessibleDescription = device.Address + (value ? " · 연결됨" : " · 미연결");
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Ui.Pine);
        int U(int value) => LogicalToDeviceUnits(value);
        var hovered = ClientRectangle.Contains(PointToClient(MousePosition));
        if (selected || hovered)
        {
            using var background = new SolidBrush(
                selected ? Color.FromArgb(56, 87, 80) : Color.FromArgb(44, 68, 61)
            );
            g.FillRoundedRectangle(
                background,
                new Rectangle(1, 1, Width - 2, Height - 2),
                new Size(U(6), U(6))
            );
        }
        int tile = U(31),
            left = U(9),
            y = (Height - tile) / 2;
        using var surface = new SolidBrush(
            selected ? Color.FromArgb(194, 240, 215) : Color.FromArgb(53, 73, 66)
        );
        g.FillRoundedRectangle(surface, new Rectangle(left, y, tile, tile), new Size(U(5), U(5)));
        using var pen = new Pen(selected ? Ui.Pine : Ui.Mint, Math.Max(1.3f, DeviceDpi / 76f));
        int ix = left + U(6),
            iy = y + U(7),
            iw = U(18),
            ih = U(13);
        g.DrawRectangle(pen, ix, iy, iw, ih);
        if (device.SshOnly)
        {
            g.DrawLines(
                pen,
                [
                    new Point(ix + U(3), iy + U(3)),
                    new(ix + U(6), iy + U(6)),
                    new(ix + U(3), iy + U(9)),
                ]
            );
            g.DrawLine(pen, ix + U(9), iy + U(9), ix + U(13), iy + U(9));
        }
        else
        {
            g.DrawLine(pen, ix + iw / 2, iy + ih, ix + iw / 2, iy + ih + U(4));
            g.DrawLine(pen, ix + U(4), iy + ih + U(4), ix + iw - U(4), iy + ih + U(4));
        }
        int tx = left + tile + U(8),
            tw = Math.Max(1, Width - tx - U(16));
        var flags =
            TextFormatFlags.NoPadding
            | TextFormatFlags.EndEllipsis
            | TextFormatFlags.NoPrefix
            | TextFormatFlags.SingleLine
            | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(
            g,
            device.Name,
            Ui.Bold,
            new Rectangle(tx, U(5), tw, Height / 2 - U(3)),
            Color.White,
            flags
        );
        TextRenderer.DrawText(
            g,
            device.Address,
            Font,
            new Rectangle(tx, Height / 2 - 1, tw, Height / 2 - U(4)),
            Color.FromArgb(183, 203, 193),
            flags
        );
        using var dot = new SolidBrush(
            connected ? Color.FromArgb(135, 218, 173) : Color.FromArgb(126, 145, 136)
        );
        g.FillEllipse(dot, Width - U(11), Height / 2 - U(3), U(6), U(6));
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(
                g,
                Rectangle.Inflate(ClientRectangle, -2, -2),
                Color.White,
                BackColor
            );
    }
}
