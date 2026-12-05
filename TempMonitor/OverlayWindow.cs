using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace TempMonitor;

/// <summary>
/// A topmost, click-through, per-pixel-alpha layered window. It never takes focus and draws
/// nothing into the game itself, so it is safe to use with anti-cheat software.
/// </summary>
internal sealed class OverlayWindow : Form
{
    public event Action<int>? HotkeyPressed;

    private Bitmap? _bitmap;
    private string _renderKey = "";
    private Native.POINT _position;
    private bool _shown;

    private static readonly Color CpuLabel = Color.FromArgb(79, 195, 247);
    private static readonly Color GpuLabel = Color.FromArgb(118, 185, 0);
    private static readonly Color Normal = Color.FromArgb(245, 245, 245);
    private static readonly Color Secondary = Color.FromArgb(200, 200, 200);
    private static readonly Color Warn = Color.FromArgb(255, 170, 0);
    private static readonly Color Hot = Color.FromArgb(255, 70, 70);

    public OverlayWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "TempMonitor Overlay";
        _ = Handle; // create the native window now (needed for hotkeys)
    }

    public bool IsShown => _shown;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style = unchecked((int)0x80000000); // WS_POPUP
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                        | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_MOUSEACTIVATE)
        {
            m.Result = Native.MA_NOACTIVATE;
            return;
        }
        if (m.Msg == Native.WM_HOTKEY)
        {
            HotkeyPressed?.Invoke((int)m.WParam);
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>Redraws the overlay contents if anything visible changed.</summary>
    public void Render(Snapshot s, Settings cfg, float scale)
    {
        var lines = new List<(string Label, Color LabelColor, string Temp, Color TempColor, string Extra)>(2)
        {
            ("CPU", CpuLabel, FormatTemp(s.CpuTemp), TempColor(s.CpuTemp, cfg.CpuWarnC, cfg.CpuHotC),
                FormatExtra(s.CpuLoad, s.CpuPower, cfg)),
            ("GPU", GpuLabel, FormatTemp(s.GpuTemp), TempColor(s.GpuTemp, cfg.GpuWarnC, cfg.GpuHotC),
                FormatExtra(s.GpuLoad, s.GpuPower, cfg)),
        };

        string key = $"{scale}|{cfg.OverlayFontSize}|{cfg.OverlayBackgroundAlpha}|" +
                     string.Join("|", lines.Select(l => $"{l.Temp}{l.TempColor.ToArgb()}{l.Extra}"));
        if (key == _renderKey && _bitmap != null) return;
        _renderKey = key;

        float px = cfg.OverlayFontSize * 96f / 72f * scale;
        using var font = new Font("Consolas", px, FontStyle.Bold, GraphicsUnit.Pixel);
        var fmt = StringFormat.GenericTypographic;

        float charW, lineH;
        using (var probe = new Bitmap(1, 1))
        using (var pg = Graphics.FromImage(probe))
        {
            charW = pg.MeasureString(new string('0', 20), font, int.MaxValue, fmt).Width / 20f;
            lineH = font.GetHeight(pg) * 1.12f;
        }

        int extraChars = lines.Max(l => l.Extra.Length);
        float pad = 6f * scale;
        float tempX = pad + charW * 4;      // "CPU "
        float extraX = tempX + charW * 6;   // "100°C "
        float contentRight = extraChars > 0 ? extraX + charW * extraChars : tempX + charW * 5;
        int width = (int)Math.Ceiling(contentRight + pad);
        int height = (int)Math.Ceiling(pad * 2 + lineH * (lines.Count - 1) + px * 1.15f);

        var bmp = new Bitmap(Math.Max(width, 1), Math.Max(height, 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            if (cfg.OverlayBackgroundAlpha > 0)
            {
                using var bg = new SolidBrush(Color.FromArgb(cfg.OverlayBackgroundAlpha, 12, 12, 16));
                using var path = RoundedRect(new RectangleF(0, 0, bmp.Width - 1, bmp.Height - 1), 5f * scale);
                g.FillPath(bg, path);
            }

            float y = pad;
            foreach (var l in lines)
            {
                DrawText(g, l.Label, font, l.LabelColor, pad, y, fmt, scale);
                DrawText(g, l.Temp, font, l.TempColor, tempX, y, fmt, scale);
                if (l.Extra.Length > 0) DrawText(g, l.Extra, font, Secondary, extraX, y, fmt, scale);
                y += lineH;
            }
        }

        _bitmap?.Dispose();
        _bitmap = bmp;
        if (_shown) Apply();
    }

    /// <summary>Positions the overlay in the chosen corner of the given monitor.</summary>
    public void Place(Native.RECT monitor, Settings cfg, float scale)
    {
        if (_bitmap == null) return;
        int ox = (int)(cfg.OverlayOffsetX * scale), oy = (int)(cfg.OverlayOffsetY * scale);
        bool right = cfg.OverlayCorner is OverlayCorner.TopRight or OverlayCorner.BottomRight;
        bool bottom = cfg.OverlayCorner is OverlayCorner.BottomLeft or OverlayCorner.BottomRight;
        var p = new Native.POINT(
            right ? monitor.Right - _bitmap.Width - ox : monitor.Left + ox,
            bottom ? monitor.Bottom - _bitmap.Height - oy : monitor.Top + oy);

        if (p.X != _position.X || p.Y != _position.Y)
        {
            _position = p;
            if (_shown) Apply();
        }
    }

    private long _lastTopmostTick;

    public void ShowOverlay()
    {
        if (_bitmap == null) return;
        if (!_shown)
        {
            _shown = true;
            Apply();
            Native.ShowWindow(Handle, Native.SW_SHOWNOACTIVATE);
            ReassertTopmost();
            return;
        }
        // While already shown, re-assert topmost at most every few seconds. Calling SetWindowPos on
        // a fullscreen D3D game every tick can cause a visible frame hitch, so we throttle it.
        if (Environment.TickCount64 - _lastTopmostTick >= 3000)
            ReassertTopmost();
    }

    /// <summary>Called on a real foreground change (cheap, and needed to get back on top).</summary>
    public void ReassertTopmost()
    {
        _lastTopmostTick = Environment.TickCount64;
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void HideOverlay()
    {
        if (!_shown) return;
        _shown = false;
        Native.ShowWindow(Handle, Native.SW_HIDE);
    }

    private void Apply()
    {
        if (_bitmap == null) return;
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = _bitmap.GetHbitmap(Color.FromArgb(0));
        IntPtr old = Native.SelectObject(memDc, hBitmap);
        try
        {
            var size = new Native.SIZE(_bitmap.Width, _bitmap.Height);
            var src = new Native.POINT(0, 0);
            var pos = _position;
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = Native.AC_SRC_ALPHA
            };
            Native.UpdateLayeredWindow(Handle, screenDc, ref pos, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y,
        StringFormat fmt, float scale)
    {
        float o = Math.Max(1f, scale);
        using (var shadow = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
            g.DrawString(text, font, shadow, x + o, y + o, fmt);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, y, fmt);
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static string FormatTemp(float? t) => t.HasValue ? $"{Math.Round(t.Value),3:0}°C" : " --°C";

    private static string FormatExtra(float? load, float? power, Settings cfg)
    {
        var parts = new List<string>(2);
        if (cfg.OverlayShowLoad) parts.Add(load.HasValue ? $"{Math.Round(load.Value),3:0}%" : " --%");
        if (cfg.OverlayShowPower) parts.Add(power.HasValue ? $"{Math.Round(power.Value),3:0}W" : " --W");
        return string.Join("  ", parts);
    }

    internal static Color TempColor(float? t, int warn, int hot) =>
        t is null ? Secondary : t >= hot ? Hot : t >= warn ? Warn : Normal;

    protected override void Dispose(bool disposing)
    {
        if (disposing) _bitmap?.Dispose();
        base.Dispose(disposing);
    }
}
