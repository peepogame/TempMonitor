using System.Drawing.Drawing2D;

namespace TempMonitor;

/// <summary>Draws a temperature number (plus a thin identity bar) into a tray-sized icon.</summary>
internal static class TrayIconRenderer
{
    private static readonly FontFamily Family = new("Segoe UI");

    /// <returns>An icon whose native handle the caller must free with <see cref="Native.DestroyIcon"/>.</returns>
    public static Icon Render(string text, Color textColor, Color barColor, int size)
    {
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int barH = Math.Max(2, size / 8);
            var box = new RectangleF(0, 0, size, size - barH - 1);

            // Lay the digits out as a path, then scale it to fill the box. This gives the largest
            // readable digits at any icon size / DPI.
            using var path = new GraphicsPath();
            path.AddString(text, Family, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
            var b = path.GetBounds();
            if (b.Width > 0 && b.Height > 0)
            {
                float s = Math.Min(box.Width / b.Width, box.Height / b.Height);
                using var m = new Matrix();
                m.Translate(box.X + (box.Width - b.Width * s) / 2f, box.Y + (box.Height - b.Height * s) / 2f);
                m.Scale(s, s);
                m.Translate(-b.X, -b.Y);
                path.Transform(m);
                using var brush = new SolidBrush(textColor);
                g.FillPath(brush, path);
            }

            using var bar = new SolidBrush(barColor);
            g.FillRectangle(bar, 1, size - barH, size - 2, barH);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
