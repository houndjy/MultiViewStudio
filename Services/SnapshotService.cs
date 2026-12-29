using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MultiViewStudio.Services;

/// <summary>
/// Captures PNG snapshots of the entire multiview grid (F12) or an individual slot (context menu / auto-black alert)
/// using Win32 screen-rect BitBlt so GPU-composited WebView2 and libmpv HwndHost surfaces are included cleanly.
/// </summary>
public static class SnapshotService
{
    private const int SRCCOPY = 0x00CC0020;
    private const int CAPTUREBLT = 0x40000000;

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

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

    public static string SnapshotRootDirectory
    {
        get
        {
            var dir = Path.Combine(EmbeddedRuntimeExtractor.AppDataRoot, "snapshots");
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

    /// <summary>
    /// Captures the rendered screen rectangle of a WPF FrameworkElement (multiview grid or single slot) to a PNG file.
    /// Must be called on the UI thread to resolve element screen bounds; PNG encoding &amp; file save run quickly.
    /// </summary>
    public static string? CaptureElementToPng(FrameworkElement element, string tag)
    {
        if (element == null || !element.IsVisible || element.ActualWidth < 8 || element.ActualHeight < 8)
            return null;

        try
        {
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            int x = (int)Math.Round(topLeft.X);
            int y = (int)Math.Round(topLeft.Y);
            int w = Math.Max(1, (int)Math.Round(bottomRight.X - topLeft.X));
            int h = Math.Max(1, (int)Math.Round(bottomRight.Y - topLeft.Y));

            var bgra = CaptureScreenRectBgra(x, y, w, h, out int stride);
            if (bgra == null) return null;

            string safeTag = SanitizeFileToken(tag);
            string fileName = $"MV_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{safeTag}.png";
            string outPath = Path.Combine(TodaySnapshotDirectory, fileName);

            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bgra, stride);
            bmp.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            encoder.Save(fs);
            return outPath;
        }
        catch
        {
            return null;
        }
    }

    private static unsafe byte[]? CaptureScreenRectBgra(int x, int y, int w, int h, out int stride)
    {
        stride = w * 4;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBmp = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            hBmp = CreateDIBSection(memDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (hBmp == IntPtr.Zero || bits == IntPtr.Zero) return null;

            oldObj = SelectObject(memDc, hBmp);
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, x, y, SRCCOPY | CAPTUREBLT))
                return null;

            int total = stride * h;
            var pixels = new byte[total];
            Marshal.Copy(bits, pixels, 0, total);
            return pixels;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldObj);
            if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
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
