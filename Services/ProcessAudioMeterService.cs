using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace MultiViewStudio.Services;

/// <summary>
/// Reads real Windows WASAPI audio session peak values (L/R) for the current app and WebView2 browser processes.
/// </summary>
public static class ProcessAudioMeterService
{
    private static readonly int CurrentPid = Process.GetCurrentProcess().Id;
    private static DateTime _lastRefreshUtc = DateTime.MinValue;
    private static readonly Dictionary<int, (float Left, float Right)> PeakByPid = new();
    private static readonly Dictionary<int, bool> WebViewPidCache = new();
    private static string? _cachedDeviceId;
    private static MMDevice? _cachedDevice;
    private static (float Left, float Right) _appPeak;
    private static (float Left, float Right) _webMaxPeak;

    private static MMDevice? GetOrResolveDevice(string? deviceId)
    {
        var norm = deviceId ?? string.Empty;
        if (_cachedDevice != null && _cachedDeviceId == norm)
            return _cachedDevice;

        try { _cachedDevice?.Dispose(); } catch { }
        _cachedDevice = AudioDeviceService.ResolveDevice(deviceId);
        _cachedDeviceId = norm;
        return _cachedDevice;
    }

    private static bool IsWebView2Process(int pid)
    {
        if (WebViewPidCache.TryGetValue(pid, out bool cached))
            return cached;

        bool isWv2 = false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            isWv2 = proc.ProcessName.Contains("webview2", StringComparison.OrdinalIgnoreCase);
        }
        catch { }

        if (WebViewPidCache.Count > 256) WebViewPidCache.Clear();
        WebViewPidCache[pid] = isWv2;
        return isWv2;
    }

    public static void RefreshIfStale(string? deviceId)
    {
        if ((DateTime.UtcNow - _lastRefreshUtc).TotalMilliseconds < 120) return;
        _lastRefreshUtc = DateTime.UtcNow;

        try
        {
            var device = GetOrResolveDevice(deviceId);
            if (device == null) return;

            var sessions = device.AudioSessionManager.Sessions;
            PeakByPid.Clear();
            float appL = 0, appR = 0;
            float webL = 0, webR = 0;

            for (int i = 0; i < sessions.Count; i++)
            {
                using var session = sessions[i];
                int pid = (int)session.GetProcessID;
                var meter = session.AudioMeterInformation;
                float master = meter.MasterPeakValue;
                float l = master;
                float r = master;

                try
                {
                    var channels = meter.PeakValues;
                    if (channels.Count >= 2)
                    {
                        l = channels[0];
                        r = channels[1];
                    }
                }
                catch { }

                if (PeakByPid.TryGetValue(pid, out var existing))
                    PeakByPid[pid] = (Math.Max(existing.Left, l), Math.Max(existing.Right, r));
                else
                    PeakByPid[pid] = (l, r);

                if (pid == CurrentPid)
                {
                    appL = Math.Max(appL, l);
                    appR = Math.Max(appR, r);
                }
                else if (master > 0.001f && IsWebView2Process(pid))
                {
                    webL = Math.Max(webL, l);
                    webR = Math.Max(webR, r);
                }
            }

            _appPeak = (appL, appR);
            _webMaxPeak = (webL, webR);
        }
        catch
        {
            // Device may have been unplugged; force re-resolve on next tick
            try { _cachedDevice?.Dispose(); } catch { }
            _cachedDevice = null;
            _cachedDeviceId = null;
        }
    }

    public static (float Left, float Right) GetAppPeak(string? deviceId)
    {
        RefreshIfStale(deviceId);
        return _appPeak;
    }

    public static (float Left, float Right) GetWebPeak(string? deviceId, int browserPid)
    {
        RefreshIfStale(deviceId);
        if (browserPid > 0 && PeakByPid.TryGetValue(browserPid, out var exact) && (exact.Left > 0.001f || exact.Right > 0.001f))
            return exact;
        return _webMaxPeak;
    }
}
