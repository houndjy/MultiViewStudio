using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MultiViewStudio.Mac.Engines;

/// <summary>
/// Launches SRT / RTMP / Local streams via libmpv / mpv (VideoToolbox accelerated) when installed on macOS.
/// </summary>
public static class MacMpvHelper
{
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
        if (bin == null) return null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bin,
                Arguments = $"--hwdec=videotoolbox --profile=low-latency --title=\"{title}\" --mute={(muted ? "yes" : "no")} --volume={volume} \"{url}\"",
                UseShellExecute = false
            };
            return Process.Start(psi);
        }
        catch { return null; }
    }
}
