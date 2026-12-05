using System.Runtime.InteropServices;

namespace RelayDesk;

internal readonly record struct DisplayRequest(Size Size, int Dpi, string Monitor)
{
    public uint DesktopScale => (uint)Math.Clamp(Dpi * 100 / 96, 100, 500);
    public uint DeviceScale =>
        DesktopScale >= 180 ? 180u
        : DesktopScale >= 140 ? 140u
        : 100u;
}

internal readonly record struct MonitorLayout(uint WidthMm, uint HeightMm, uint Rotation)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;
        public ushort Spec,
            Driver,
            Size,
            Extra;
        public uint Fields;
        public int X,
            Y;
        public uint Orientation,
            FixedOutput;
        public short Color,
            Duplex,
            YResolution,
            TTOption,
            Collate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Form;
        public ushort LogPixels;
        public uint BitsPerPixel,
            PixelsWide,
            PixelsHigh,
            Flags,
            Frequency,
            IcmMethod,
            IcmIntent,
            MediaType,
            DitherType,
            Reserved1,
            Reserved2,
            PanningWidth,
            PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string name, int mode, ref DisplayMode result);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateDC(string driver, string name, string? output, IntPtr mode);

    [DllImport("gdi32.dll")]
    static extern int GetDeviceCaps(IntPtr dc, int index);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr dc);

    public static MonitorLayout Read(Control view, Size pixels)
    {
        var monitor = Screen.FromControl(view);
        Size millimeters = Size.Empty;
        var dc = CreateDC("DISPLAY", monitor.DeviceName, null, IntPtr.Zero);
        if (dc != IntPtr.Zero)
        {
            try
            {
                millimeters = new(GetDeviceCaps(dc, 4), GetDeviceCaps(dc, 6));
            }
            finally
            {
                DeleteDC(dc);
            }
        }
        var mode = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
        uint orientation = EnumDisplaySettings(monitor.DeviceName, -1, ref mode)
            ? mode.Orientation
            : 0;
        return Calculate(pixels, view.DeviceDpi, monitor.Bounds.Size, millimeters, orientation);
    }

    internal static MonitorLayout Calculate(
        Size pixels,
        int dpi,
        Size monitorPixels,
        Size millimeters,
        uint orientation
    )
    {
        double mmPerX = 25.4 / dpi,
            mmPerY = mmPerX;
        if (
            millimeters.Width > 0
            && millimeters.Height > 0
            && monitorPixels.Width > 0
            && monitorPixels.Height > 0
        )
        {
            mmPerX = (double)millimeters.Width / monitorPixels.Width;
            mmPerY = (double)millimeters.Height / monitorPixels.Height;
        }
        return new(
            (uint)Math.Clamp(Math.Round(pixels.Width * mmPerX), 10, 10000),
            (uint)Math.Clamp(Math.Round(pixels.Height * mmPerY), 10, 10000),
            orientation <= 3 ? orientation * 90 : 0
        );
    }
}
