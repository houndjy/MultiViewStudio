using System.Buffers;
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
/// rendering BGRA frames directly into an Avalonia WriteableBitmap with real-time stereo VU metering
/// and native CoreAudio (AudioQueue) float32 stereo audio output.
/// </summary>
public sealed class MacOmtEngine : IDisposable
{
    private const string AudioToolboxLib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const uint AudioFormatLinearPCM = 0x6C70636D; // 'lpcm'
    private const uint AudioFormatFlagIsFloat = 1u;
    private const uint AudioFormatFlagIsPacked = 8u;

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioStreamBasicDescription
    {
        public double mSampleRate;
        public uint mFormatID;
        public uint mFormatFlags;
        public uint mBytesPerPacket;
        public uint mFramesPerPacket;
        public uint mBytesPerFrame;
        public uint mChannelsPerFrame;
        public uint mBitsPerChannel;
        public uint mReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioQueueBuffer
    {
        public uint mAudioDataBytesCapacity;
        public IntPtr mAudioData;
        public uint mAudioDataByteSize;
        public IntPtr mUserData;
        public uint mPacketDescriptionCapacity;
        public IntPtr mPacketDescriptions;
        public uint mPacketDescriptionCount;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AudioQueueOutputCallback(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer);

    [DllImport(AudioToolboxLib)]
    private static extern int AudioQueueNewOutput(
        ref AudioStreamBasicDescription inFormat,
        AudioQueueOutputCallback inCallbackProc,
        IntPtr inUserData,
        IntPtr inCallbackRunLoop,
        IntPtr inCallbackRunLoopMode,
        uint inFlags,
        out IntPtr outAQ);

    [DllImport(AudioToolboxLib)]
    private static extern int AudioQueueAllocateBuffer(IntPtr inAQ, uint inBufferByteSize, out IntPtr outBuffer);

    [DllImport(AudioToolboxLib)]
    private static extern int AudioQueueEnqueueBuffer(IntPtr inAQ, IntPtr inBuffer, uint inNumPacketDescs, IntPtr inPacketDescs);

    [DllImport(AudioToolboxLib)]
    private static extern int AudioQueueStart(IntPtr inAQ, IntPtr inStartTime);

    [DllImport(AudioToolboxLib)]
    private static extern int AudioQueueDispose(IntPtr inAQ, [MarshalAs(UnmanagedType.I1)] bool inImmediate);

    private readonly Image _targetImage;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private WriteableBitmap? _bitmap;
    private int _renderInFlight;
    private int _sessionId;
    private volatile bool _audioEnabled;
    private volatile float _gainFactor = 1.0f;
    private volatile bool _disposed;
    private DateTime _lastAudioFrameUtc = DateTime.MinValue;

    // CoreAudio ring buffer & queue state
    private readonly object _audioLock = new();
    private readonly object _queueLifecycleLock = new();
    private float[] _ringBuffer = new float[48000 * 2]; // 0.5s stereo float32 ring
    private int _ringRead;
    private int _ringWrite;
    private int _ringCount;
    private IntPtr _audioQueue;
    private int _audioSampleRate;
    private AudioQueueOutputCallback? _aqCallback;

    public bool IsConnected { get; private set; }
    public bool IsCurrentFrameBlack { get; private set; }
    public double CurrentMbps { get; private set; }
    public double PeakLeftDb { get; private set; } = -60;
    public double PeakRightDb { get; private set; } = -60;
    public string StatsText { get; private set; } = "OMT 대기 중";

    public MacOmtEngine(Image targetImage) => _targetImage = targetImage;

    public void SetAudioState(bool enabled, int gainPercent)
    {
        _audioEnabled = enabled;
        _gainFactor = Math.Clamp(gainPercent, 0, 200) / 100f;
        if (!enabled)
        {
            lock (_audioLock)
            {
                _ringRead = 0;
                _ringWrite = 0;
                _ringCount = 0;
            }
        }
    }

    public void Start(string address, bool previewMode)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(address)) { StatsText = "OMT 주소 미지정"; return; }

        int session = Interlocked.Increment(ref _sessionId);
        var cts = new CancellationTokenSource();
        _cts = cts;
        var ct = cts.Token;
        _worker = Task.Run(() => ReceiveLoop(address.Trim(), previewMode, session, cts, ct), ct);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _sessionId);
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch { }
        try { _worker?.Wait(400); } catch { }
        _worker = null;
        IsConnected = false;
        IsCurrentFrameBlack = false;
        CurrentMbps = 0;
        PeakLeftDb = -60;
        PeakRightDb = -60;
        DisposeAudioQueue();

        var oldBmp = _bitmap;
        _bitmap = null;
        if (oldBmp != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_targetImage.Source, oldBmp))
                    _targetImage.Source = null;
                oldBmp.Dispose();
            });
        }
    }

    private void ReceiveLoop(string address, bool previewMode, int session, CancellationTokenSource ownCts, CancellationToken ct)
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
                bool connected = rx.IsConnected();
                if (!connected && IsConnected)
                {
                    PeakLeftDb = -60;
                    PeakRightDb = -60;
                    CurrentMbps = 0;
                    IsCurrentFrameBlack = false;
                }
                IsConnected = connected;
                if (rx.Receive(OMTFrameType.Video | OMTFrameType.Audio, 40, ref frame))
                {
                    if (frame.Type == OMTFrameType.Video && frame.Data != IntPtr.Zero && frame.Width > 0 && frame.Height > 0)
                    {
                        RenderFrame(frame, session);
                        var now = DateTime.UtcNow;
                        if ((now - lastStat).TotalMilliseconds >= 1000)
                        {
                            var st = rx.GetVideoStatistics();
                            double sec = Math.Max(0.1, (now - lastStat).TotalSeconds);
                            double mbps = ((st.BytesReceived - lastBytes) * 8.0) / (sec * 1_000_000.0);
                            lastBytes = st.BytesReceived;
                            lastStat = now;
                            CurrentMbps = Math.Max(0, mbps);
                            StatsText = $"{frame.Width}x{frame.Height} · {frame.FrameRate:F1}fps · {CurrentMbps:F1} Mbps";
                        }
                    }
                    else if (frame.Type == OMTFrameType.Audio && frame.Data != IntPtr.Zero && frame.SamplesPerChannel > 0)
                    {
                        _lastAudioFrameUtc = DateTime.UtcNow;
                        ProcessAudioFrame(frame, session, ct);
                    }
                }
                // Decay VU peaks to -60 dB if no audio frames arrive for >400ms
                if (_lastAudioFrameUtc != DateTime.MinValue && (DateTime.UtcNow - _lastAudioFrameUtc).TotalMilliseconds > 400)
                {
                    PeakLeftDb = -60;
                    PeakRightDb = -60;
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
            IsCurrentFrameBlack = false;
            CurrentMbps = 0;
            PeakLeftDb = -60;
            PeakRightDb = -60;
            DisposeAudioQueue();
            try { ownCts.Dispose(); } catch { }
        }
    }

    private unsafe void RenderFrame(OMTMediaFrame frame, int session)
    {
        int w = frame.Width, h = frame.Height;
        int srcStride = frame.Stride > 0 ? frame.Stride : w * 4;
        long totalLong = (long)srcStride * h;
        if (w <= 0 || h <= 0 || totalLong <= 0 || totalLong > int.MaxValue) return;
        int bytes = Math.Min(frame.DataLength, (int)totalLong);
        if (bytes <= 0) return;

        // Lightweight studio-range black check
        int sumL = 0, maxL = 0, cnt = 0;
        byte* rawPtr = (byte*)frame.Data;
        for (int r = 1; r <= 9; r++)
        {
            int y = (h * r) / 10;
            int rowOff = y * srcStride;
            for (int c = 1; c <= 16; c++)
            {
                int x = (w * c) / 17;
                int off = rowOff + x * 4;
                if (off + 2 >= bytes) continue;
                int luma = (rawPtr[off + 2] * 54 + rawPtr[off + 1] * 183 + rawPtr[off] * 19) >> 8;
                sumL += luma;
                if (luma > maxL) maxL = luma;
                cnt++;
            }
        }
        IsCurrentFrameBlack = cnt > 0 && (sumL / cnt) <= 18 && maxL <= 28;

        if (Interlocked.CompareExchange(ref _renderInFlight, 1, 0) != 0) return;

        var copy = ArrayPool<byte>.Shared.Rent(bytes);
        Marshal.Copy(frame.Data, copy, 0, bytes);

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (_disposed || Volatile.Read(ref _sessionId) != session) return;
                if (_bitmap == null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
                {
                    var old = _bitmap;
                    _bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    _targetImage.Source = _bitmap;
                    old?.Dispose();
                }
                else if (!ReferenceEquals(_targetImage.Source, _bitmap))
                {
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
                        if (off + rowBytes > bytes) break;
                        Buffer.MemoryCopy(src + off, dst + (y * dstStride), dstStride, rowBytes);
                    }
                }
                _targetImage.InvalidateVisual();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(copy);
                Interlocked.Exchange(ref _renderInFlight, 0);
            }
        });
    }

    private unsafe void ProcessAudioFrame(OMTMediaFrame frame, int session, CancellationToken ct)
    {
        int ch = Math.Max(1, frame.Channels);
        int samples = frame.SamplesPerChannel;
        int sampleRate = frame.SampleRate > 0 ? frame.SampleRate : 48000;
        long totalBytes = (long)ch * samples * sizeof(float);
        if (samples <= 0 || totalBytes <= 0 || frame.DataLength < totalBytes) return;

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

        if (!_audioEnabled || !OperatingSystem.IsMacOS() || ct.IsCancellationRequested) return;

        EnsureAudioQueue(sampleRate, session, ct);
        if (_audioQueue == IntPtr.Zero) return;

        float gain = _gainFactor;
        lock (_audioLock)
        {
            int cap = _ringBuffer.Length;
            for (int i = 0; i < samples; i++)
            {
                float l = Math.Clamp(src[i] * gain, -1f, 1f);
                float r = ch > 1 ? Math.Clamp(src[samples + i] * gain, -1f, 1f) : l;

                if (_ringCount + 2 > cap)
                {
                    // Drop oldest stereo frame to maintain low latency
                    _ringRead = (_ringRead + 2) % cap;
                    _ringCount -= 2;
                }
                _ringBuffer[_ringWrite] = l;
                _ringBuffer[(_ringWrite + 1) % cap] = r;
                _ringWrite = (_ringWrite + 2) % cap;
                _ringCount += 2;
            }
        }
    }

    private void EnsureAudioQueue(int sampleRate, int session, CancellationToken ct)
    {
        lock (_queueLifecycleLock)
        {
            if (_disposed || ct.IsCancellationRequested || Volatile.Read(ref _sessionId) != session) return;
            if (_audioQueue != IntPtr.Zero && _audioSampleRate == sampleRate) return;
            DisposeAudioQueueLocked();
            if (!OperatingSystem.IsMacOS()) return;

            try
            {
                var desc = new AudioStreamBasicDescription
                {
                    mSampleRate = sampleRate,
                    mFormatID = AudioFormatLinearPCM,
                    mFormatFlags = AudioFormatFlagIsFloat | AudioFormatFlagIsPacked,
                    mBytesPerPacket = 8,
                    mFramesPerPacket = 1,
                    mBytesPerFrame = 8,
                    mChannelsPerFrame = 2,
                    mBitsPerChannel = 32,
                    mReserved = 0
                };

                _aqCallback = OnAudioQueueOutput;
                if (AudioQueueNewOutput(ref desc, _aqCallback, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out _audioQueue) != 0 || _audioQueue == IntPtr.Zero)
                {
                    _audioQueue = IntPtr.Zero;
                    return;
                }

                _audioSampleRate = sampleRate;
                const uint bufBytes = 1024 * 2 * sizeof(float); // 1024 stereo frames (~21ms @ 48kHz)
                for (int i = 0; i < 3; i++)
                {
                    if (AudioQueueAllocateBuffer(_audioQueue, bufBytes, out IntPtr bufPtr) == 0 && bufPtr != IntPtr.Zero)
                    {
                        FillAudioQueueBuffer(bufPtr, bufBytes);
                        AudioQueueEnqueueBuffer(_audioQueue, bufPtr, 0, IntPtr.Zero);
                    }
                }
                AudioQueueStart(_audioQueue, IntPtr.Zero);
            }
            catch
            {
                DisposeAudioQueueLocked();
            }
        }
    }

    private void OnAudioQueueOutput(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer)
    {
        if (_disposed || inAQ == IntPtr.Zero || inBuffer == IntPtr.Zero) return;
        try
        {
            var buf = Marshal.PtrToStructure<AudioQueueBuffer>(inBuffer);
            FillAudioQueueBuffer(inBuffer, buf.mAudioDataBytesCapacity);
            AudioQueueEnqueueBuffer(inAQ, inBuffer, 0, IntPtr.Zero);
        }
        catch { }
    }

    private unsafe void FillAudioQueueBuffer(IntPtr bufPtr, uint byteCapacity)
    {
        var buf = Marshal.PtrToStructure<AudioQueueBuffer>(bufPtr);
        int floatCount = (int)(byteCapacity / sizeof(float));
        float* dst = (float*)buf.mAudioData;

        if (!_audioEnabled)
        {
            for (int i = 0; i < floatCount; i++) dst[i] = 0f;
        }
        else
        {
            lock (_audioLock)
            {
                int cap = _ringBuffer.Length;
                int avail = Math.Min(floatCount, _ringCount);
                for (int i = 0; i < avail; i++)
                {
                    dst[i] = _ringBuffer[_ringRead];
                    _ringRead = (_ringRead + 1) % cap;
                }
                _ringCount -= avail;
                for (int i = avail; i < floatCount; i++)
                    dst[i] = 0f;
            }
        }

        buf.mAudioDataByteSize = byteCapacity;
        Marshal.StructureToPtr(buf, bufPtr, false);
    }

    private void DisposeAudioQueue()
    {
        lock (_queueLifecycleLock) { DisposeAudioQueueLocked(); }
    }

    private void DisposeAudioQueueLocked()
    {
        var q = _audioQueue;
        _audioQueue = IntPtr.Zero;
        _audioSampleRate = 0;
        if (q != IntPtr.Zero && OperatingSystem.IsMacOS())
        {
            try { AudioQueueDispose(q, true); } catch { }
        }
        lock (_audioLock)
        {
            _ringRead = 0;
            _ringWrite = 0;
            _ringCount = 0;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
