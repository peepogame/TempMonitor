using System.Text.Json;
using System.Text.Json.Serialization;

namespace TempMonitor;

public enum OverlayMode { Auto, Always, Off }

public enum OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight }

public sealed class Settings
{
    /// <summary>Auto = only while a fullscreen / borderless game is focused.</summary>
    public OverlayMode OverlayMode { get; set; } = OverlayMode.Auto;
    public OverlayCorner OverlayCorner { get; set; } = OverlayCorner.TopLeft;
    public int OverlayOffsetX { get; set; } = 12;
    public int OverlayOffsetY { get; set; } = 12;
    public float OverlayFontSize { get; set; } = 11f;
    /// <summary>0-255 alpha of the overlay background.</summary>
    public int OverlayBackgroundAlpha { get; set; } = 150;
    public bool OverlayShowLoad { get; set; } = true;
    public bool OverlayShowPower { get; set; } = false;

    public int UpdateIntervalMs { get; set; } = 2000;

    /// <summary>While a fullscreen game is focused, poll sensors this slowly to avoid in-game stutter.</summary>
    public int GameUpdateIntervalMs { get; set; } = 5000;

    /// <summary>Slow sensor polling to <see cref="GameUpdateIntervalMs"/> while a fullscreen game is focused.</summary>
    public bool SlowPollingInGame { get; set; } = true;

    /// <summary>Graph window in seconds. 0 = Auto (fixed sample cap, span = cap * interval).</summary>
    public int HistorySeconds { get; set; } = 0;

    // Dashboard personalization
    public float DashLineWidth { get; set; } = 1.5f;
    public bool DashFill { get; set; } = true;
    public bool DashShowGrid { get; set; } = true;
    public bool DashFixedScale { get; set; }  // false = auto-fit Y axis

    /// <summary>Samples kept when History is on Auto. Fixed so redraw cost stays flat.</summary>
    [JsonIgnore] public const int AutoSampleCap = 150;

    /// <summary>How many samples the ring buffer should hold for the current settings.</summary>
    [JsonIgnore]
    public int HistorySampleCount =>
        HistorySeconds <= 0
            ? AutoSampleCap
            : Math.Clamp((int)Math.Ceiling(HistorySeconds * 1000.0 / UpdateIntervalMs) + 1, 8, 4000);

    /// <summary>The time span the stored history covers, in seconds.</summary>
    [JsonIgnore]
    public int HistorySpanSeconds =>
        HistorySeconds <= 0 ? (int)Math.Round(AutoSampleCap * UpdateIntervalMs / 1000.0) : HistorySeconds;

    public int CpuWarnC { get; set; } = 85;
    public int CpuHotC { get; set; } = 95;
    public int GpuWarnC { get; set; } = 75;
    public int GpuHotC { get; set; } = 85;

    /// <summary>Fullscreen apps from these processes never trigger the overlay in Auto mode.</summary>
    public List<string> ExcludedProcesses { get; set; } =
    [
        "explorer", "chrome", "msedge", "firefox", "opera", "brave", "vivaldi",
        "vlc", "mpc-hc64", "mpc-be64", "PotPlayerMini64", "wmplayer", "Microsoft.Media.Player",
        "POWERPNT", "Teams", "ms-teams", "Zoom", "TempMonitor"
    ];

    [JsonIgnore]
    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TempMonitor");

    [JsonIgnore]
    public static string FilePath { get; } = Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.Settings);
                if (s != null)
                {
                    s.Normalize();
                    return s;
                }
            }
        }
        catch
        {
            // Corrupt or unreadable file: fall back to defaults.
        }
        var defaults = new Settings();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.Settings));
        }
        catch
        {
            // Not fatal: settings just won't persist.
        }
    }

    private void Normalize()
    {
        UpdateIntervalMs = Math.Clamp(UpdateIntervalMs, 250, 10000);
        OverlayFontSize = Math.Clamp(OverlayFontSize, 6f, 48f);
        OverlayBackgroundAlpha = Math.Clamp(OverlayBackgroundAlpha, 0, 255);
        ExcludedProcesses ??= [];
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
internal partial class SettingsJson : JsonSerializerContext;
