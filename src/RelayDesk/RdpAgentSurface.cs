using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RelayDesk;

// Commands run on the UI thread that owns this particular ActiveX control.
internal sealed class RdpAgentSurface(RdpHost host)
{
    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    internal Size Geometry()
    {
        Size view = host.ClientSize;
        if (
            !host.Visible
            || host.FindForm()?.WindowState == FormWindowState.Minimized
            || view.Width <= 0
            || view.Height <= 0
            || (long)view.Width * view.Height > 16777216
        )
            throw new InvalidOperationException("RDP 화면을 표시한 뒤 다시 확인해야 한다.");
        return view;
    }

    internal Bitmap Capture()
    {
        var view = Geometry();
        var bitmap = new Bitmap(view.Width, view.Height, PixelFormat.Format32bppRgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            var dc = graphics.GetHdc();
            try
            {
                if (!PrintWindow(host.Handle, dc, 3)) // PW_CLIENTONLY | PW_RENDERFULLCONTENT
                    throw new IOException("RDP 컨트롤에서 화면을 읽을 수 없다.");
            }
            finally
            {
                graphics.ReleaseHdc(dc);
            }
            // A uniform surface can also be an unrendered or suppressed RDP window.
            var first = bitmap.GetPixel(0, 0);
            bool rendered = false;
            for (int y = 0; !rendered && y < bitmap.Height; y += Math.Max(1, bitmap.Height / 80))
            for (int x = 0; !rendered && x < bitmap.Width; x += Math.Max(1, bitmap.Width / 100))
                rendered = bitmap.GetPixel(x, y) != first;
            if (!rendered)
                throw new IOException("RDP 화면이 아직 그려지지 않았다.");
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
