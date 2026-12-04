using System.Diagnostics;
using System.Text;

namespace MultiViewStudio.Mac.Engines;

/// <summary>
/// Launches SRT / RTMP streams via mpv (VideoToolbox accelerated) on macOS.
/// Passes the stream URI through a 0600 temporary playlist file (never via CLI args so passphrases are never exposed)
/// and supervises the child process so parent exit/crash/kill terminates mpv cleanly without orphans.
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

    public static Process? LaunchExternalMpvPlayer(string url, string title, bool muted, int volume)
    {
        var bin = FindMpvBinary();
        if (bin == null || string.IsNullOrWhiteSpace(url)) return null;

        EnsureExitHook();

        string? tempPlaylist = null;
        try
        {
            // Write URI to a private 0600 temporary playlist file so passphrase/streamid never appear in ps/Activity Monitor CLI
            tempPlaylist = Path.Combine(Path.GetTempPath(), $"mv_srt_{Guid.NewGuid():N}.m3u8");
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
                sw.WriteLine(url.Trim());
            }
            else
            {
                File.WriteAllText(tempPlaylist, url.Trim(), new UTF8Encoding(false));
            }

            string safeTitle = (title ?? "MultiView").Replace("\"", "'").Replace("$", "").Replace("`", "");
            int parentPid = Environment.ProcessId;

            ProcessStartInfo psi;
            if (OperatingSystem.IsMacOS())
            {
                // Parent-PID watchdog ensures mpv is terminated even if MultiViewStudio crashes or is SIGKILLed;
                // playlist file is shredded immediately after mpv opens it.
                string script =
                    $"\"{bin}\" --hwdec=videotoolbox --profile=low-latency --title=\"{safeTitle}\" " +
                    $"--mute={(muted ? "yes" : "no")} --volume={Math.Clamp(volume, 0, 200)} --playlist=\"{tempPlaylist}\" & " +
                    $"MP=$!; (sleep 2; rm -f \"{tempPlaylist}\") & " +
                    $"while kill -0 {parentPid} 2>/dev/null && kill -0 $MP 2>/dev/null; do sleep 1; done; " +
                    $"kill $MP 2>/dev/null; rm -f \"{tempPlaylist}\"";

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
                psi.ArgumentList.Add($"--title={safeTitle}");
                psi.ArgumentList.Add($"--mute={(muted ? "yes" : "no")}");
                psi.ArgumentList.Add($"--volume={Math.Clamp(volume, 0, 200)}");
                psi.ArgumentList.Add($"--playlist={tempPlaylist}");
            }

            var proc = Process.Start(psi);
            if (proc != null)
            {
                lock (TrackLock) { ActiveProcesses.Add(proc); }
                return proc;
            }
        }
        catch
        {
            if (tempPlaylist != null) try { File.Delete(tempPlaylist); } catch { }
        }
        return null;
    }

    public static void StopProcess(ref Process? proc)
    {
        var p = proc;
        proc = null;
        if (p == null) return;

        lock (TrackLock) { ActiveProcesses.Remove(p); }
        try
        {
            if (!p.HasExited)
                p.Kill(entireProcessTree: true);
        }
        catch { }
        try { p.Dispose(); } catch { }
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
