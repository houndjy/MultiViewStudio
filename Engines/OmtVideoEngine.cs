using System.Buffers;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using libomtnet;
using MultiViewStudio.Models;
using MultiViewStudio.Services;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiViewStudio.Engines;

public sealed class OmtVideoEngine : IDisposable
{
    private readonly Image _targetImage;
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private WriteableBitmap? _bitmap;

    private WasapiOut? _wasapiOut;
    private BufferedWaveProvider? _audioBuffer;
    private int _currentSampleRate;
    private int _currentChannels;
    private string? _audioDeviceId;

    private volatile bool _audioEnabled;
    private volatile float _gainFactor = 1.0f;
    private volatile bool _disposed;

    public double PeakLeftDb { get; private set; } = -60;
    public double PeakRightDb { get; private set; } = -60;
    public bool IsConnected { get; private set; }
    public bool IsCurrentFrameBlack { get; private set; }
    public volatile bool BlackDetectionEnabled;
    public volatile int MaxRenderFps;
    private long _lastRenderTick;
    private int _renderInFlight;
    public long ReceivedVideoFrames { get; private set; }
    public double CurrentMbps { get; private set; }
    public string StatsText { get; private set; } = "OMT 연결 대기";

    public OmtVideoEngine(Image targetImage)
    {
        _targetImage = targetImage;
    }

    public void SetAudioState(bool enabled, int gainPercent, string? wasapiDeviceId)
    {
        _audioEnabled = enabled;
        _gainFactor = Math.Clamp(gainPercent, 0, 200) / 100f;
        if (_audioDeviceId != wasapiDeviceId)
        {
            _audioDeviceId = wasapiDeviceId;
            ResetAudioOutput();
        }
    }

    public void Start(string address, bool previewMode, string? wasapiDeviceId)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(address))
        {
            StatsText = "OMT 주소 미지정";
            return;
        }

        _audioDeviceId = wasapiDeviceId;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _workerTask = Task.Run(() => ReceiveLoop(address.Trim(), previewMode, ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _workerTask?.Wait(500); } catch { }
        _cts?.Dispose();
        _cts = null;
        _workerTask = null;
        IsConnected = false;
        CurrentMbps = 0;
        PeakLeftDb = -60;
        PeakRightDb = -60;
        ResetAudioOutput();
    }

    private void ReceiveLoop(string address, bool previewMode, CancellationToken ct)
    {
        OMTReceive? receiver = null;
        long lastBytes = 0;
        var lastStatTime = DateTime.UtcNow;

        try
        {
            var flags = previewMode ? OMTReceiveFlags.Preview : OMTReceiveFlags.None;
            receiver = new OMTReceive(
                address,
                OMTFrameType.Video | OMTFrameType.Audio,
                OMTPreferredVideoFormat.BGRA,
                flags);

            var frame = new OMTMediaFrame();

            while (!ct.IsCancellationRequested)
            {
                IsConnected = receiver.IsConnected();

                if (receiver.Receive(OMTFrameType.Video | OMTFrameType.Audio, 40, ref frame))
                {
                    if (frame.Type == OMTFrameType.Video && frame.Data != IntPtr.Zero && frame.Width > 0 && frame.Height > 0)
                    {
                        ReceivedVideoFrames++;
                        RenderVideoFrame(frame);

                        var now = DateTime.UtcNow;
                        if ((now - lastStatTime).TotalMilliseconds >= 1000)
                        {
                            var stats = receiver.GetVideoStatistics();
                            double sec = Math.Max(0.1, (now - lastStatTime).TotalSeconds);
                            double mbps = ((stats.BytesReceived - lastBytes) * 8.0) / (sec * 1_000_000.0);
                            lastBytes = stats.BytesReceived;
                            lastStatTime = now;
                            CurrentMbps = Math.Max(0, mbps);
                            StatsText = $"VMX1 4:2:2 | {frame.Width}x{frame.Height} | {frame.FrameRate:F1}fps | {CurrentMbps:F1} Mbps | Drop {stats.FramesDropped}";
                        }
                    }
                    else if (frame.Type == OMTFrameType.Audio && frame.Data != IntPtr.Zero && frame.SamplesPerChannel > 0)
                    {
                        ProcessAudioFrame(frame);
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
            try { receiver?.Dispose(); } catch { }
            IsConnected = false;
        }
    }

    private unsafe void RenderVideoFrame(OMTMediaFrame frame)
    {
        int w = frame.Width;
        int h = frame.Height;
        int srcStride = frame.Stride > 0 ? frame.Stride : w * 4;
        int copyBytes = Math.Min(frame.DataLength, srcStride * h);
        if (copyBytes <= 0) return;

        if (BlackDetectionEnabled)
            IsCurrentFrameBlack = BlackEventLogger.IsBgraFrameBlack((byte*)frame.Data, w, h, srcStride, copyBytes);
        else
            IsCurrentFrameBlack = false;

        int maxFps = MaxRenderFps;
        if (maxFps > 0)
        {
            long nowTick = Environment.TickCount64;
            if (nowTick - _lastRenderTick < (1000 / maxFps)) return;
            _lastRenderTick = nowTick;
        }
        if (Interlocked.CompareExchange(ref _renderInFlight, 1, 0) != 0) return;

        // Rent pooled buffer off the receive thread before handing to UI thread (zero per-frame GC churn)
        var managedCopy = ArrayPool<byte>.Shared.Rent(copyBytes);
        Marshal.Copy(frame.Data, managedCopy, 0, copyBytes);

        _targetImage.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (_disposed) return;
                if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
                {
                    _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                    _targetImage.Source = _bitmap;
                }

                _bitmap.Lock();
                try
                {
                    int dstStride = _bitmap.BackBufferStride;
                    int rowBytes = Math.Min(srcStride, dstStride);
                    byte* dstPtr = (byte*)_bitmap.BackBuffer;
                    fixed (byte* srcBase = managedCopy)
                    {
                        for (int y = 0; y < h; y++)
                        {
                            int srcOff = y * srcStride;
                            if (srcOff + rowBytes > copyBytes) break;
                            Buffer.MemoryCopy(srcBase + srcOff, dstPtr + (y * dstStride), dstStride, rowBytes);
                        }
                    }
                    _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
                }
                finally
                {
                    _bitmap.Unlock();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(managedCopy);
                Interlocked.Exchange(ref _renderInFlight, 0);
            }
        });
    }

    private unsafe void ProcessAudioFrame(OMTMediaFrame frame)
    {
        int channels = Math.Max(1, frame.Channels);
        int samples = frame.SamplesPerChannel;
        int sampleRate = frame.SampleRate > 0 ? frame.SampleRate : 48000;
        int totalFloats = channels * samples;
        if (frame.DataLength < totalFloats * sizeof(float)) return;

        float* src = (float*)frame.Data;
        float maxL = 0f, maxR = 0f;

        // OMT audio is 32-bit float planar: [ch0 samples...][ch1 samples...]
        for (int i = 0; i < samples; i++)
        {
            float l = MathF.Abs(src[i]);
            if (l > maxL) maxL = l;
            float r = channels > 1 ? MathF.Abs(src[samples + i]) : l;
            if (r > maxR) maxR = r;
        }

        PeakLeftDb = maxL > 0.00001f ? Math.Max(-60, 20 * Math.Log10(maxL)) : -60;
        PeakRightDb = maxR > 0.00001f ? Math.Max(-60, 20 * Math.Log10(maxR)) : -60;

        if (!_audioEnabled) return;

        EnsureAudioOutput(sampleRate, 2);
        if (_audioBuffer == null) return;

        // Interleave first 2 channels as stereo IEEE float32 with gain
        var outBytes = new byte[samples * 2 * sizeof(float)];
        float gain = _gainFactor;
        fixed (byte* outPtr = outBytes)
        {
            float* dst = (float*)outPtr;
            for (int i = 0; i < samples; i++)
            {
                float l = Math.Clamp(src[i] * gain, -1f, 1f);
                float r = channels > 1 ? Math.Clamp(src[samples + i] * gain, -1f, 1f) : l;
                dst[i * 2] = l;
                dst[i * 2 + 1] = r;
            }
        }
        _audioBuffer.AddSamples(outBytes, 0, outBytes.Length);
    }

    private void EnsureAudioOutput(int sampleRate, int channels)
    {
        if (_wasapiOut != null && _currentSampleRate == sampleRate && _currentChannels == channels)
            return;

        ResetAudioOutput();
        try
        {
            var device = AudioDeviceService.ResolveDevice(_audioDeviceId);
            if (device == null) return;

            var fmt = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _audioBuffer = new BufferedWaveProvider(fmt)
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(250)
            };
            _wasapiOut = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
            _wasapiOut.Init(_audioBuffer);
            _wasapiOut.Play();
            _currentSampleRate = sampleRate;
            _currentChannels = channels;
        }
        catch
        {
            ResetAudioOutput();
        }
    }

    private void ResetAudioOutput()
    {
        try { _wasapiOut?.Stop(); } catch { }
        try { _wasapiOut?.Dispose(); } catch { }
        _wasapiOut = null;
        _audioBuffer = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
