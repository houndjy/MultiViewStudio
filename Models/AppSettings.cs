namespace MultiViewStudio.Models;

public class AppSettings
{
    // Appearance & Window
    public bool IsDarkTheme { get; set; } = true;
    public LayoutMode LastLayout { get; set; } = LayoutMode.Grid3x3;
    public string LastPresetName { get; set; } = "기본 멀티뷰 (3x3)";
    public bool ShowStatsOverlay { get; set; } = true;
    public bool CleanView { get; set; } = false;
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
    public bool PreferOmtPreviewStream { get; set; } = true;
    public bool PreferEmbeddedWebView2 { get; set; } = true;

    // Stability & Alerts
    public int AutoReconnectSeconds { get; set; } = 3; // 0 = disabled
    public int SilenceAlertThresholdDb { get; set; } = -50; // 0 = disabled
    public int SilenceAlertDurationSec { get; set; } = 5;
    public bool EnableFreezeAlert { get; set; } = true;
    public bool ShowVuMeters { get; set; } = true;

    // External Control API (Stream Deck / Companion)
    public bool EnableHttpApi { get; set; } = true;
    public int HttpApiPort { get; set; } = 8090;
    public string HttpApiKey { get; set; } = string.Empty;

    // Web Session Security
    public bool UseInPrivateWebMode { get; set; } = false;
    public bool ClearWebSessionOnExit { get; set; } = false;
}
