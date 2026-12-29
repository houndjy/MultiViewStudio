using System.Runtime.InteropServices;
using System.Windows.Interop;
using MultiViewStudio.Models;

namespace MultiViewStudio.Engines;

public sealed class MpvHostControl : HwndHost
{
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WS_CLIPCHILDREN = 0x02000000;
    private const int SS_NOTIFY = 0x00000100;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONDBLCLK = 0x0203;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    private IntPtr _hwnd;
    private IntPtr _mpv;
    private CancellationTokenSource? _eventCts;
    private Task? _eventDrainTask;
    private readonly SrtStatsBridge _srtBridge = new();
    private bool _disposed;
    private string? _pendingUrl;
    private SlotConfig? _pendingConfig;
    private AppSettings? _settings;
    private string? _appliedHwDec;
    private string? _appliedAudioDevice;
    private bool? _appliedLoudnessNorm;
    private bool _isMuted = true;
    private int _gain = 100;

    public event Action? VideoDoubleClicked;
    public event Action? VideoInteracted;

    public bool IsMpvInitialized => _mpv != IntPtr.Zero;
    public IntPtr VideoHwnd => _hwnd;
    public string SrtLastError => _srtBridge.LastError;
    public bool IsSrtBridgeConnected => _srtBridge.IsConnected;
    public bool IsSrtBridgeListening => _srtBridge.IsListening;
    public double CurrentNetworkMbps { get; private set; }
    public double CurrentLocalReadMbps { get; private set; }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hwnd = CreateWindowEx(
            0, "static", "",
            WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | SS_NOTIFY,
            0, 0, 100, 100,
            hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        InitializeMpv();
        return new HandleRef(this, _hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DestroyMpv();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_LBUTTONDOWN || msg == WM_MOUSEMOVE)
        {
            VideoInteracted?.Invoke();
        }
        else if (msg == WM_LBUTTONDBLCLK)
        {
            VideoDoubleClicked?.Invoke();
            handled = true;
        }
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    private void InitializeMpv()
    {
        if (_mpv != IntPtr.Zero || _hwnd == IntPtr.Zero) return;
        try
        {
            _mpv = LibMpvInterop.mpv_create();
            if (_mpv == IntPtr.Zero) return;

            long wid = _hwnd.ToInt64();
            LibMpvInterop.mpv_set_option(_mpv, "wid", LibMpvInterop.MpvFormatInt64, ref wid);
            LibMpvInterop.mpv_set_option_string(_mpv, "vo", "gpu");
            LibMpvInterop.mpv_set_option_string(_mpv, "hwdec", _settings?.HardwareDecoder ?? "auto-safe");
            LibMpvInterop.mpv_set_option_string(_mpv, "keep-open", "yes");
            LibMpvInterop.mpv_set_option_string(_mpv, "idle", "yes");
            LibMpvInterop.mpv_set_option_string(_mpv, "osc", "no");
            LibMpvInterop.mpv_set_option_string(_mpv, "osd-level", "0");
            LibMpvInterop.mpv_set_option_string(_mpv, "input-default-bindings", "no");
            LibMpvInterop.mpv_set_option_string(_mpv, "input-vo-keyboard", "no");
            LibMpvInterop.mpv_set_option_string(_mpv, "volume-max", "200");
            LibMpvInterop.mpv_set_option_string(_mpv, "mute", _isMuted ? "yes" : "no");
            LibMpvInterop.mpv_set_option_string(_mpv, "volume", _gain.ToString());
            LibMpvInterop.mpv_set_option_string(_mpv, "network-timeout", "8");

            ApplyAudioDeviceOption(_settings?.AudioOutputDeviceId, isOption: true);

            if (LibMpvInterop.mpv_initialize(_mpv) < 0)
            {
                DestroyMpv();
                return;
            }

            // Start lightweight event-queue drain thread so libmpv never hits MPV_EVENT_QUEUE_OVERFLOW
            _eventCts = new CancellationTokenSource();
            var ct = _eventCts.Token;
            var mpvHandle = _mpv;
            _eventDrainTask = Task.Run(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        var evPtr = LibMpvInterop.mpv_wait_event(mpvHandle, 0.25);
                        if (evPtr == IntPtr.Zero) continue;
                        var ev = Marshal.PtrToStructure<LibMpvInterop.MpvEvent>(evPtr);
                        if (ev.EventId == LibMpvInterop.MpvEventShutdown) break;
                    }
                    catch { break; }
                }
            }, ct);

            if (!string.IsNullOrWhiteSpace(_pendingUrl) && _pendingConfig != null)
            {
                LoadInternal(_pendingConfig, _settings);
            }
        }
        catch
        {
            DestroyMpv();
        }
    }

    private void ApplyAudioDeviceOption(string? wasapiDeviceId, bool isOption = false)
    {
        if (_mpv == IntPtr.Zero) return;
        string mpvDevice = "auto";
        if (!string.IsNullOrWhiteSpace(wasapiDeviceId))
        {
            // NAudio MMDevice.ID is "{0.0.0.00000000}.{guid}"; mpv ao_wasapi expects "wasapi/{guid}"
            int dot = wasapiDeviceId.LastIndexOf('.');
            string guidPart = (dot >= 0 && dot + 1 < wasapiDeviceId.Length) ? wasapiDeviceId[(dot + 1)..] : wasapiDeviceId;
            mpvDevice = $"wasapi/{guidPart}";
        }
        if (isOption)
            LibMpvInterop.mpv_set_option_string(_mpv, "audio-device", mpvDevice);
        else
            LibMpvInterop.mpv_set_property_string(_mpv, "audio-device", mpvDevice);
    }

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        if (_mpv == IntPtr.Zero) return;
        try
        {
            if (!string.Equals(_appliedHwDec, settings.HardwareDecoder, StringComparison.OrdinalIgnoreCase))
            {
                LibMpvInterop.mpv_set_property_string(_mpv, "hwdec", settings.HardwareDecoder);
                _appliedHwDec = settings.HardwareDecoder;
            }
            var devKey = settings.AudioOutputDeviceId ?? string.Empty;
            if (!string.Equals(_appliedAudioDevice, devKey, StringComparison.Ordinal))
            {
                ApplyAudioDeviceOption(settings.AudioOutputDeviceId);
                _appliedAudioDevice = devKey;
            }
            if (_appliedLoudnessNorm != settings.EnableLoudnessNormalize)
            {
                LibMpvInterop.mpv_set_property_string(_mpv, "af",
                    settings.EnableLoudnessNormalize ? "lavfi=[dynaudnorm=f=150:g=15]" : "");
                _appliedLoudnessNorm = settings.EnableLoudnessNormalize;
            }
        }
        catch { }
    }

    public void Load(SlotConfig config, AppSettings settings)
    {
        _pendingConfig = config;
        _pendingUrl = config.Url;
        _settings = settings;
        _gain = config.VolumeGain;

        if (_mpv != IntPtr.Zero)
            LoadInternal(config, settings);
    }

    private void LoadInternal(SlotConfig config, AppSettings? settings)
    {
        if (_mpv == IntPtr.Zero) return;
        try
        {
            _srtBridge.Stop();
            // Always clear any previous A-B loop when switching media/source
            LibMpvInterop.mpv_set_property_string(_mpv, "ab-loop-a", "no");
            LibMpvInterop.mpv_set_property_string(_mpv, "ab-loop-b", "no");

            if (config.Kind == SourceKind.Srt)
            {
                LibMpvInterop.mpv_set_property_string(_mpv, "profile", "low-latency");
                // Override low-latency profile's nostreams/0.1s/4k defaults so vMix/OBS MPEG-TS video+audio tracks always probe reliably
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-probe-info", "yes");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-analyzeduration", "2.0");
                LibMpvInterop.mpv_set_property_string(_mpv, "stream-buffer-size", "128k");
                LibMpvInterop.mpv_set_property_string(_mpv, "cache", "no");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-format", "mpegts");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-o", "fflags=+discardcorrupt,analyzeduration=2000000,probesize=1000000");
                LibMpvInterop.mpv_set_property_string(_mpv, "stream-lavf-o", "");
                LibMpvInterop.mpv_set_property_string(_mpv, "loop-file", "no");
                LibMpvInterop.mpv_set_property_string(_mpv, "speed", "1.0");
            }
            else if (config.Kind is SourceKind.Rtmp or SourceKind.Hls)
            {
                LibMpvInterop.mpv_set_property_string(_mpv, "profile", "low-latency");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-probe-info", "yes");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-analyzeduration", "2.0");
                LibMpvInterop.mpv_set_property_string(_mpv, "stream-buffer-size", "128k");
                LibMpvInterop.mpv_set_property_string(_mpv, "cache", config.Kind == SourceKind.Hls ? "yes" : "no");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-format", "");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-o", config.Kind == SourceKind.Hls ? "" : "fflags=+discardcorrupt");
                LibMpvInterop.mpv_set_property_string(_mpv, "stream-lavf-o",
                    config.Kind == SourceKind.Hls ? "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=3" : "");
                LibMpvInterop.mpv_set_property_string(_mpv, "loop-file", "no");
                LibMpvInterop.mpv_set_property_string(_mpv, "speed", "1.0");
            }
            else
            {
                // Revert low-latency overrides cleanly for local high-bitrate playback
                LibMpvInterop.mpv_set_property_string(_mpv, "vd-lavc-threads", "0");
                LibMpvInterop.mpv_set_property_string(_mpv, "audio-buffer", "0.2");
                LibMpvInterop.mpv_set_property_string(_mpv, "video-latency-hacks", "no");
                LibMpvInterop.mpv_set_property_string(_mpv, "cache-pause", "yes");
                LibMpvInterop.mpv_set_property_string(_mpv, "stream-buffer-size", "4m");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-analyzeduration", "0");
                LibMpvInterop.mpv_set_property_string(_mpv, "cache", "yes");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-format", "");
                LibMpvInterop.mpv_set_property_string(_mpv, "demuxer-lavf-o", "");
                LibMpvInterop.mpv_set_property_string(_mpv, "stream-lavf-o", "");
                LibMpvInterop.mpv_set_property_string(_mpv, "loop-file", config.LocalLoop ? "inf" : "no");
                double spd = config.LocalSpeed > 0 ? config.LocalSpeed : 1.0;
                LibMpvInterop.mpv_set_property(_mpv, "speed", LibMpvInterop.MpvFormatDouble, ref spd);
            }

            if (settings != null) ApplySettings(settings);
            SetAudioState(!_isMuted, config.VolumeGain);

            string targetUrl;
            if (config.Kind == SourceKind.Srt)
            {
                // Always route SRT through in-process libsrt.dll bridge (passphrase never touches any CLI or external process)
                if (!_srtBridge.TryStart(config))
                {
                    if (_mpv != IntPtr.Zero)
                        try { LibMpvInterop.Command(_mpv, "stop"); } catch { }
                    return;
                }
                targetUrl = _srtBridge.LocalUdpUrl;
            }
            else
            {
                targetUrl = config.Url?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(targetUrl))
                {
                    Stop();
                    return;
                }
            }

            LibMpvInterop.mpv_set_property_string(_mpv, "pause", "no");
            LibMpvInterop.Command(_mpv, "loadfile", targetUrl, "replace");
        }
        catch { }
    }

    public void Stop()
    {
        _pendingConfig = null;
        _pendingUrl = null;
        CurrentNetworkMbps = 0;
        CurrentLocalReadMbps = 0;
        _srtBridge.Stop();
        if (_mpv == IntPtr.Zero) return;
        try { LibMpvInterop.Command(_mpv, "stop"); } catch { }
    }

    public void SetAudioState(bool unmuted, int gainPercent)
    {
        _isMuted = !unmuted;
        _gain = Math.Clamp(gainPercent, 0, 200);
        if (_mpv == IntPtr.Zero) return;
        try
        {
            LibMpvInterop.mpv_set_property_string(_mpv, "mute", _isMuted ? "yes" : "no");
            double vol = _gain;
            LibMpvInterop.mpv_set_property(_mpv, "volume", LibMpvInterop.MpvFormatDouble, ref vol);
        }
        catch { }
    }

    public void SetPaused(bool paused)
    {
        if (_mpv == IntPtr.Zero) return;
        try { LibMpvInterop.mpv_set_property_string(_mpv, "pause", paused ? "yes" : "no"); } catch { }
    }

    public bool IsPaused()
    {
        return LibMpvInterop.GetPropertyString(_mpv, "pause") == "yes";
    }

    public void SeekAbsolute(double seconds)
    {
        if (_mpv == IntPtr.Zero) return;
        try
        {
            LibMpvInterop.Command(_mpv, "seek", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "absolute");
        }
        catch { }
    }

    public void SetLoop(bool loop)
    {
        if (_mpv == IntPtr.Zero) return;
        try { LibMpvInterop.mpv_set_property_string(_mpv, "loop-file", loop ? "inf" : "no"); } catch { }
    }

    public void SetSpeed(double speed)
    {
        if (_mpv == IntPtr.Zero) return;
        try { LibMpvInterop.mpv_set_property(_mpv, "speed", LibMpvInterop.MpvFormatDouble, ref speed); } catch { }
    }

    public void SetAbLoop(double? aSec, double? bSec)
    {
        if (_mpv == IntPtr.Zero) return;
        try
        {
            LibMpvInterop.mpv_set_property_string(_mpv, "ab-loop-a",
                aSec.HasValue ? aSec.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "no");
            LibMpvInterop.mpv_set_property_string(_mpv, "ab-loop-b",
                bSec.HasValue ? bSec.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "no");
        }
        catch { }
    }

    public (double TimePos, double Duration, bool IsIdle, bool IsPaused, bool IsEof, string StatsText, long FrameCount) PollStats()
    {
        if (_mpv == IntPtr.Zero)
            return (0, 0, true, false, false, "libmpv 미초기화", 0);

        try
        {
            bool idle = LibMpvInterop.GetPropertyString(_mpv, "idle-active") == "yes";
            bool paused = LibMpvInterop.GetPropertyString(_mpv, "pause") == "yes";
            bool eof = LibMpvInterop.GetPropertyString(_mpv, "eof-reached") == "yes";
            double pos = LibMpvInterop.GetPropertyDouble(_mpv, "time-pos") ?? 0;
            double dur = LibMpvInterop.GetPropertyDouble(_mpv, "duration") ?? 0;
            string codec = (LibMpvInterop.GetPropertyString(_mpv, "video-codec") ?? "").Split(' ')[0].ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(codec)) codec = "VIDEO";
            long w = LibMpvInterop.GetPropertyInt64(_mpv, "video-params/w") ?? 0;
            long h = LibMpvInterop.GetPropertyInt64(_mpv, "video-params/h") ?? 0;
            double fps = LibMpvInterop.GetPropertyDouble(_mpv, "estimated-vf-fps") ?? 0;
            double bitrate = LibMpvInterop.GetPropertyDouble(_mpv, "video-bitrate") ?? 0;
            double audioBitrate = LibMpvInterop.GetPropertyDouble(_mpv, "audio-bitrate") ?? 0;
            double totalStreamMbps = Math.Max(0, (bitrate + audioBitrate) / 1_000_000.0);
            double mbps = bitrate > 0 ? bitrate / 1_000_000.0 : _srtBridge.RecvMbps;
            long drops = LibMpvInterop.GetPropertyInt64(_mpv, "frame-drop-count") ?? 0;
            long frames = LibMpvInterop.GetPropertyInt64(_mpv, "estimated-frame-number") ?? 0;

            if (idle || paused)
            {
                CurrentNetworkMbps = _pendingConfig?.Kind == SourceKind.Srt && _srtBridge.IsConnected ? _srtBridge.RecvMbps : 0;
                CurrentLocalReadMbps = 0;
            }
            else if (_pendingConfig?.Kind == SourceKind.Srt)
            {
                CurrentNetworkMbps = _srtBridge.RecvMbps > 0 ? _srtBridge.RecvMbps : totalStreamMbps;
                CurrentLocalReadMbps = 0;
            }
            else if (_pendingConfig?.Kind is SourceKind.Rtmp or SourceKind.Hls)
            {
                CurrentNetworkMbps = totalStreamMbps;
                CurrentLocalReadMbps = 0;
            }
            else
            {
                CurrentNetworkMbps = 0;
                CurrentLocalReadMbps = totalStreamMbps;
            }

            string stats;
            if (idle)
            {
                if (_pendingConfig?.Kind == SourceKind.Srt)
                    stats = _srtBridge.FormatStats();
                else
                    stats = "대기 중";
            }
            else
            {
                stats = $"{codec} | {w}x{h} | {fps:F1}fps | {mbps:F1} Mbps | Drop {drops}";
                if (_pendingConfig?.Kind == SourceKind.Srt)
                    stats += $" | {_srtBridge.FormatStats()}";
            }

            return (pos, dur, idle, paused, eof, stats, frames);
        }
        catch
        {
            return (0, 0, true, false, false, "상태 조회 실패", 0);
        }
    }

    private void DestroyMpv()
    {
        _srtBridge.Stop();
        try { _eventCts?.Cancel(); } catch { }
        if (_mpv != IntPtr.Zero)
        {
            try { LibMpvInterop.mpv_wakeup(_mpv); } catch { }
            try { _eventDrainTask?.Wait(300); } catch { }
            try { LibMpvInterop.mpv_terminate_destroy(_mpv); } catch { }
            _mpv = IntPtr.Zero;
        }
        try { _eventCts?.Dispose(); } catch { }
        _eventCts = null;
        _eventDrainTask = null;
        _appliedHwDec = null;
        _appliedAudioDevice = null;
        _appliedLoudnessNorm = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            DestroyMpv();
            _srtBridge.Dispose();
        }
        base.Dispose(disposing);
    }
}
