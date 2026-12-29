using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace MultiViewStudio.Services;

/// <summary>
/// Unified daily broadcast event logger (BLACK, SILENCE, DISCONNECT, RECONNECT) with wall-clock timestamps,
/// sanitized URLs (never logs passphrases), non-blocking background log writer, and lightweight BGRA / Win32 HWND luminance sampling.
/// </summary>
public static class BlackEventLogger
{
    private static readonly Channel<string> LogChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true
    });

    static BlackEventLogger()
    {
        _ = Task.Run(async () =>
        {
            await foreach (var line in LogChannel.Reader.ReadAllAsync())
            {
                try { File.AppendAllText(TodayLogFile, line + Environment.NewLine); } catch { }
            }
        });
    }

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

    public static void LogBlackStart(int channelNumber, string slotName, string sourceUrl) =>
        LogEventStart("BLACK", channelNumber, slotName, sourceUrl);

    public static void LogBlackEnd(int channelNumber, string slotName, double durationSeconds, string sourceUrl, DateTime? startLocal = null) =>
        LogEventEnd("BLACK", channelNumber, slotName, durationSeconds, sourceUrl, startLocal);

    public static void LogEventStart(string eventType, int channelNumber, string slotName, string sourceUrl, string? detail = null)
    {
        var safeUrl = SecretProtector.SanitizeUrlForLogs(sourceUrl);
        var extra = string.IsNullOrWhiteSpace(detail) ? "" : $" | {SecretProtector.SanitizeUrlForLogs(detail)}";
        WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{eventType} START] CH {channelNumber} ({slotName}){extra} | {safeUrl}");
    }

    public static void LogEventEnd(string eventType, int channelNumber, string slotName, double durationSeconds, string sourceUrl, DateTime? startLocal = null, string? detail = null)
    {
        var safeUrl = SecretProtector.SanitizeUrlForLogs(sourceUrl);
        var startStr = startLocal.HasValue ? $"Start: {startLocal.Value:HH:mm:ss.fff} | " : "";
        var extra = string.IsNullOrWhiteSpace(detail) ? "" : $" | {SecretProtector.SanitizeUrlForLogs(detail)}";
        WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{eventType} END]   CH {channelNumber} ({slotName}) | {startStr}Duration: {durationSeconds:F1}s{extra} | {safeUrl}");
    }

    public static void LogReconnect(int channelNumber, string slotName, double outageSeconds, int attempts, string sourceUrl)
    {
        var safeUrl = SecretProtector.SanitizeUrlForLogs(sourceUrl);
        WriteLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [RECONNECT]     CH {channelNumber} ({slotName}) | Outage: {outageSeconds:F1}s | Attempts: {attempts} | {safeUrl}");
    }

    private static void WriteLine(string line)
    {
        LogChannel.Writer.TryWrite(line);
    }

    /// <summary>
    /// Samples a 16x9 grid of pixels from a BGRA32 buffer (~144 pixels, &lt;0.02ms) to check if the frame is solid black.
    /// Uses studio/TV-range BT.709 black tolerance (avg &lt;= 18 and max &lt;= 28) so limited-range 16-235 black is detected
    /// without false-triggering on dark scenes containing bright logos or overlays.
    /// </summary>
    public static unsafe bool IsBgraFrameBlack(byte* data, int width, int height, int stride, int dataLen)
    {
        if (data == null || width <= 0 || height <= 0 || stride < width * 4) return false;
        const int cols = 16;
        const int rows = 9;
        int sumLuma = 0;
        int maxLuma = 0;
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
                if (luma > maxLuma) maxLuma = luma;
                count++;
            }
        }

        return count > 0 && (sumLuma / count) <= 18 && maxLuma <= 28;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    /// <summary>
    /// Samples a 16x9 grid from a DWM-composited GPU child HWND via PrintWindow(PW_RENDERFULLCONTENT) into a DIB section,
    /// avoiding GDI GetPixel false-black reads on D3D11/OpenGL flip-model swapchains.
    /// </summary>
    public static unsafe bool IsHwndAllBlack(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
        if (!GetClientRect(hwnd, out var rc)) return false;
        int w = rc.Right - rc.Left;
        int h = rc.Bottom - rc.Top;
        if (w < 40 || h < 30) return false;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return false;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down BGRA32
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            hBmp = CreateDIBSection(memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hBmp == IntPtr.Zero || bits == IntPtr.Zero) return false;

            oldObj = SelectObject(memDc, hBmp);
            if (!PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT))
                return false;

            int stride = w * 4;
            int dataLen = stride * h;
            return IsBgraFrameBlack((byte*)bits, w, h, stride, dataLen);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
