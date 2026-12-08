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
    private static (float Left, float Right) _appPeak;
    private static (float Left, float Right) _webMaxPeak;

    public static void RefreshIfStale(string? deviceId)
    {
        if ((DateTime.UtcNow - _lastRefreshUtc).TotalMilliseconds < 120) return;
        _lastRefreshUtc = DateTime.UtcNow;

        try
        {
            using var device = AudioDeviceService.ResolveDevice(deviceId);
            if (device == null) return;

            var sessions = device.AudioSessionManager.Sessions;
            PeakByPid.Clear();
            float appL = 0, appR = 0;
            float webL = 0, webR = 0;

            for (int i = 0; i < sessions.Count; i++)
            {
                var session = sessions[i];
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
                else if (master > 0.001f)
                {
                    try
                    {
                        using var proc = Process.GetProcessById(pid);
                        var pname = proc.ProcessName;
                        if (pname.Contains("webview2", StringComparison.OrdinalIgnoreCase))
                        {
                            webL = Math.Max(webL, l);
                            webR = Math.Max(webR, r);
                        }
                    }
                    catch { }
                }
            }

            _appPeak = (appL, appR);
            _webMaxPeak = (webL, webR);
        }
        catch { }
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
