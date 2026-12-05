using System.Diagnostics;
using Microsoft.Win32;

namespace TempMonitor;

internal sealed class TrayApp : ApplicationContext
{
    private const int HotkeyToggleOverlay = 1;

    internal static readonly Color CpuAccentC = Color.FromArgb(79, 195, 247);
    internal static readonly Color GpuAccentC = Color.FromArgb(118, 185, 0);
    private static readonly Color CpuAccent = CpuAccentC;
    private static readonly Color GpuAccent = GpuAccentC;
    private static readonly Color Warn = Color.FromArgb(255, 170, 0);
    private static readonly Color Hot = Color.FromArgb(255, 60, 60);

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow",
        "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd", "#32768",
    };

    private readonly Settings _settings;
    private readonly OverlayWindow _overlay;
    private readonly NotifyIcon _cpuIcon, _gpuIcon;
    private readonly IconState _cpuState = new(), _gpuState = new();
    private readonly ContextMenuStrip _menu;
    private readonly SensorReader _reader;
    private readonly Native.WinEventDelegate _winEventProc; // keep alive: called from native code
    private readonly IntPtr _winEventHook;
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly Dictionary<IntPtr, string> _processNameCache = [];

    private History _cpuHistory, _gpuHistory;
    private Dashboard? _dashboard;

    private Snapshot? _last;
    private bool _hotkeyHidden;
    private bool _gameFocused;
    private bool _lightTaskbar;
    private bool _startupEnabled;
    private bool _warnedAboutCpu;

    private sealed class IconState
    {
        public string Key = "";
        public Icon? Icon;
    }

    public TrayApp()
    {
        _settings = Settings.Load();
        _lightTaskbar = ReadLightTaskbar();
        _startupEnabled = Startup.IsEnabled();

        _overlay = new OverlayWindow();
        _overlay.HotkeyPressed += OnHotkey;
        Native.RegisterHotKey(_overlay.Handle, HotkeyToggleOverlay,
            Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT, (uint)Keys.O);

        _cpuHistory = new History(_settings.HistorySampleCount);
        _gpuHistory = new History(_settings.HistorySampleCount);

        _menu = BuildMenu();
        _gpuIcon = new NotifyIcon { ContextMenuStrip = _menu, Text = "GPU temperature" };
        _cpuIcon = new NotifyIcon { ContextMenuStrip = _menu, Text = "CPU temperature" };
        _cpuIcon.MouseClick += OnIconClick;
        _gpuIcon.MouseClick += OnIconClick;
        UpdateIcon(_cpuIcon, _cpuState, null, CpuAccent, _settings.CpuWarnC, _settings.CpuHotC);
        UpdateIcon(_gpuIcon, _gpuState, null, GpuAccent, _settings.GpuWarnC, _settings.GpuHotC);
        _gpuIcon.Visible = true;
        _cpuIcon.Visible = true;

        _winEventProc = (_, _, _, _, _, _, _) => EvaluateOverlay();
        _winEventHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _reader = new SensorReader(_settings.UpdateIntervalMs, OnSnapshot);
    }

    // ---------------------------------------------------------------- sensors -> UI

    private void OnSnapshot(Snapshot s)
    {
        _last = s;

        _cpuHistory.Add(s.CpuTemp);
        _gpuHistory.Add(s.GpuTemp);
        _dashboard?.UpdateData(s);

        UpdateIcon(_cpuIcon, _cpuState, s.CpuTemp, CpuAccent, _settings.CpuWarnC, _settings.CpuHotC);
        UpdateIcon(_gpuIcon, _gpuState, s.GpuTemp, GpuAccent, _settings.GpuWarnC, _settings.GpuHotC);

        _cpuIcon.Text = Truncate($"{s.CpuName}\n{F(s.CpuTemp, "°C")} (hottest core {F(s.CpuMaxCore, "°C")})\n" +
                                 $"Load {F(s.CpuLoad, "%")}   Power {F(s.CpuPower, " W")}");
        _gpuIcon.Text = Truncate($"{s.GpuName}\n{F(s.GpuTemp, "°C")} (hot spot {F(s.GpuHotSpot, "°C")})\n" +
                                 $"Load {F(s.GpuLoad, "%")}   Power {F(s.GpuPower, " W")}");

        EvaluateOverlay();

        if (!_warnedAboutCpu && s.CpuTemp == null)
        {
            _warnedAboutCpu = true;
            if (!PawnIoInstalled())
            {
                _cpuIcon.ShowBalloonTip(10000, "CPU temperature unavailable",
                    "Install the PawnIO driver (right-click > Install PawnIO driver), then restart TempMonitor.",
                    ToolTipIcon.Warning);
            }
        }
    }

    private void UpdateIcon(NotifyIcon ni, IconState state, float? temp, Color accent, int warn, int hot)
    {
        string text = temp.HasValue ? Math.Round(temp.Value).ToString("0") : "--";
        Color color = temp is null ? Color.Gray
            : temp >= hot ? Hot
            : temp >= warn ? Warn
            : _lightTaskbar ? Color.Black : Color.White;
        int size = SystemInformation.SmallIconSize.Width;

        string key = $"{text}|{color.ToArgb()}|{size}";
        if (key == state.Key) return; // nothing changed: skip the redraw
        state.Key = key;

        var old = state.Icon;
        state.Icon = TrayIconRenderer.Render(text, color, accent, size);
        ni.Icon = state.Icon;
        if (old != null)
        {
            Native.DestroyIcon(old.Handle);
            old.Dispose();
        }
    }

    // ---------------------------------------------------------------- dashboard

    private void OnIconClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        // If the popup just closed itself (deactivated by this very click), treat the click as "close".
        if (_dashboard != null && (Environment.TickCount64 - _dashboard.HiddenAtTick) < 250)
            return;
        if (_dashboard is { Visible: true })
        {
            _dashboard.Hide();
            return;
        }
        _dashboard ??= new Dashboard(_settings, _cpuHistory, _gpuHistory);
        if (_last is { } s) _dashboard.UpdateData(s);
        _dashboard.ShowAt(Cursor.Position);
    }

    private void RebuildHistories()
    {
        _cpuHistory = new History(_settings.HistorySampleCount);
        _gpuHistory = new History(_settings.HistorySampleCount);
        if (_dashboard != null)
        {
            _dashboard.Dispose();
            _dashboard = null; // recreated on next open with the new buffers
        }
    }

    // ---------------------------------------------------------------- overlay

    private void EvaluateOverlay()
    {
        if (_last is not { } snap || _settings.OverlayMode == OverlayMode.Off || _hotkeyHidden)
        {
            _overlay.HideOverlay();
            return;
        }

        IntPtr fg = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _ownPid && _overlay.IsShown)
        {
            // Our own tray menu has focus; keep the current state, just refresh the numbers.
            RenderOverlayOn(fg, snap);
            return;
        }

        bool show = _settings.OverlayMode == OverlayMode.Always || IsGameWindow(fg, pid);
        if (!show)
        {
            _overlay.HideOverlay();
            return;
        }

        RenderOverlayOn(fg, snap);
        _overlay.ShowOverlay();
    }

    private void RenderOverlayOn(IntPtr hwnd, Snapshot snap)
    {
        var monitor = Native.GetMonitorRect(hwnd, out var hMon);
        float scale = Native.GetMonitorScale(hMon);
        _overlay.Render(snap, _settings, scale);
        _overlay.Place(monitor, _settings, scale);
    }

    /// <summary>A "game" here is any focused window covering its whole monitor (fullscreen or borderless).</summary>
    private bool IsGameWindow(IntPtr hwnd, uint pid)
    {
        if (hwnd == IntPtr.Zero || pid == 0 || pid == _ownPid || Native.IsIconic(hwnd)) return false;
        if (ShellClasses.Contains(Native.GetClassName(hwnd))) return false;

        if (!_processNameCache.TryGetValue(hwnd, out var name))
        {
            if (_processNameCache.Count > 64) _processNameCache.Clear();
            name = Native.GetProcessName(pid);
            _processNameCache[hwnd] = name;
        }
        if (_settings.ExcludedProcesses.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (Native.SHQueryUserNotificationState(out int state) == 0 && state == Native.QUNS_RUNNING_D3D_FULL_SCREEN)
            return true;

        if (!Native.GetWindowRect(hwnd, out var r)) return false;
        var m = Native.GetMonitorRect(hwnd, out _);
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    private void OnHotkey(int id)
    {
        if (id != HotkeyToggleOverlay) return;
        _hotkeyHidden = !_hotkeyHidden;
        EvaluateOverlay();
    }

    // ---------------------------------------------------------------- menu

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };

        var overlay = new ToolStripMenuItem("Overlay");
        AddRadio(overlay, "Auto (fullscreen games)", () => _settings.OverlayMode == OverlayMode.Auto,
            () => _settings.OverlayMode = OverlayMode.Auto);
        AddRadio(overlay, "Always on top", () => _settings.OverlayMode == OverlayMode.Always,
            () => _settings.OverlayMode = OverlayMode.Always);
        AddRadio(overlay, "Off", () => _settings.OverlayMode == OverlayMode.Off,
            () => _settings.OverlayMode = OverlayMode.Off);
        overlay.DropDownItems.Add(new ToolStripSeparator());

        var position = new ToolStripMenuItem("Position");
        foreach (var (label, corner) in new[]
                 {
                     ("Top left", OverlayCorner.TopLeft), ("Top right", OverlayCorner.TopRight),
                     ("Bottom left", OverlayCorner.BottomLeft), ("Bottom right", OverlayCorner.BottomRight),
                 })
        {
            AddRadio(position, label, () => _settings.OverlayCorner == corner, () => _settings.OverlayCorner = corner);
        }
        overlay.DropDownItems.Add(position);

        var size = new ToolStripMenuItem("Text size");
        foreach (var (label, pt) in new[] { ("Small", 9f), ("Medium", 11f), ("Large", 14f), ("Extra large", 18f) })
        {
            AddRadio(size, label, () => Math.Abs(_settings.OverlayFontSize - pt) < 0.01f,
                () => _settings.OverlayFontSize = pt);
        }
        overlay.DropDownItems.Add(size);

        var bg = new ToolStripMenuItem("Background");
        foreach (var (label, alpha) in new[] { ("None", 0), ("Light", 90), ("Medium", 150), ("Dark", 210) })
        {
            AddRadio(bg, label, () => _settings.OverlayBackgroundAlpha == alpha,
                () => _settings.OverlayBackgroundAlpha = alpha);
        }
        overlay.DropDownItems.Add(bg);

        AddRadio(overlay, "Show load %", () => _settings.OverlayShowLoad,
            () => _settings.OverlayShowLoad = !_settings.OverlayShowLoad);
        AddRadio(overlay, "Show power (W)", () => _settings.OverlayShowPower,
            () => _settings.OverlayShowPower = !_settings.OverlayShowPower);
        overlay.DropDownItems.Add(new ToolStripSeparator());
        overlay.DropDownItems.Add(new ToolStripMenuItem("Ctrl+Shift+O hides / shows the overlay") { Enabled = false });
        menu.Items.Add(overlay);

        var interval = new ToolStripMenuItem("Update interval");
        foreach (var (label, ms) in new[] { ("0.5 s", 500), ("1 s", 1000), ("2 s", 2000), ("5 s", 5000) })
        {
            AddRadio(interval, label, () => _settings.UpdateIntervalMs == ms, () =>
            {
                _settings.UpdateIntervalMs = ms;
                _reader.IntervalMs = ms;
                RebuildHistories(); // Auto span depends on the interval
            });
        }
        menu.Items.Add(interval);

        var dash = new ToolStripMenuItem("Dashboard (left-click an icon)");

        var hist = new ToolStripMenuItem("Graph history");
        foreach (var (label, secs) in new[] { ("Auto", 0), ("60 s", 60), ("2 min", 120), ("5 min", 300) })
        {
            AddRadio(hist, label, () => _settings.HistorySeconds == secs, () =>
            {
                _settings.HistorySeconds = secs;
                RebuildHistories();
            });
        }
        dash.DropDownItems.Add(hist);

        var line = new ToolStripMenuItem("Line thickness");
        foreach (var (label, w) in new[] { ("Thin", 1f), ("Normal", 1.5f), ("Thick", 2.5f) })
        {
            AddRadio(line, label, () => Math.Abs(_settings.DashLineWidth - w) < 0.01f,
                () => _settings.DashLineWidth = w);
        }
        dash.DropDownItems.Add(line);

        AddRadio(dash, "Fill under line", () => _settings.DashFill, () => _settings.DashFill = !_settings.DashFill);
        AddRadio(dash, "Grid lines", () => _settings.DashShowGrid, () => _settings.DashShowGrid = !_settings.DashShowGrid);
        AddRadio(dash, "Fixed 0-100 scale", () => _settings.DashFixedScale,
            () => _settings.DashFixedScale = !_settings.DashFixedScale);
        dash.DropDownItems.Add(new ToolStripSeparator());
        dash.DropDownItems.Add(new ToolStripMenuItem("Wheel = zoom, drag = pan, double-click = reset") { Enabled = false });
        menu.Items.Add(dash);

        var startup = new ToolStripMenuItem("Start with Windows");
        startup.Click += (_, _) =>
        {
            bool ok = _startupEnabled ? Startup.Disable() : Startup.Enable();
            _startupEnabled = Startup.IsEnabled();
            if (!ok)
                MessageBox.Show("Could not update the startup task.", "TempMonitor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        menu.Items.Add(startup);

        var settingsFile = new ToolStripMenuItem("Edit settings file (applies on restart)");
        settingsFile.Click += (_, _) =>
        {
            _settings.Save();
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Settings.FilePath}\"") { UseShellExecute = true });
        };
        menu.Items.Add(settingsFile);

        var pawn = new ToolStripMenuItem("Install PawnIO driver (needed for CPU temp)...");
        pawn.Click += (_, _) => Process.Start(new ProcessStartInfo("https://pawnio.eu/") { UseShellExecute = true });
        menu.Items.Add(pawn);

        menu.Items.Add(new ToolStripSeparator());
        var exit = new ToolStripMenuItem("Exit");
        exit.Click += (_, _) => ExitThread();
        menu.Items.Add(exit);

        menu.Opening += (_, _) =>
        {
            startup.Checked = _startupEnabled;
            pawn.Visible = _last?.CpuTemp == null && !PawnIoInstalled();
            RefreshChecks(menu.Items);
        };
        return menu;
    }

    private void AddRadio(ToolStripMenuItem parent, string text, Func<bool> isChecked, Action apply)
    {
        var item = new ToolStripMenuItem(text) { Tag = isChecked };
        item.Click += (_, _) =>
        {
            apply();
            _settings.Save();
            EvaluateOverlay();
            if (_dashboard is { Visible: true }) _dashboard.Invalidate(true);
        };
        parent.DropDownItems.Add(item);
    }

    private static void RefreshChecks(ToolStripItemCollection items)
    {
        foreach (ToolStripItem i in items)
        {
            if (i is not ToolStripMenuItem mi) continue;
            if (mi.Tag is Func<bool> f) mi.Checked = f();
            if (mi.HasDropDownItems) RefreshChecks(mi.DropDownItems);
        }
    }

    // ---------------------------------------------------------------- helpers

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        bool light = ReadLightTaskbar();
        if (light == _lightTaskbar) return;
        _lightTaskbar = light;
        _cpuState.Key = _gpuState.Key = ""; // force redraw with the new text color
        if (_last is { } s)
        {
            UpdateIcon(_cpuIcon, _cpuState, s.CpuTemp, CpuAccent, _settings.CpuWarnC, _settings.CpuHotC);
            UpdateIcon(_gpuIcon, _gpuState, s.GpuTemp, GpuAccent, _settings.GpuWarnC, _settings.GpuHotC);
        }
    }

    private static bool ReadLightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch
        {
            return false;
        }
    }

    private static bool PawnIoInstalled()
    {
        try { return LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled; }
        catch { return false; }
    }

    private static string F(float? v, string unit) => v.HasValue ? $"{Math.Round(v.Value):0}{unit}" : "--";

    private static string Truncate(string s) => s.Length <= 127 ? s : s[..127];

    protected override void ExitThreadCore()
    {
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        if (_winEventHook != IntPtr.Zero) Native.UnhookWinEvent(_winEventHook);
        Native.UnregisterHotKey(_overlay.Handle, HotkeyToggleOverlay);
        _reader.Dispose();

        _cpuIcon.Visible = false;
        _gpuIcon.Visible = false;
        _cpuIcon.Dispose();
        _gpuIcon.Dispose();
        foreach (var st in new[] { _cpuState, _gpuState })
        {
            if (st.Icon != null) Native.DestroyIcon(st.Icon.Handle);
            st.Icon?.Dispose();
        }

        _overlay.Close();
        _overlay.Dispose();
        _dashboard?.Dispose();
        _menu.Dispose();
        base.ExitThreadCore();
    }
}
