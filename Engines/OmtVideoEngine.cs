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

    private readonly object _audioLock = new();
    private MMDevice? _audioDevice;
    private WasapiOut? _wasapiOut;
    private BufferedWaveProvider? _audioBuffer;
    private byte[] _audioScratch = Array.Empty<byte>();
    private int _currentSampleRate;
    private int _currentChannels;
    private string? _audioDeviceId;

    private volatile bool _audioEnabled;
    private volatile float _gainFactor = 1.0f;
    private volatile bool _disposed;
    private int _sessionId;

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
        lock (_audioLock)
        {
            if (_audioDeviceId != wasapiDeviceId || !enabled)
            {
                _audioDeviceId = wasapiDeviceId;
                ResetAudioOutputLocked();
            }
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

        int session = Interlocked.Increment(ref _sessionId);
        lock (_audioLock) { _audioDeviceId = wasapiDeviceId; }
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _workerTask = Task.Run(() => ReceiveLoop(address.Trim(), previewMode, session, ct), ct);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _sessionId);
        try { _cts?.Cancel(); } catch { }
        try { _workerTask?.Wait(500); } catch { }
        _cts?.Dispose();
        _cts = null;
        _workerTask = null;
        IsConnected = false;
        IsCurrentFrameBlack = false;
        CurrentMbps = 0;
        PeakLeftDb = -60;
        PeakRightDb = -60;
        lock (_audioLock) { ResetAudioOutputLocked(); }
    }

    private void ReceiveLoop(string address, bool previewMode, int session, CancellationToken ct)
    {
        OMTReceive? receiver = null;
        long lastBytes = 0;
        var lastStatTime = DateTime.UtcNow;
        var lastVideoUtc = DateTime.UtcNow;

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
                bool connected = receiver.IsConnected();
                if (!connected && IsConnected)
                {
                    PeakLeftDb = -60;
                    PeakRightDb = -60;
                    CurrentMbps = 0;
                    IsCurrentFrameBlack = false;
                    StatsText = "OMT 신호 끊김 — 재연결 대기";
                }
                IsConnected = connected;

                if (receiver.Receive(OMTFrameType.Video | OMTFrameType.Audio, 40, ref frame))
                {
                    if (frame.Type == OMTFrameType.Video && frame.Data != IntPtr.Zero && frame.Width > 0 && frame.Height > 0)
                    {
                        ReceivedVideoFrames++;
                        lastVideoUtc = DateTime.UtcNow;
                        RenderVideoFrame(frame, session);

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
                        ProcessAudioFrame(frame, ct);
                    }
                }
                else if (connected && (DateTime.UtcNow - lastVideoUtc).TotalSeconds > 2.0)
                {
                    CurrentMbps = 0;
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
            CurrentMbps = 0;
            PeakLeftDb = -60;
            PeakRightDb = -60;
            IsCurrentFrameBlack = false;
        }
    }

    private unsafe void RenderVideoFrame(OMTMediaFrame frame, int session)
    {
        int w = frame.Width;
        int h = frame.Height;
        int srcStride = frame.Stride > 0 ? frame.Stride : w * 4;
        long totalLong = (long)srcStride * h;
        if (w <= 0 || h <= 0 || srcStride < w * 4 || totalLong <= 0 || totalLong > int.MaxValue) return;
        int copyBytes = Math.Min(frame.DataLength, (int)totalLong);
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
        if (_targetImage.Dispatcher.HasShutdownStarted) return;
        if (Interlocked.CompareExchange(ref _renderInFlight, 1, 0) != 0) return;

        byte[]? managedCopy = null;
        try
        {
            managedCopy = ArrayPool<byte>.Shared.Rent(copyBytes);
            Marshal.Copy(frame.Data, managedCopy, 0, copyBytes);

            var op = _targetImage.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (_disposed || Volatile.Read(ref _sessionId) != session) return;
                    if (_bitmap == null || _bitmap.PixelWidth != w || _bitmap.PixelHeight != h)
                    {
                        _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                    }
                    if (!ReferenceEquals(_targetImage.Source, _bitmap))
                        _targetImage.Source = _bitmap;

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
            op.Aborted += (_, _) =>
            {
                ArrayPool<byte>.Shared.Return(managedCopy);
                Interlocked.Exchange(ref _renderInFlight, 0);
            };
        }
        catch
        {
            if (managedCopy != null) ArrayPool<byte>.Shared.Return(managedCopy);
            Interlocked.Exchange(ref _renderInFlight, 0);
        }
    }

    private unsafe void ProcessAudioFrame(OMTMediaFrame frame, CancellationToken ct)
    {
        int channels = Math.Max(1, frame.Channels);
        int samples = frame.SamplesPerChannel;
        int sampleRate = frame.SampleRate > 0 ? frame.SampleRate : 48000;
        long totalBytes = (long)channels * samples * sizeof(float);
        if (samples <= 0 || totalBytes <= 0 || frame.DataLength < totalBytes) return;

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

        if (!_audioEnabled || ct.IsCancellationRequested) return;

        int outLen = samples * 2 * sizeof(float);
        if (_audioScratch.Length < outLen)
            _audioScratch = new byte[outLen];

        float gain = _gainFactor;
        fixed (byte* outPtr = _audioScratch)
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

        lock (_audioLock)
        {
            if (!_audioEnabled || ct.IsCancellationRequested) return;
            EnsureAudioOutputLocked(sampleRate, 2);
            _audioBuffer?.AddSamples(_audioScratch, 0, outLen);
        }
    }

    private void EnsureAudioOutputLocked(int sampleRate, int channels)
    {
        if (_wasapiOut != null && _currentSampleRate == sampleRate && _currentChannels == channels)
            return;

        ResetAudioOutputLocked();
        try
        {
            var device = AudioDeviceService.ResolveDevice(_audioDeviceId);
            if (device == null) return;
            _audioDevice = device;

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
            ResetAudioOutputLocked();
        }
    }

    private void ResetAudioOutputLocked()
    {
        try { _wasapiOut?.Stop(); } catch { }
        try { _wasapiOut?.Dispose(); } catch { }
        try { _audioDevice?.Dispose(); } catch { }
        _wasapiOut = null;
        _audioBuffer = null;
        _audioDevice = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
