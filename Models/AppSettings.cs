namespace MultiViewStudio.Models;

public class AppSettings
{
    // Appearance & Window
    public string Language { get; set; } = "ko"; // "ko" or "en"
    public bool IsDarkTheme { get; set; } = true;
    public LayoutMode LastLayout { get; set; } = LayoutMode.Grid2x2;
    public string LastPresetName { get; set; } = "기본 멀티뷰 (2x2)";
    public bool ShowStatsOverlay { get; set; } = true;
    public bool CleanView { get; set; } = false;
    public bool HoverLock { get; set; } = false;
    public bool ShowClock { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;

    // Audio & Hotkeys
    public string AudioOutputDeviceId { get; set; } = string.Empty;
    public string AudioOutputDeviceName { get; set; } = "시스템 기본 출력 장치";
    public bool EnableGlobalHotkeys { get; set; } = true;
    public bool EnableLoudnessNormalize { get; set; } = true;

    // Performance & Decoding
    public string HardwareDecoder { get; set; } = "auto-safe"; // auto-safe (NVDEC/D3D11VA), nvdec, d3d11va, no
    public int WebMaxQualityMulti { get; set; } = 720; // 480, 720, 1080
    public bool LimitMultiViewFpsTo30 { get; set; } = true;
    public bool PreferOmtPreviewStream { get; set; } = false;
    public bool PreferNdiLowBandwidth { get; set; } = false;
    public bool PreferEmbeddedWebView2 { get; set; } = true;

    // Stability & Alerts
    public int AutoReconnectSeconds { get; set; } = 3; // 0 = disabled
    public int SilenceAlertThresholdDb { get; set; } = -60; // 0 = disabled
    public int SilenceAlertDurationSec { get; set; } = 1;
    public bool EnableFreezeAlert { get; set; } = true;
    public bool EnableBlackAlert { get; set; } = true;
    public double BlackAlertDurationSec { get; set; } = 3.0;
    public bool AutoSnapshotOnBlack { get; set; } = false;
    public bool ShowVuMeters { get; set; } = true;

    // External Control API (Stream Deck / Companion) - disabled by default for security
    public bool EnableHttpApi { get; set; } = false;
    public int HttpApiPort { get; set; } = 8090;
    public string HttpApiKey { get; set; } = string.Empty;

    // Web Session Security
    public bool UseInPrivateWebMode { get; set; } = false;
    public bool ClearWebSessionOnExit { get; set; } = false;

    public void Normalize()
    {
        Language = string.Equals(Language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ko";
        AutoReconnectSeconds = Math.Clamp(AutoReconnectSeconds, 0, 120);
        SilenceAlertThresholdDb = Math.Clamp(SilenceAlertThresholdDb, -90, 0);
        SilenceAlertDurationSec = Math.Clamp(SilenceAlertDurationSec, 1, 60);
        BlackAlertDurationSec = Math.Clamp(BlackAlertDurationSec, 1.0, 30.0);
        HttpApiPort = HttpApiPort is >= 1024 and <= 65535 ? HttpApiPort : 8090;
        if (string.IsNullOrWhiteSpace(HardwareDecoder)) HardwareDecoder = "auto-safe";
    }
}
