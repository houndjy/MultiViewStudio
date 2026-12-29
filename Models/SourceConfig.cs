using System.Text.Json.Serialization;

namespace MultiViewStudio.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceKind
{
    Empty,
    Web,
    Omt,
    Ndi,
    Srt,
    Rtmp,
    Local,
    Hls
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LayoutMode
{
    Grid2x2,
    Grid3x3,
    Top2Bottom5,
    // Legacy / mobile values retained for seamless cross-platform JSON import
    Top2Bottom4,
    Grid1x1,
    Main1Plus5,
    Main1Plus7,
    Top1Bottom2
}

public class SlotConfig
{
    public int Index { get; set; }
    public string Name { get; set; } = "CH 1";
    public SourceKind Kind { get; set; } = SourceKind.Empty;
    public string PlatformLabel { get; set; } = "NONE";
    public string Url { get; set; } = string.Empty;

    // Audio gain trim (0 ~ 200%)
    public int VolumeGain { get; set; } = 100;

    // Web-specific options
    public bool WebCropEnabled { get; set; } = false;
    public bool UseSharedWebSession { get; set; } = true;

    // SRT-specific options
    public int SrtLatencyMs { get; set; } = 120;
    public string SrtStreamId { get; set; } = string.Empty;
    public string SrtPassphrase { get; set; } = string.Empty;

    // OMT / NDI options (Full HQ by default)
    public bool OmtPreviewQuality { get; set; } = false;
    public bool NdiLowBandwidth { get; set; } = false;

    // Local file options
    public string LocalWatchFolder { get; set; } = string.Empty;
    public bool LocalLoop { get; set; } = true;
    public bool LocalAutoNext { get; set; } = false;
    public double LocalSpeed { get; set; } = 1.0;

    // Monitoring options (backward compatible default: enabled)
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
        "NDI" => "#0EA5E9",
        "SRT" => "#10B981",
        "RTMP" => "#F59E0B",
        "HLS" => "#06B6D4",
        "LOCAL" => "#EC4899",
        _ => "#475569"
    };
}
