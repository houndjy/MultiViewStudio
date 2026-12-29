using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using MultiViewStudio.Mac.Models;

namespace MultiViewStudio.Mac.Engines;

public sealed class MacMpvSession
{
    public required Process Process { get; init; }
    public required string IpcSocketPath { get; init; }
    public string? TempPlaylistPath { get; init; }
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
    private static readonly HashSet<MacMpvSession> ActiveSessions = new();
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

            string safeTitle = (title ?? "MultiView").Replace("\"", "'").Replace("$", "").Replace("`", "").Replace("\\", "");
            int parentPid = Environment.ProcessId;
            int clampedVol = Math.Clamp(volume, 0, 200);

            ProcessStartInfo psi;
            if (OperatingSystem.IsMacOS())
            {
                // Pass all dynamic values via positional arguments ($1..$7) so shell metacharacters can never break quoting.
                const string script =
                    "\"$1\" --hwdec=videotoolbox --profile=low-latency --demuxer-lavf-probe-info=yes --demuxer-lavf-analyzeduration=2.0 " +
                    "--stream-buffer-size=128k --cache=no --force-window=yes --load-unsafe-playlists " +
                    "--input-ipc-server=\"$2\" --title=\"$3\" --mute=\"$4\" --volume=\"$5\" --playlist=\"$6\" & " +
                    "MP=$!; (sleep 6; rm -f \"$6\") & " +
                    "while kill -0 \"$7\" 2>/dev/null && kill -0 $MP 2>/dev/null; do sleep 1; done; " +
                    "kill $MP 2>/dev/null; rm -f \"$6\" \"$2\"";

                psi = new ProcessStartInfo
                {
                    FileName = "/bin/sh",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(script);
                psi.ArgumentList.Add("_");
                psi.ArgumentList.Add(bin);
                psi.ArgumentList.Add(ipcPath);
                psi.ArgumentList.Add(safeTitle);
                psi.ArgumentList.Add(muted ? "yes" : "no");
                psi.ArgumentList.Add(clampedVol.ToString());
                psi.ArgumentList.Add(tempPlaylist);
                psi.ArgumentList.Add(parentPid.ToString());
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
                var sess = new MacMpvSession { Process = proc, IpcSocketPath = ipcPath, TempPlaylistPath = tempPlaylist };
                lock (TrackLock) { ActiveSessions.Add(sess); }
                return sess;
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
            if (session.Process.HasExited) return;
            int clampedVol = Math.Clamp(volume, 0, 200);
            string payload =
                $"{{\"command\":[\"set_property\",\"mute\",{(muted ? "true" : "false")}]}}\n" +
                $"{{\"command\":[\"set_property\",\"volume\",{clampedVol}]}}\n";
            var bytes = Encoding.UTF8.GetBytes(payload);
            _ = Task.Run(async () =>
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    try
                    {
                        if (session.Process.HasExited) return;
                        if (!File.Exists(session.IpcSocketPath))
                        {
                            await Task.Delay(250);
                            continue;
                        }
                        using var sock = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                        sock.SendTimeout = 400;
                        sock.Connect(new UnixDomainSocketEndPoint(session.IpcSocketPath));
                        sock.Send(bytes);
                        return;
                    }
                    catch
                    {
                        await Task.Delay(200);
                    }
                }
            });
        }
        catch { }
    }

    public static void StopSession(ref MacMpvSession? session)
    {
        var s = session;
        session = null;
        if (s == null) return;

        lock (TrackLock) { ActiveSessions.Remove(s); }
        CleanupSessionFilesAndProcess(s);
    }

    private static void CleanupSessionFilesAndProcess(MacMpvSession s)
    {
        var p = s.Process;
        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch { }
        try { p.Dispose(); } catch { }
        try { if (File.Exists(s.IpcSocketPath)) File.Delete(s.IpcSocketPath); } catch { }
        try { if (!string.IsNullOrWhiteSpace(s.TempPlaylistPath) && File.Exists(s.TempPlaylistPath)) File.Delete(s.TempPlaylistPath); } catch { }
    }

    private static void EnsureExitHook()
    {
        lock (TrackLock)
        {
            if (_exitHooked) return;
            _exitHooked = true;
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                MacMpvSession[] snapshot;
                lock (TrackLock)
                {
                    snapshot = ActiveSessions.ToArray();
                    ActiveSessions.Clear();
                }
                foreach (var s in snapshot)
                    CleanupSessionFilesAndProcess(s);
            };
        }
    }
}
