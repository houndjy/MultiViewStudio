using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using libomtnet;

namespace MultiViewStudio.Mac.Engines;

/// <summary>
/// macOS native OMT receiver using official libomtnet.dll + libvmx.dylib,
/// rendering BGRA frames directly into an Avalonia WriteableBitmap with real-time stereo VU metering.
/// </summary>
public sealed class MacOmtEngine : IDisposable
{
    private readonly Image _targetImage;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private WriteableBitmap? _bitmap;
    private volatile bool _disposed;

    public bool IsConnected { get; private set; }
    public double PeakLeftDb { get; private set; } = -60;
    public double PeakRightDb { get; private set; } = -60;
    public string StatsText { get; private set; } = "OMT 대기 중";

    public MacOmtEngine(Image targetImage) => _targetImage = targetImage;

    public void Start(string address, bool previewMode)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(address)) { StatsText = "OMT 주소 미지정"; return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _worker = Task.Run(() => ReceiveLoop(address.Trim(), previewMode, ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _worker?.Wait(400); } catch { }
        _cts?.Dispose();
        _cts = null;
        _worker = null;
        IsConnected = false;
        PeakLeftDb = -60;
        PeakRightDb = -60;
    }

    private void ReceiveLoop(string address, bool previewMode, CancellationToken ct)
    {
        OMTReceive? rx = null;
        long lastBytes = 0;
        var lastStat = DateTime.UtcNow;

        try
        {
            rx = new OMTReceive(
                address,
                OMTFrameType.Video | OMTFrameType.Audio,
                OMTPreferredVideoFormat.BGRA,
                previewMode ? OMTReceiveFlags.Preview : OMTReceiveFlags.None);

            var frame = new OMTMediaFrame();
            while (!ct.IsCancellationRequested)
            {
                IsConnected = rx.IsConnected();
                if (rx.Receive(OMTFrameType.Video | OMTFrameType.Audio, 40, ref frame))
                {
                    if (frame.Type == OMTFrameType.Video && frame.Data != IntPtr.Zero && frame.Width > 0 && frame.Height > 0)
                    {
                        RenderFrame(frame);
                        var now = DateTime.UtcNow;
                        if ((now - lastStat).TotalMilliseconds >= 1000)
                        {
                            var st = rx.GetVideoStatistics();
                            double sec = Math.Max(0.1, (now - lastStat).TotalSeconds);
                            double mbps = ((st.BytesReceived - lastBytes) * 8.0) / (sec * 1_000_000.0);
                            lastBytes = st.BytesReceived;
                            lastStat = now;
                            StatsText = $"{frame.Width}x{frame.Height} · {frame.FrameRate:F1}fps · {Math.Max(0, mbps):F1} Mbps";
                        }
                    }
                    else if (frame.Type == OMTFrameType.Audio && frame.Data != IntPtr.Zero && frame.SamplesPerChannel > 0)
                    {
                        SampleAudioMeter(frame);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            StatsText = $"OMT 오류: {ex.Message}";
            IsConnected = false;
        }
        finally
        {
            try { rx?.Dispose(); } catch { }
            IsConnected = false;
        }
    }

    private unsafe void RenderFrame(OMTMediaFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        int srcStride = frame.Stride > 0 ? frame.Stride : w * 4;
        int bytes = Math.Min(frame.DataLength, srcStride * h);
        if (bytes <= 0) return;

        var copy = new byte[bytes];
        Marshal.Copy(frame.Data, copy, 0, bytes);

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            if (_bitmap == null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
            {
                _bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                _targetImage.Source = _bitmap;
            }
            using var fb = _bitmap.Lock();
            int dstStride = fb.RowBytes;
            int rowBytes = Math.Min(srcStride, dstStride);
            byte* dst = (byte*)fb.Address;
            fixed (byte* src = copy)
            {
                for (int y = 0; y < h; y++)
                {
                    int off = y * srcStride;
                    if (off + rowBytes > copy.Length) break;
                    Buffer.MemoryCopy(src + off, dst + (y * dstStride), dstStride, rowBytes);
                }
            }
            _targetImage.InvalidateVisual();
        });
    }

    private unsafe void SampleAudioMeter(OMTMediaFrame frame)
    {
        int ch = Math.Max(1, frame.Channels);
        int samples = frame.SamplesPerChannel;
        if (frame.DataLength < ch * samples * sizeof(float)) return;

        float* src = (float*)frame.Data;
        float maxL = 0, maxR = 0;
        for (int i = 0; i < samples; i++)
        {
            float l = MathF.Abs(src[i]);
            if (l > maxL) maxL = l;
            float r = ch > 1 ? MathF.Abs(src[samples + i]) : l;
            if (r > maxR) maxR = r;
        }
        PeakLeftDb = maxL > 0.00001f ? Math.Max(-60, 20 * Math.Log10(maxL)) : -60;
        PeakRightDb = maxR > 0.00001f ? Math.Max(-60, 20 * Math.Log10(maxR)) : -60;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
