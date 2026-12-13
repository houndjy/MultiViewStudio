using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using MultiViewStudio.Mac.Models;

namespace MultiViewStudio.Mac.Engines;

public sealed class MacMpvSession
{
    public required Process Process { get; init; }
    public required string IpcSocketPath { get; init; }
}

/// <summary>
/// Launches SRT / RTMP streams via mpv (VideoToolbox accelerated) on macOS.
/// Passes the stream URI through a 0600 temporary .m3u playlist file (never via CLI args so passphrases are never exposed),
/// enables --load-unsafe-playlists so mpv accepts srt:// and rtmp:// URLs inside playlists,
/// exposes a private UNIX IPC socket for live mute/volume sync, and supervises the child process to avoid orphans.
/// </summary>
public static class MacMpvHelper
{
    private static readonly object TrackLock = new();
    private static readonly HashSet<Process> ActiveProcesses = new();
    private static bool _exitHooked;

    public static string? FindMpvBinary()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "mpv"),
            "/opt/homebrew/bin/mpv",
            "/usr/local/bin/mpv"
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool HasLibMpvDylib()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "libmpv.2.dylib"),
            "/opt/homebrew/lib/libmpv.2.dylib",
            "/usr/local/lib/libmpv.2.dylib"
        };
        return candidates.Any(File.Exists);
    }

    public static string BuildStreamUrl(SlotConfig config)
    {
        var raw = config.Url?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        if (config.Kind != SourceKind.Srt) return raw;

        if (!raw.Contains("://", StringComparison.Ordinal))
            raw = "srt://" + raw;

        var extra = new List<string>();
        if (config.SrtLatencyMs > 0 && !raw.Contains("latency=", StringComparison.OrdinalIgnoreCase))
            extra.Add($"latency={config.SrtLatencyMs * 1000}");
        if (!string.IsNullOrWhiteSpace(config.SrtStreamId) && !raw.Contains("streamid=", StringComparison.OrdinalIgnoreCase))
            extra.Add($"streamid={Uri.EscapeDataString(config.SrtStreamId.Trim())}");
        if (!string.IsNullOrWhiteSpace(config.SrtPassphrase) && !raw.Contains("passphrase=", StringComparison.OrdinalIgnoreCase))
            extra.Add($"passphrase={Uri.EscapeDataString(config.SrtPassphrase.Trim())}");

        if (extra.Count == 0) return raw;
        return raw + (raw.Contains('?') ? "&" : "?") + string.Join("&", extra);
    }

    public static MacMpvSession? LaunchExternalMpvPlayer(string url, string title, bool muted, int volume)
    {
        var bin = FindMpvBinary();
        if (bin == null || string.IsNullOrWhiteSpace(url)) return null;

        EnsureExitHook();

        string? tempPlaylist = null;
        string ipcPath = Path.Combine(Path.GetTempPath(), $"mv_mpv_{Guid.NewGuid():N}.sock");
        try
        {
            // Use .m3u (NOT .m3u8 which mpv treats as HLS) with 0600 permissions so passphrase/streamid never appear in ps/Activity Monitor CLI
            tempPlaylist = Path.Combine(Path.GetTempPath(), $"mv_srt_{Guid.NewGuid():N}.m3u");
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            {
                using var fs = new FileStream(tempPlaylist, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                });
                using var sw = new StreamWriter(fs, new UTF8Encoding(false));
                sw.WriteLine("#EXTM3U");
                sw.WriteLine(url.Trim());
            }
            else
            {
                File.WriteAllText(tempPlaylist, "#EXTM3U\n" + url.Trim() + "\n", new UTF8Encoding(false));
            }

            string safeTitle = (title ?? "MultiView").Replace("\"", "'").Replace("$", "").Replace("`", "");
            int parentPid = Environment.ProcessId;
            int clampedVol = Math.Clamp(volume, 0, 200);

            ProcessStartInfo psi;
            if (OperatingSystem.IsMacOS())
            {
                // Parent-PID watchdog ensures mpv is terminated even if MultiViewStudio crashes or is SIGKILLed;
                // playlist file is shredded shortly after mpv opens it; --load-unsafe-playlists allows srt:// & rtmp:// entries.
                string script =
                    $"\"{bin}\" --hwdec=videotoolbox --profile=low-latency --demuxer-lavf-probe-info=yes --demuxer-lavf-analyzeduration=2.0 --stream-buffer-size=128k --cache=no --force-window=yes --load-unsafe-playlists " +
                    $"--input-ipc-server=\"{ipcPath}\" --title=\"{safeTitle}\" " +
                    $"--mute={(muted ? "yes" : "no")} --volume={clampedVol} --playlist=\"{tempPlaylist}\" & " +
                    $"MP=$!; (sleep 3; rm -f \"{tempPlaylist}\") & " +
                    $"while kill -0 {parentPid} 2>/dev/null && kill -0 $MP 2>/dev/null; do sleep 1; done; " +
                    $"kill $MP 2>/dev/null; rm -f \"{tempPlaylist}\" \"{ipcPath}\"";

                psi = new ProcessStartInfo
                {
                    FileName = "/bin/sh",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(script);
            }
            else
            {
                psi = new ProcessStartInfo
                {
                    FileName = bin,
                    UseShellExecute = false
                };
                psi.ArgumentList.Add("--hwdec=videotoolbox");
                psi.ArgumentList.Add("--profile=low-latency");
                psi.ArgumentList.Add("--demuxer-lavf-probe-info=yes");
                psi.ArgumentList.Add("--demuxer-lavf-analyzeduration=2.0");
                psi.ArgumentList.Add("--stream-buffer-size=128k");
                psi.ArgumentList.Add("--cache=no");
                psi.ArgumentList.Add("--force-window=yes");
                psi.ArgumentList.Add("--load-unsafe-playlists");
                psi.ArgumentList.Add($"--input-ipc-server={ipcPath}");
                psi.ArgumentList.Add($"--title={safeTitle}");
                psi.ArgumentList.Add($"--mute={(muted ? "yes" : "no")}");
                psi.ArgumentList.Add($"--volume={clampedVol}");
                psi.ArgumentList.Add($"--playlist={tempPlaylist}");
            }

            var proc = Process.Start(psi);
            if (proc != null)
            {
                lock (TrackLock) { ActiveProcesses.Add(proc); }
                return new MacMpvSession { Process = proc, IpcSocketPath = ipcPath };
            }
        }
        catch
        {
            if (tempPlaylist != null) try { File.Delete(tempPlaylist); } catch { }
            try { File.Delete(ipcPath); } catch { }
        }
        return null;
    }

    public static void SendAudioState(MacMpvSession? session, bool muted, int volume)
    {
        if (session == null || string.IsNullOrWhiteSpace(session.IpcSocketPath)) return;
        try
        {
            if (session.Process.HasExited || !File.Exists(session.IpcSocketPath)) return;
            int clampedVol = Math.Clamp(volume, 0, 200);
            string payload =
                $"{{\"command\":[\"set_property\",\"mute\",{(muted ? "true" : "false")}]}}\n" +
                $"{{\"command\":[\"set_property\",\"volume\",{clampedVol}]}}\n";
            var bytes = Encoding.UTF8.GetBytes(payload);
            _ = Task.Run(() =>
            {
                try
                {
                    using var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    sock.SendTimeout = 400;
                    sock.Connect(new UnixDomainSocketEndPoint(session.IpcSocketPath));
                    sock.Send(bytes);
                }
                catch { }
            });
        }
        catch { }
    }

    public static void StopSession(ref MacMpvSession? session)
    {
        var s = session;
        session = null;
        if (s == null) return;

        var p = s.Process;
        lock (TrackLock) { ActiveProcesses.Remove(p); }
        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch { }
        try { p.Dispose(); } catch { }
        try { if (File.Exists(s.IpcSocketPath)) File.Delete(s.IpcSocketPath); } catch { }
    }

    private static void EnsureExitHook()
    {
        lock (TrackLock)
        {
            if (_exitHooked) return;
            _exitHooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                Process[] snapshot;
                lock (TrackLock)
                {
                    snapshot = ActiveProcesses.ToArray();
                    ActiveProcesses.Clear();
                }
                foreach (var p in snapshot)
                {
                    try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
                    try { p.Dispose(); } catch { }
                }
            };
        }
    }
}
