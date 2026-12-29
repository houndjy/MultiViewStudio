using System.Text.Json.Serialization;

namespace MultiViewStudio.Mac.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceKind { Empty, Web, Omt, Ndi, Srt, Rtmp, Local, Hls }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LayoutMode { Grid2x2, Grid3x3, Top2Bottom5, Top2Bottom4, Grid1x1, Main1Plus5, Main1Plus7, Top1Bottom2 }

public class SlotConfig
{
    public int Index { get; set; }
    public string Name { get; set; } = "빈 슬롯";
    public SourceKind Kind { get; set; } = SourceKind.Empty;
    public string PlatformLabel { get; set; } = "NONE";
    public string Url { get; set; } = string.Empty;
    public int VolumeGain { get; set; } = 100;
    public bool WebCropEnabled { get; set; } = false;
    public int SrtLatencyMs { get; set; } = 120;
    public string SrtStreamId { get; set; } = string.Empty;
    public string SrtPassphrase { get; set; } = string.Empty;
    public bool OmtPreviewQuality { get; set; } = false;
    public string LocalWatchFolder { get; set; } = string.Empty;
    public bool LocalLoop { get; set; } = true;
    public double LocalSpeed { get; set; } = 1.0;
    public bool EnableBlackAlert { get; set; } = true;

    public SlotConfig Clone() => (SlotConfig)MemberwiseClone();

    public string GetBadgeHex() => (PlatformLabel ?? "NONE").ToUpperInvariant() switch
    {
        "YOUTUBE" => "#EF4444",
        "TWITCH" => "#9333EA",
        "SOOP" => "#2563EB",
        "KICK" => "#16A34A",
        "X" => "#334155",
        "FACEBOOK" => "#1D4ED8",
        "OMT" => "#06B6D4",
        "SRT" => "#10B981",
        "RTMP" => "#F59E0B",
        "HLS" => "#06B6D4",
        "LOCAL" => "#EC4899",
        _ => "#475569"
    };
}

public class AppSettings
{
    public string Language { get; set; } = "ko";
    public bool IsDarkTheme { get; set; } = true;
    public LayoutMode LastLayout { get; set; } = LayoutMode.Grid2x2;
    public string LastPresetName { get; set; } = "기본 멀티뷰 (2x2)";
    public bool ShowStatsOverlay { get; set; } = true;
    public bool CleanView { get; set; } = false;
    public bool HoverLock { get; set; } = false;
    public bool ShowClock { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;
    public bool ShowVuMeters { get; set; } = true;
    public bool PreferOmtPreviewStream { get; set; } = false;
    public bool AutoSnapshotOnBlack { get; set; } = false;
    public int AutoReconnectSeconds { get; set; } = 3;
    public bool EnableHttpApi { get; set; } = false;
    public int HttpApiPort { get; set; } = 8090;
    public string HttpApiKey { get; set; } = string.Empty;
}

public class PresetProfile
{
    public string Name { get; set; } = "기본 멀티뷰 (2x2)";
    public LayoutMode Layout { get; set; } = LayoutMode.Grid2x2;
    public List<SlotConfig> Slots { get; set; } = new();

    public static List<PresetProfile> CreateDefaults()
    {
        var moviesDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies");
        var baseSlots = new List<SlotConfig>
        {
            new() { Index = 0, Name = "CH 1", Kind = SourceKind.Web, PlatformLabel = "YouTube", Url = "https://www.youtube.com/live" },
            new() { Index = 1, Name = "CH 2", Kind = SourceKind.Web, PlatformLabel = "Twitch", Url = "https://www.twitch.tv/" },
            new() { Index = 2, Name = "CH 3", Kind = SourceKind.Web, PlatformLabel = "SOOP", Url = "https://www.sooplive.co.kr/" },
            new() { Index = 3, Name = "CH 4", Kind = SourceKind.Omt, PlatformLabel = "OMT", Url = "" },
            new() { Index = 4, Name = "CH 5", Kind = SourceKind.Srt, PlatformLabel = "SRT", Url = "" },
            new() { Index = 5, Name = "CH 6", Kind = SourceKind.Rtmp, PlatformLabel = "RTMP", Url = "" },
            new() { Index = 6, Name = "CH 7", Kind = SourceKind.Web, PlatformLabel = "Kick", Url = "https://kick.com/" },
            new() { Index = 7, Name = "CH 8", Kind = SourceKind.Web, PlatformLabel = "X", Url = "https://x.com/" },
            new() { Index = 8, Name = "CH 9", Kind = SourceKind.Local, PlatformLabel = "LOCAL", Url = "", LocalWatchFolder = moviesDir }
        };

        return new List<PresetProfile>
        {
            new() { Name = "기본 멀티뷰 (2x2)", Layout = LayoutMode.Grid2x2, Slots = baseSlots.Select(s => s.Clone()).ToList() },
            new() { Name = "멀티뷰 관제 (3x3)", Layout = LayoutMode.Grid3x3, Slots = baseSlots.Select(s => s.Clone()).ToList() },
            new() { Name = "빅2 + 스몰5 관제 (2+5)", Layout = LayoutMode.Top2Bottom5, Slots = baseSlots.Select(s => s.Clone()).ToList() }
        };
    }

    public void EnsureNineSlots()
    {
        Slots ??= new List<SlotConfig>();
        if (Slots.Count > 9) Slots.RemoveRange(9, Slots.Count - 9);
        for (int i = 0; i < Slots.Count; i++)
            Slots[i] ??= new SlotConfig { Index = i, Name = $"CH {i + 1}", Kind = SourceKind.Empty, PlatformLabel = "NONE" };
        while (Slots.Count < 9)
        {
            int idx = Slots.Count;
            Slots.Add(new SlotConfig { Index = idx, Name = $"CH {idx + 1}", Kind = SourceKind.Empty, PlatformLabel = "NONE" });
        }
        for (int i = 0; i < 9; i++) Slots[i].Index = i;
    }
}
