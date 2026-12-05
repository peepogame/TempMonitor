using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace TempMonitor;

/// <summary>
/// A borderless popup with a CPU graph stacked over a GPU graph. Opened by left-clicking a tray
/// icon; closes when it loses focus. Renders only while visible, so it adds no steady-state cost.
/// Mouse wheel zooms (centered on the cursor), drag pans, double-click resets, hover shows a value.
/// </summary>
internal sealed class Dashboard : Form
{
    private const int PadOuter = 12;
    private const int SectionGap = 12;
    private const int TextH = 58;
    private const int GraphH = 120;

    private readonly Settings _cfg;
    private readonly History _cpu, _gpu;
    private readonly float[] _cpuScratch, _gpuScratch;

    private Snapshot _snap;
    private readonly GraphPanel _cpuPanel, _gpuPanel;

    public Dashboard(Settings cfg, History cpu, History gpu)
    {
        _cfg = cfg;
        _cpu = cpu;
        _gpu = gpu;
        _cpuScratch = new float[cpu.Capacity];
        _gpuScratch = new float[gpu.Capacity];

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(16, 16, 20);
        Opacity = 0.96;
        Font = new Font("Segoe UI", 9f);
        KeyPreview = true;

        int w = 400;
        int sectionH = TextH + GraphH;
        Width = w;
        Height = PadOuter * 2 + sectionH * 2 + SectionGap;

        _cpuPanel = new GraphPanel(cfg, "CPU", TrayApp.CpuAccentC, cfg.CpuWarnC, cfg.CpuHotC)
        {
            Left = PadOuter, Top = PadOuter, Width = w - PadOuter * 2, Height = sectionH,
        };
        _gpuPanel = new GraphPanel(cfg, "GPU", TrayApp.GpuAccentC, cfg.GpuWarnC, cfg.GpuHotC)
        {
            Left = PadOuter, Top = PadOuter + sectionH + SectionGap, Width = w - PadOuter * 2, Height = sectionH,
        };
        Controls.Add(_cpuPanel);
        Controls.Add(_gpuPanel);

        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    protected override bool ShowWithoutActivation => false;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW; // keep off alt-tab / taskbar
            cp.ClassStyle |= 0x20000;              // CS_DROPSHADOW
            return cp;
        }
    }

    public void ShowAt(Point anchorNearTray)
    {
        RefreshData();
        var wa = Screen.FromPoint(anchorNearTray).WorkingArea;
        int x = Math.Min(Math.Max(anchorNearTray.X - Width / 2, wa.Left + 4), wa.Right - Width - 4);
        int y = anchorNearTray.Y - Height - 16;              // sit higher above the taskbar
        if (y < wa.Top + 4) y = anchorNearTray.Y + 12;       // taskbar on top: drop below
        Location = new Point(x, y);
        Show();
        Activate();
    }

    public void UpdateData(Snapshot s)
    {
        _snap = s;
        if (Visible) RefreshData();
    }

    private void RefreshData()
    {
        int n = _cpu.CopyTo(_cpuScratch);
        _cpuPanel.SetData(_cpuScratch, n, _cpu.Compute(), _snap.CpuTemp, _snap.CpuLoad, _snap.CpuPower,
            _snap.CpuMaxCore, "hot core", _cfg.HistorySpanSeconds);
        n = _gpu.CopyTo(_gpuScratch);
        _gpuPanel.SetData(_gpuScratch, n, _gpu.Compute(), _snap.GpuTemp, _snap.GpuLoad, _snap.GpuPower,
            _snap.GpuHotSpot, "hot spot", _cfg.HistorySpanSeconds);
    }

    public long HiddenAtTick { get; private set; }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        HiddenAtTick = Environment.TickCount64;
        Hide(); // click-away closes
    }

    protected override void SetVisibleCore(bool value)
    {
        // Never truly dispose; just hide, so reopening is instant.
        base.SetVisibleCore(value);
    }

    // ------------------------------------------------------------------ graph panel

    private sealed class GraphPanel : Control
    {
        private readonly Settings _cfg;
        private readonly string _name;
        private readonly Color _accent;
        private readonly int _warn, _hot;

        private float[] _data = [];
        private int _count;
        private History.Stats _stats;
        private float? _cur, _load, _power, _secondary;
        private string _secondaryLabel = "";
        private int _spanSeconds;

        // view window over the sample array, in sample units
        private float _viewStart;   // index of first visible sample (float for smooth pan)
        private float _viewLen;     // number of visible samples
        private bool _userZoomed;
        private int _dragX = -1;
        private float _dragStart;
        private int _hoverX = -1;

        private static readonly Color Grid = Color.FromArgb(38, 38, 46);
        private static readonly Color TextDim = Color.FromArgb(150, 150, 160);
        private static readonly Color TextMain = Color.FromArgb(235, 235, 240);
        private static readonly Color WarnC = Color.FromArgb(255, 170, 0);
        private static readonly Color HotC = Color.FromArgb(255, 70, 70);

        public GraphPanel(Settings cfg, string name, Color accent, int warn, int hot)
        {
            _cfg = cfg; _name = name; _accent = accent; _warn = warn; _hot = hot;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetData(float[] data, int count, History.Stats stats, float? cur, float? load,
            float? power, float? secondary, string secondaryLabel, int spanSeconds)
        {
            _data = data; _count = count; _stats = stats;
            _cur = cur; _load = load; _power = power; _secondary = secondary;
            _secondaryLabel = secondaryLabel; _spanSeconds = spanSeconds;

            if (!_userZoomed || _viewLen < 2)
            {
                _viewStart = 0;
                _viewLen = Math.Max(2, count);
            }
            else
            {
                // keep the right edge pinned to "now" while new samples arrive
                _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, count - _viewLen));
            }
            Invalidate();
        }

        private RectangleF GraphRect => new(0, TextH, Width, Height - TextH);

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_count < 4) return; // nothing meaningful to zoom into yet
            var gr = GraphRect;
            float frac = Math.Clamp((e.X - gr.Left) / Math.Max(1f, gr.Width), 0f, 1f);
            float anchor = _viewStart + frac * _viewLen;            // sample under the cursor
            float factor = e.Delta > 0 ? 0.8f : 1.25f;              // wheel up = zoom in
            float minLen = Math.Min(4f, _count);                    // keep min <= max
            float newLen = Math.Clamp(_viewLen * factor, minLen, _count);
            _viewStart = anchor - frac * newLen;
            _viewLen = newLen;
            _viewStart = Math.Clamp(_viewStart, 0, Math.Max(0, _count - _viewLen));
            _userZoomed = _viewLen < _count - 0.5f;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { _dragX = e.X; _dragStart = _viewStart; }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _hoverX = e.X;
            if (_dragX >= 0 && _count > 1)
            {
                var gr = GraphRect;
                float perPx = _viewLen / Math.Max(1f, gr.Width);
                _viewStart = Math.Clamp(_dragStart - (e.X - _dragX) * perPx, 0, Math.Max(0, _count - _viewLen));
                _userZoomed = true;
            }
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e) { _dragX = -1; }

        protected override void OnMouseLeave(EventArgs e) { _hoverX = -1; Invalidate(); }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            _userZoomed = false;
            _viewStart = 0; _viewLen = Math.Max(2, _count);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.FromArgb(16, 16, 20));

            Color curColor = _cur is null ? TextDim : _cur >= _hot ? HotC : _cur >= _warn ? WarnC : TextMain;

            // ---- header text: three tidy rows, no overlap ----
            using (var head = new Font(Font.FontFamily, 12f, FontStyle.Bold))
            using (var big = new Font(Font.FontFamily, 15f, FontStyle.Bold))
            using (var small = new Font(Font.FontFamily, 8.5f))
            using (var accentBrush = new SolidBrush(_accent))
            using (var curBrush = new SolidBrush(curColor))
            using (var dim = new SolidBrush(TextDim))
            {
                // row 0: name + big current temp (left),  min/max/avg (right)
                g.DrawString(_name, head, accentBrush, 0, 0);
                float nameW = g.MeasureString(_name, head).Width;
                string cur = _cur.HasValue ? $"{Math.Round(_cur.Value):0}°C" : "--°C";
                g.DrawString(cur, big, curBrush, nameW + 10, -2);

                if (_stats.Samples > 0)
                {
                    string stat = $"min {_stats.Min:0}   max {_stats.Max:0}   avg {_stats.Avg:0.0}°";
                    g.DrawString(stat, small, dim, Width, 4, RightAlign);
                }

                // row 1: load / power / secondary
                string line2 = $"load {Fmt(_load, "%")}      power {Fmt(_power, " W")}      {_secondaryLabel} {Fmt(_secondary, "°")}";
                g.DrawString(line2, small, dim, 0, 26);

                // row 2 (right): zoom hint, clear of everything above
                if (_userZoomed)
                    g.DrawString("zoomed · double-click to reset", small, dim, Width, 42, RightAlign);
            }

            var gr = GraphRect;
            DrawGrid(g, gr);
            if (_count < 2 || _stats.Samples == 0)
                DrawWaiting(g, gr);
            else
                DrawSeries(g, gr, curColor);
            DrawHover(g, gr);
        }

        private void DrawWaiting(Graphics g, RectangleF r)
        {
            string msg = _cur is null
                ? (_name == "CPU" ? "no CPU sensor — install PawnIO" : "no data yet")
                : "collecting data…";
            using var f = new Font(Font.FontFamily, 9f, FontStyle.Italic);
            using var b = new SolidBrush(TextDim);
            var sz = g.MeasureString(msg, f);
            g.DrawString(msg, f, b, r.Left + (r.Width - sz.Width) / 2, r.Top + (r.Height - sz.Height) / 2);
        }

        private void DrawGrid(Graphics g, RectangleF r)
        {
            if (!_cfg.DashShowGrid) return;
            using var pen = new Pen(Grid);
            for (int t = 20; t <= 100; t += 20)
            {
                float y = r.Bottom - (t / 100f) * r.Height;
                g.DrawLine(pen, r.Left, y, r.Right, y);
            }
        }

        private (float lo, float hi) YRange()
        {
            if (_cfg.DashFixedScale || _stats.Samples == 0) return (0f, 100f);
            float lo = MathF.Floor((_stats.Min - 3) / 5) * 5;
            float hi = MathF.Ceiling((_stats.Max + 3) / 5) * 5;
            return (Math.Max(0, lo), Math.Min(110, Math.Max(hi, lo + 10)));
        }

        private void DrawSeries(Graphics g, RectangleF r, Color color)
        {
            if (_count < 2) return;
            int first = (int)MathF.Floor(_viewStart);
            int last = (int)MathF.Ceiling(_viewStart + _viewLen);
            first = Math.Clamp(first, 0, _count - 1);
            last = Math.Clamp(last, 0, _count - 1);
            (float lo, float hi) = YRange();
            float range = Math.Max(1f, hi - lo);

            float X(float i) => r.Left + (i - _viewStart) / _viewLen * r.Width;
            float Y(float v) => r.Bottom - (v - lo) / range * r.Height;

            var pts = new List<PointF>(last - first + 1);
            for (int i = first; i <= last; i++)
            {
                float v = _data[i];
                if (float.IsNaN(v)) { FlushSegment(g, r, pts, color); continue; }
                pts.Add(new PointF(X(i), Y(v)));
            }
            FlushSegment(g, r, pts, color);

            // current-value dot at the right edge
            if (!float.IsNaN(_data[_count - 1]) && _viewStart + _viewLen >= _count - 0.5f)
            {
                using var dot = new SolidBrush(color);
                float px = X(_count - 1), py = Y(_data[_count - 1]);
                g.FillRectangle(dot, px - 2, py - 2, 4, 4); // square marker, matches no-round theme
            }
        }

        private void FlushSegment(Graphics g, RectangleF r, List<PointF> pts, Color color)
        {
            if (pts.Count >= 2)
            {
                if (_cfg.DashFill)
                {
                    var poly = new PointF[pts.Count + 2];
                    pts.CopyTo(poly, 0);
                    poly[pts.Count] = new PointF(pts[^1].X, r.Bottom);
                    poly[pts.Count + 1] = new PointF(pts[0].X, r.Bottom);
                    using var fill = new SolidBrush(Color.FromArgb(40, color));
                    g.FillPolygon(fill, poly);
                }
                using var pen = new Pen(color, _cfg.DashLineWidth) { LineJoin = LineJoin.Round };
                g.DrawLines(pen, pts.ToArray());
            }
            else if (pts.Count == 1)
            {
                using var b = new SolidBrush(color);
                g.FillRectangle(b, pts[0].X - 1, pts[0].Y - 1, 2, 2);
            }
            pts.Clear();
        }

        private void DrawHover(Graphics g, RectangleF r)
        {
            if (_hoverX < r.Left || _hoverX > r.Right || _count < 2) return;
            float frac = (_hoverX - r.Left) / r.Width;
            int idx = (int)Math.Round(_viewStart + frac * _viewLen);
            idx = Math.Clamp(idx, 0, _count - 1);
            float v = _data[idx];

            using var pen = new Pen(Color.FromArgb(90, 160, 160, 170));
            g.DrawLine(pen, _hoverX, r.Top, _hoverX, r.Bottom);
            if (float.IsNaN(v)) return;

            int agoSamples = _count - 1 - idx;
            float perSample = _count > 1 ? _spanSeconds / (float)(_count - 1) : 1f;
            int agoSec = (int)Math.Round(agoSamples * perSample);
            string label = agoSec <= 0 ? $"{v:0}°C now" : $"{v:0}°C  -{agoSec}s";

            using var small = new Font(Font.FontFamily, 8.25f);
            var sz = g.MeasureString(label, small);
            float bx = Math.Clamp(_hoverX + 6, r.Left, r.Right - sz.Width - 2);
            using var bg = new SolidBrush(Color.FromArgb(220, 30, 30, 38));
            using var tx = new SolidBrush(TextMain);
            g.FillRectangle(bg, bx, r.Top + 2, sz.Width + 4, sz.Height + 2);
            g.DrawString(label, small, tx, bx + 2, r.Top + 3);
        }

        private static readonly StringFormat RightAlign = new() { Alignment = StringAlignment.Far };
        private static string Fmt(float? v, string u) => v.HasValue ? $"{Math.Round(v.Value):0}{u}" : "--";
    }
}
