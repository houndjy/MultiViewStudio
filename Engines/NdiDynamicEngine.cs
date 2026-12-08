using System.Buffers;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MultiViewStudio.Services;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MultiViewStudio.Engines;

/// <summary>
/// Dynamically loads Processing.NDI.Lib.x64.dll from installed NDI Runtime or app folder
/// (no proprietary NDI binaries redistributed in source repo).
/// </summary>
public static class NdiRuntime
{
    private static readonly object InitLock = new();
    private static IntPtr _libHandle;
    private static bool _initialized;

    public static bool IsAvailable => EnsureLoaded();
    public static string LoadedPath { get; private set; } = string.Empty;

    [StructLayout(LayoutKind.Sequential)]
    public struct NDIlib_source_t
    {
        public IntPtr p_ndi_name;
        public IntPtr p_url_address;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NDIlib_find_create_t
    {
        [MarshalAs(UnmanagedType.U1)] public bool show_local_sources;
        public IntPtr p_groups;
        public IntPtr p_extra_ips;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NDIlib_recv_create_v3_t
    {
        public NDIlib_source_t source_to_connect_to;
        public int color_format;       // 0 = BGRX_BGRA, 1 = UYVY_BGRA, 2 = RGBX_RGBA, 3 = UYVY_RGBA, 100 = fastest
        public int bandwidth;          // 0 = lowest (preview), 100 = highest
        [MarshalAs(UnmanagedType.U1)] public bool allow_video_fields;
        public IntPtr p_ndi_recv_name;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NDIlib_video_frame_v2_t
    {
        public int xres;
        public int yres;
        public int FourCC;
        public int frame_rate_N;
        public int frame_rate_D;
        public float picture_aspect_ratio;
        public int frame_format_type;
        public long timecode;
        public IntPtr p_data;
        public int line_stride_in_bytes;
        public IntPtr p_metadata;
        public long timestamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NDIlib_audio_frame_v3_t
    {
        public int sample_rate;
        public int no_channels;
        public int no_samples;
        public long timecode;
        public int FourCC;
        public IntPtr p_data;
        public int channel_stride_in_bytes;
        public IntPtr p_metadata;
        public long timestamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NDIlib_recv_performance_t
    {
        public long video_frames;
        public long audio_frames;
        public long metadata_frames;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate bool FnInitialize();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr FnFindCreateV2(ref NDIlib_find_create_t create);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void FnFindDestroy(IntPtr finder);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate bool FnFindWaitForSources(IntPtr finder, uint timeoutMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr FnFindGetCurrentSources(IntPtr finder, out uint numSources);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr FnRecvCreateV3(ref NDIlib_recv_create_v3_t create);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void FnRecvDestroy(IntPtr recv);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int FnRecvCaptureV3(IntPtr recv, ref NDIlib_video_frame_v2_t video, ref NDIlib_audio_frame_v3_t audio, IntPtr meta, uint timeoutMs);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void FnRecvFreeVideoV2(IntPtr recv, ref NDIlib_video_frame_v2_t video);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void FnRecvFreeAudioV3(IntPtr recv, ref NDIlib_audio_frame_v3_t audio);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void FnRecvGetPerformance(IntPtr recv, out NDIlib_recv_performance_t total, out NDIlib_recv_performance_t dropped);

    public static FnInitialize? Initialize;
    public static FnFindCreateV2? FindCreateV2;
    public static FnFindDestroy? FindDestroy;
    public static FnFindWaitForSources? FindWaitForSources;
    public static FnFindGetCurrentSources? FindGetCurrentSources;
    public static FnRecvCreateV3? RecvCreateV3;
    public static FnRecvDestroy? RecvDestroy;
    public static FnRecvCaptureV3? RecvCaptureV3;
    public static FnRecvFreeVideoV2? RecvFreeVideoV2;
    public static FnRecvFreeAudioV3? RecvFreeAudioV3;
    public static FnRecvGetPerformance? RecvGetPerformance;

    public static bool EnsureLoaded()
    {
        if (_initialized) return true;
        lock (InitLock)
        {
            if (_initialized) return true;
            var candidates = new List<string>();
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            candidates.Add(Path.Combine(exeDir, "Processing.NDI.Lib.x64.dll"));
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Processing.NDI.Lib.x64.dll"));

            foreach (var envVar in new[] { "NDI_RUNTIME_DIR_V6", "NDI_RUNTIME_DIR_V5", "NDI_RUNTIME_DIR_V4" })
            {
                var d = Environment.GetEnvironmentVariable(envVar);
                if (!string.IsNullOrWhiteSpace(d))
                    candidates.Add(Path.Combine(d, "Processing.NDI.Lib.x64.dll"));
            }

            candidates.Add(@"C:\Program Files\NDI\NDI 6 Runtime\v6\Processing.NDI.Lib.x64.dll");
            candidates.Add(@"C:\Program Files\NDI\NDI 5 Runtime\v5\Processing.NDI.Lib.x64.dll");
            candidates.Add(@"C:\Program Files\NDI\NDI 6 Tools\Runtime\Processing.NDI.Lib.x64.dll");
            candidates.Add(@"C:\Program Files\NDI\NDI 5 Tools\Runtime\Processing.NDI.Lib.x64.dll");
            candidates.Add("Processing.NDI.Lib.x64.dll");

            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (NativeLibrary.TryLoad(path, out _libHandle))
                {
                    LoadedPath = path;
                    break;
                }
            }

            if (_libHandle == IntPtr.Zero) return false;

            try
            {
                Initialize = GetFn<FnInitialize>("NDIlib_initialize");
                FindCreateV2 = GetFn<FnFindCreateV2>("NDIlib_find_create_v2");
                FindDestroy = GetFn<FnFindDestroy>("NDIlib_find_destroy");
                FindWaitForSources = GetFn<FnFindWaitForSources>("NDIlib_find_wait_for_sources");
                FindGetCurrentSources = GetFn<FnFindGetCurrentSources>("NDIlib_find_get_current_sources");
                RecvCreateV3 = GetFn<FnRecvCreateV3>("NDIlib_recv_create_v3");
                RecvDestroy = GetFn<FnRecvDestroy>("NDIlib_recv_destroy");
                RecvCaptureV3 = GetFn<FnRecvCaptureV3>("NDIlib_recv_capture_v3");
                RecvFreeVideoV2 = GetFn<FnRecvFreeVideoV2>("NDIlib_recv_free_video_v2");
                RecvFreeAudioV3 = GetFn<FnRecvFreeAudioV3>("NDIlib_recv_free_audio_v3");
                RecvGetPerformance = GetFn<FnRecvGetPerformance>("NDIlib_recv_get_performance");

                if (Initialize != null && Initialize())
                {
                    _initialized = true;
                    return true;
                }
            }
            catch { }

            return false;
        }
    }

    private static T? GetFn<T>(string name) where T : Delegate
    {
        return NativeLibrary.TryGetExport(_libHandle, name, out var ptr)
            ? Marshal.GetDelegateForFunctionPointer<T>(ptr)
            : null;
    }

    public static List<string> DiscoverSources(int waitMs = 1000)
    {
        var list = new List<string>();
        if (!EnsureLoaded() || FindCreateV2 == null || FindGetCurrentSources == null || FindDestroy == null)
            return list;

        var cfg = new NDIlib_find_create_t { show_local_sources = true };
        IntPtr finder = FindCreateV2(ref cfg);
        if (finder == IntPtr.Zero) return list;

        try
        {
            FindWaitForSources?.Invoke(finder, (uint)Math.Clamp(waitMs, 200, 3000));
            IntPtr ptr = FindGetCurrentSources(finder, out uint count);
            int sz = Marshal.SizeOf<NDIlib_source_t>();
            for (int i = 0; i < count; i++)
            {
                var src = Marshal.PtrToStructure<NDIlib_source_t>(ptr + i * sz);
                var name = Marshal.PtrToStringUTF8(src.p_ndi_name);
                if (!string.IsNullOrWhiteSpace(name)) list.Add(name);
            }
        }
        catch { }
        finally
        {
            FindDestroy(finder);
        }

        return list.Distinct().ToList();
    }
}

public sealed class NdiVideoEngine : IDisposable
{
    private readonly Image _targetImage;
    private CancellationTokenSource? _cts;
    private Task? _worker;
    private WriteableBitmap? _bitmap;

    private WasapiOut? _wasapiOut;
    private BufferedWaveProvider? _audioBuffer;
    private int _sampleRate;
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
    public string StatsText { get; private set; } = "NDI 대기 중";

    public NdiVideoEngine(Image targetImage) => _targetImage = targetImage;

    public void SetAudioState(bool enabled, int gainPercent, string? wasapiDeviceId)
    {
        _audioEnabled = enabled;
        _gainFactor = Math.Clamp(gainPercent, 0, 200) / 100f;
        if (_audioDeviceId != wasapiDeviceId)
        {
            _audioDeviceId = wasapiDeviceId;
            ResetAudio();
        }
    }

    public void Start(string ndiSourceName, bool lowBandwidth, string? wasapiDeviceId)
    {
        Stop();
        if (string.IsNullOrWhiteSpace(ndiSourceName))
        {
            StatsText = "NDI 소스 미지정";
            return;
        }
        if (!NdiRuntime.EnsureLoaded())
        {
            StatsText = "NDI Runtime 미설치 (ndi.video에서 NDI Runtime 설치 또는 DLL 배치)";
            return;
        }

        _audioDeviceId = wasapiDeviceId;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _worker = Task.Run(() => ReceiveLoop(ndiSourceName.Trim(), lowBandwidth, ct), ct);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _worker?.Wait(500); } catch { }
        _cts?.Dispose();
        _cts = null;
        _worker = null;
        IsConnected = false;
        IsCurrentFrameBlack = false;
        PeakLeftDb = -60;
        PeakRightDb = -60;
        ResetAudio();
    }

    private void ReceiveLoop(string sourceName, bool lowBandwidth, CancellationToken ct)
    {
        IntPtr namePtr = IntPtr.Zero;
        IntPtr recvNamePtr = IntPtr.Zero;
        IntPtr recv = IntPtr.Zero;

        try
        {
            var nameBytes = Encoding.UTF8.GetBytes(sourceName + '\0');
            namePtr = Marshal.AllocHGlobal(nameBytes.Length);
            Marshal.Copy(nameBytes, 0, namePtr, nameBytes.Length);

            var rNameBytes = Encoding.UTF8.GetBytes("MultiViewStudio\0");
            recvNamePtr = Marshal.AllocHGlobal(rNameBytes.Length);
            Marshal.Copy(rNameBytes, 0, recvNamePtr, rNameBytes.Length);

            var cfg = new NdiRuntime.NDIlib_recv_create_v3_t
            {
                source_to_connect_to = new NdiRuntime.NDIlib_source_t { p_ndi_name = namePtr, p_url_address = IntPtr.Zero },
                color_format = 0, // BGRX_BGRA
                bandwidth = lowBandwidth ? 0 : 100, // 0 = lowest preview, 100 = highest
                allow_video_fields = false,
                p_ndi_recv_name = recvNamePtr
            };

            recv = NdiRuntime.RecvCreateV3!(ref cfg);
            if (recv == IntPtr.Zero)
            {
                StatsText = "NDI 수신기 생성 실패";
                return;
            }

            var vFrame = new NdiRuntime.NDIlib_video_frame_v2_t();
            var aFrame = new NdiRuntime.NDIlib_audio_frame_v3_t();
            var lastStatUtc = DateTime.UtcNow;
            var lastAnyFrameUtc = DateTime.MinValue;
            long framesInWindow = 0;
            long bytesInWindow = 0;

            while (!ct.IsCancellationRequested)
            {
                int type = NdiRuntime.RecvCaptureV3!(recv, ref vFrame, ref aFrame, IntPtr.Zero, 40);
                if (type == 1 && vFrame.p_data != IntPtr.Zero && vFrame.xres > 0 && vFrame.yres > 0)
                {
                    IsConnected = true;
                    lastAnyFrameUtc = DateTime.UtcNow;
                    ReceivedVideoFrames++;
                    framesInWindow++;
                    int stride = vFrame.line_stride_in_bytes > 0 ? vFrame.line_stride_in_bytes : vFrame.xres * 4;
                    bytesInWindow += (long)stride * vFrame.yres;

                    RenderVideo(vFrame, stride);

                    var now = DateTime.UtcNow;
                    if ((now - lastStatUtc).TotalMilliseconds >= 1000)
                    {
                        double sec = Math.Max(0.1, (now - lastStatUtc).TotalSeconds);
                        double fps = vFrame.frame_rate_D > 0 ? (double)vFrame.frame_rate_N / vFrame.frame_rate_D : framesInWindow / sec;
                        long dropped = 0;
                        if (NdiRuntime.RecvGetPerformance != null)
                        {
                            NdiRuntime.RecvGetPerformance(recv, out _, out var dropPerf);
                            dropped = dropPerf.video_frames;
                        }
                        string modeTag = lowBandwidth ? "NDI-Preview" : "NDI-HQ";
                        StatsText = $"{modeTag} | {vFrame.xres}x{vFrame.yres} | {fps:F1}fps | Drop {dropped}";
                        framesInWindow = 0;
                        bytesInWindow = 0;
                        lastStatUtc = now;
                    }

                    NdiRuntime.RecvFreeVideoV2!(recv, ref vFrame);
                }
                else if (type == 2 && aFrame.p_data != IntPtr.Zero && aFrame.no_samples > 0)
                {
                    lastAnyFrameUtc = DateTime.UtcNow;
                    ProcessAudio(aFrame);
                    NdiRuntime.RecvFreeAudioV3!(recv, ref aFrame);
                }
                else if (IsConnected && lastAnyFrameUtc != DateTime.MinValue && (DateTime.UtcNow - lastAnyFrameUtc).TotalSeconds > 4.0)
                {
                    IsConnected = false;
                    PeakLeftDb = -60;
                    PeakRightDb = -60;
                    StatsText = "NDI 신호 끊김 — 재연결 대기";
                }
            }
        }
        catch (Exception ex)
        {
            StatsText = $"NDI 오류: {ex.Message}";
            IsConnected = false;
        }
        finally
        {
            if (recv != IntPtr.Zero) try { NdiRuntime.RecvDestroy?.Invoke(recv); } catch { }
            if (namePtr != IntPtr.Zero) Marshal.FreeHGlobal(namePtr);
            if (recvNamePtr != IntPtr.Zero) Marshal.FreeHGlobal(recvNamePtr);
            IsConnected = false;
        }
    }

    private unsafe void RenderVideo(NdiRuntime.NDIlib_video_frame_v2_t frame, int srcStride)
    {
        int w = frame.xres, h = frame.yres;
        int len = srcStride * h;
        if (len <= 0) return;

        if (BlackDetectionEnabled)
            IsCurrentFrameBlack = BlackEventLogger.IsBgraFrameBlack((byte*)frame.p_data, w, h, srcStride, len);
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

        var copy = ArrayPool<byte>.Shared.Rent(len);
        Marshal.Copy(frame.p_data, copy, 0, len);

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
                    byte* dst = (byte*)_bitmap.BackBuffer;
                    fixed (byte* src = copy)
                    {
                        for (int y = 0; y < h; y++)
                            Buffer.MemoryCopy(src + y * srcStride, dst + y * dstStride, dstStride, rowBytes);
                    }
                    _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
                }
                finally { _bitmap.Unlock(); }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(copy);
                Interlocked.Exchange(ref _renderInFlight, 0);
            }
        });
    }

    private unsafe void ProcessAudio(NdiRuntime.NDIlib_audio_frame_v3_t frame)
    {
        int ch = Math.Max(1, frame.no_channels);
        int samples = frame.no_samples;
        int sr = frame.sample_rate > 0 ? frame.sample_rate : 48000;
        int chStrideBytes = frame.channel_stride_in_bytes > 0 ? frame.channel_stride_in_bytes : samples * sizeof(float);

        byte* basePtr = (byte*)frame.p_data;
        float* ch0 = (float*)basePtr;
        float* ch1 = ch > 1 ? (float*)(basePtr + chStrideBytes) : ch0;

        float maxL = 0f, maxR = 0f;
        for (int i = 0; i < samples; i++)
        {
            float l = MathF.Abs(ch0[i]);
            float r = MathF.Abs(ch1[i]);
            if (l > maxL) maxL = l;
            if (r > maxR) maxR = r;
        }

        PeakLeftDb = maxL > 0.00001f ? Math.Max(-60, 20 * Math.Log10(maxL)) : -60;
        PeakRightDb = maxR > 0.00001f ? Math.Max(-60, 20 * Math.Log10(maxR)) : -60;

        if (!_audioEnabled) return;
        EnsureAudio(sr);
        if (_audioBuffer == null) return;

        var outBytes = new byte[samples * 2 * sizeof(float)];
        float gain = _gainFactor;
        fixed (byte* p = outBytes)
        {
            float* dst = (float*)p;
            for (int i = 0; i < samples; i++)
            {
                dst[i * 2] = Math.Clamp(ch0[i] * gain, -1f, 1f);
                dst[i * 2 + 1] = Math.Clamp(ch1[i] * gain, -1f, 1f);
            }
        }
        _audioBuffer.AddSamples(outBytes, 0, outBytes.Length);
    }

    private void EnsureAudio(int sr)
    {
        if (_wasapiOut != null && _sampleRate == sr) return;
        ResetAudio();
        try
        {
            var dev = AudioDeviceService.ResolveDevice(_audioDeviceId);
            if (dev == null) return;
            _audioBuffer = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(sr, 2))
            {
                DiscardOnBufferOverflow = true,
                BufferDuration = TimeSpan.FromMilliseconds(250)
            };
            _wasapiOut = new WasapiOut(dev, AudioClientShareMode.Shared, true, 40);
            _wasapiOut.Init(_audioBuffer);
            _wasapiOut.Play();
            _sampleRate = sr;
        }
        catch { ResetAudio(); }
    }

    private void ResetAudio()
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
