using System.IO;
using System.Runtime.InteropServices;

namespace MultiViewStudio.Services;

/// <summary>
/// Logs full-black-screen start/end events with real wall-clock timestamps and provides
/// lightweight native BGRA & Win32 HWND luminance sampling.
/// </summary>
public static class BlackEventLogger
{
    private static readonly object LogLock = new();

    public static string LogDirectory
    {
        get
        {
            var dir = Path.Combine(EmbeddedRuntimeExtractor.AppDataRoot, "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string TodayLogFile =>
        Path.Combine(LogDirectory, $"black_events_{DateTime.Now:yyyy-MM-dd}.log");

    public static void LogBlackStart(int channelNumber, string slotName, string sourceUrl)
    {
        WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [BLACK START] CH {channelNumber} ({slotName}) | {sourceUrl}");
    }

    public static void LogBlackEnd(int channelNumber, string slotName, double durationSeconds, string sourceUrl)
    {
        WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [BLACK END]   CH {channelNumber} ({slotName}) | Duration: {durationSeconds:F1}s | {sourceUrl}");
    }

    private static void WriteLine(string line)
    {
        lock (LogLock)
        {
            try { File.AppendAllText(TodayLogFile, line + Environment.NewLine); } catch { }
        }
    }

    /// <summary>
    /// Samples a 16x9 grid of pixels from a BGRA32 buffer (~144 pixels, &lt;0.02ms) to check if the frame is solid black.
    /// </summary>
    public static unsafe bool IsBgraFrameBlack(byte* data, int width, int height, int stride, int dataLen)
    {
        if (data == null || width <= 0 || height <= 0 || stride < width * 4) return false;
        const int cols = 16;
        const int rows = 9;
        int sumLuma = 0;
        int count = 0;

        for (int r = 1; r <= rows; r++)
        {
            int y = (height * r) / (rows + 1);
            int rowOff = y * stride;
            for (int c = 1; c <= cols; c++)
            {
                int x = (width * c) / (cols + 1);
                int off = rowOff + x * 4;
                if (off + 2 >= dataLen) continue;
                int b = data[off];
                int g = data[off + 1];
                int rd = data[off + 2];
                // Fast ITU-R BT.709 approximate luma
                int luma = (rd * 54 + g * 183 + b * 19) >> 8;
                sumLuma += luma;
                count++;
            }
        }

        return count > 0 && (sumLuma / count) <= 10;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int x, int y);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>
    /// Samples a 5x3 grid directly from a visible child HWND without interfering with GPU hardware decoding.
    /// </summary>
    public static bool IsHwndAllBlack(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (!GetClientRect(hwnd, out var rc)) return false;
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w < 40 || h < 30) return false;

        IntPtr hdc = GetDC(hwnd);
        if (hdc == IntPtr.Zero) return false;
        try
        {
            int sum = 0, valid = 0;
            for (int r = 1; r <= 3; r++)
            {
                int y = (h * r) / 4;
                for (int c = 1; c <= 5; c++)
                {
                    int x = (w * c) / 6;
                    uint px = GetPixel(hdc, x, y);
                    if (px == 0xFFFFFFFF) continue; // CLR_INVALID
                    int rd = (int)(px & 0xFF);
                    int g = (int)((px >> 8) & 0xFF);
                    int b = (int)((px >> 16) & 0xFF);
                    sum += (rd * 54 + g * 183 + b * 19) >> 8;
                    valid++;
                }
            }
            return valid >= 8 && (sum / valid) <= 10;
        }
        finally
        {
            ReleaseDC(hwnd, hdc);
        }
    }
}
