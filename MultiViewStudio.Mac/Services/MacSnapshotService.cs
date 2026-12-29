using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace MultiViewStudio.Mac.Services;

/// <summary>
/// Captures PNG snapshots of the macOS multiview grid (F12) or an individual slot.
/// Renders Avalonia controls via RenderTargetBitmap (works cleanly for OMT &amp; in-process libmpv),
/// and on macOS uses native screencapture -x -R when possible so native WKWebView NSViews are included too.
/// </summary>
public static class MacSnapshotService
{
    public static string SnapshotRootDirectory
    {
        get
        {
            var dir = Path.Combine(MacPresetService.DataRoot, "snapshots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string TodaySnapshotDirectory
    {
        get
        {
            var dir = Path.Combine(SnapshotRootDirectory, DateTime.Now.ToString("yyyy-MM-dd"));
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string? CaptureControlToPng(Control control, string tag)
    {
        if (control.Bounds.Width < 8 || control.Bounds.Height < 8) return null;

        string safeTag = SanitizeFileToken(tag);
        string outPath = Path.Combine(TodaySnapshotDirectory, $"MV_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{safeTag}.png");

        // On macOS, prefer native screencapture -x -R so WKWebView NSViews + Avalonia layers are captured together
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                var topLeft = control.PointToScreen(new Point(0, 0));
                var scale = TopLevel.GetTopLevel(control)?.RenderScaling ?? 1.0;
                int x = (int)Math.Round(topLeft.X / scale);
                int y = (int)Math.Round(topLeft.Y / scale);
                int w = Math.Max(1, (int)Math.Round(control.Bounds.Width));
                int h = Math.Max(1, (int)Math.Round(control.Bounds.Height));

                var psi = new ProcessStartInfo
                {
                    FileName = "/usr/sbin/screencapture",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-x");
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add($"{x},{y},{w},{h}");
                psi.ArgumentList.Add(outPath);

                using var proc = Process.Start(psi);
                if (proc != null && proc.WaitForExit(3000) && proc.ExitCode == 0 && File.Exists(outPath) && new FileInfo(outPath).Length > 0)
                    return outPath;
            }
            catch { }
        }

        // Fallback: Avalonia RenderTargetBitmap (captures OMT, in-process libmpv, and all Avalonia UI)
        try
        {
            int pw = Math.Max(1, (int)Math.Round(control.Bounds.Width));
            int ph = Math.Max(1, (int)Math.Round(control.Bounds.Height));
            using var rtb = new RenderTargetBitmap(new PixelSize(pw, ph), new Vector(96, 96));
            rtb.Render(control);
            rtb.Save(outPath);
            return outPath;
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeFileToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Grid";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray());
        return cleaned.Length > 40 ? cleaned[..40] : cleaned;
    }
}
