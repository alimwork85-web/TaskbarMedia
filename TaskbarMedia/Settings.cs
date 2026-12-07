using System.IO;
using System.Text.Json;

namespace TaskbarMedia;

/// <summary>User options kept in %AppData%\TaskbarMedia\settings.json. Missing or damaged file = defaults.</summary>
internal static class Settings
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarMedia");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    public static bool HideOnFullscreen { get; set; } = true;
    public static bool HotkeyEnabled { get; set; } = true;
    /// <summary>"Album" or "Windows".</summary>
    public static string AccentMode { get; set; } = "Album";
    /// <summary>"TopLeft" | "TopCenter" | "TopRight" | "BottomLeft" | "BottomCenter" | "BottomRight".</summary>
    public static string Position { get; set; } = "TopCenter";
    /// <summary>When the island shows: "Always" (while something plays), "TrackChange" (a few seconds per new song) or "Manual" (tray icon / hotkey).</summary>
    public static string IslandMode { get; set; } = "Always";
    /// <summary>Large panel shape: "Normal", "Capsule", or "Sharp".</summary>
    public static string PanelShape { get; set; } = "Normal";
    /// <summary>How the quick bar's cover opens the large panel: "Click" or "Hover".</summary>
    public static string PanelOpen { get; set; } = "Click";
    /// <summary>Look of the large panel: "Disc", "Ribbon", "Cassette", "Wave", "Card", or "Minimal".</summary>
    public static string Style { get; set; } = "Disc";
    /// <summary>Look of the collapsed island bar: "Match", "Disc", "Ribbon", or "Minimal".</summary>
    public static string BarStyle { get; set; } = "Match";
    /// <summary>Seek bar look on the large panel: "Squiggle" (living sine wave) or "Line".</summary>
    public static string ProgressStyle { get; set; } = "Squiggle";
    /// <summary>Real-audio spectrum style: "Plasma", "Orb", or "Off".</summary>
    public static string SpectrumStyle { get; set; } = "Plasma";
    /// <summary>Show live synced lyrics from LRCLIB on the large panel when available.</summary>
    public static bool ShowLyrics { get; set; } = true;
    /// <summary>Keep the large panel pinned open instead of collapsing back to the capsule.</summary>
    public static bool PanelPinned { get; set; } = false;
    /// <summary>Volume target: "Master" (system volume) or "App" (active player session, with fallback to Master).</summary>
    public static string VolumeMode { get; set; } = "Master";

    private sealed class Data
    {
        public bool HideOnFullscreen { get; set; } = true;
        public bool HotkeyEnabled { get; set; } = true;
        public string AccentMode { get; set; } = "Album";
        public string Position { get; set; } = "TopCenter";
        public string IslandMode { get; set; } = "Always";
        public string PanelShape { get; set; } = "Normal";
        public string PanelOpen { get; set; } = "Click";
        public string Style { get; set; } = "Disc";
        public string BarStyle { get; set; } = "Match";
        public string ProgressStyle { get; set; } = "Squiggle";
        public string SpectrumStyle { get; set; } = "Plasma";
        public bool ShowLyrics { get; set; } = true;
        public bool PanelPinned { get; set; } = false;
        public string VolumeMode { get; set; } = "Master";
    }

    public static void Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var d = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath));
            if (d == null) return;
            HideOnFullscreen = d.HideOnFullscreen;
            HotkeyEnabled = d.HotkeyEnabled;
            AccentMode = d.AccentMode is "Windows" or "Black" or "Glass" ? d.AccentMode : "Album";
            PanelOpen = d.PanelOpen == "Hover" ? "Hover" : "Click";
            PanelShape = d.PanelShape is "Capsule" or "Sharp" ? d.PanelShape : "Normal";
            Style = d.Style is "Ribbon" or "Cassette" or "Wave" or "Card" or "Minimal" ? d.Style : d.Style == "Dock" ? "Wave" : "Disc";
            BarStyle = d.BarStyle is "Disc" or "Ribbon" or "Minimal" ? d.BarStyle : "Match";
            ProgressStyle = d.ProgressStyle == "Line" ? "Line" : "Squiggle";
            SpectrumStyle = d.SpectrumStyle is "Orb" or "Off" ? d.SpectrumStyle : "Plasma";
            ShowLyrics = d.ShowLyrics;
            PanelPinned = d.PanelPinned;
            VolumeMode = d.VolumeMode == "App" ? "App" : "Master";
            Position = d.Position is "TopLeft" or "TopCenter" or "TopRight" or "BottomLeft" or "BottomCenter" or "BottomRight" ? d.Position : "TopCenter";
            IslandMode = d.IslandMode is "TrackChange" or "Manual" ? d.IslandMode : "Always";
        }
        catch (Exception)
        {
            // Damaged file: keep the defaults.
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var d = new Data
            {
                HideOnFullscreen = HideOnFullscreen,
                HotkeyEnabled = HotkeyEnabled,
                AccentMode = AccentMode,
                Position = Position,
                IslandMode = IslandMode,
                PanelShape = PanelShape,
                PanelOpen = PanelOpen,
                Style = Style,
                BarStyle = BarStyle,
                ProgressStyle = ProgressStyle,
                SpectrumStyle = SpectrumStyle,
                ShowLyrics = ShowLyrics,
                PanelPinned = PanelPinned,
                VolumeMode = VolumeMode,
            };
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception)
        {
            // Saving is best-effort; the app keeps working with the in-memory values.
        }
    }
}
