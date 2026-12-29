using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using MultiViewStudio.Mac.Models;

namespace MultiViewStudio.Mac.Engines;

/// <summary>
/// In-process macOS libmpv.2.dylib video/audio engine using MPV_RENDER_API_TYPE_SW ("sw")
/// with VideoToolbox hardware decode (hwdec=videotoolbox-copy) rendering directly into an Avalonia WriteableBitmap.
/// Eliminates detached external mpv windows, provides live in-process mute/volume, resolution/FPS/bitrate/drop stats,
/// and black-frame detection. Automatically falls back to MacMpvHelper CLI when libmpv.2.dylib is absent.
/// </summary>
public sealed class MacLibMpvEngine : IDisposable
{
    private const int MpvFormatInt64 = 4;
    private const int MpvFormatDouble = 5;
    private const int MpvEventShutdown = 1;
    private const int MpvRenderParamInvalid = 0;
    private const int MpvRenderParamApiType = 1;
    private const int MpvRenderParamSwSize = 17;
    private const int MpvRenderParamSwFormat = 18;
    private const int MpvRenderParamSwStride = 19;
    private const int MpvRenderParamSwPointer = 20;
    private const ulong MpvRenderUpdateFrame = 1UL;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvRenderParam
    {
        public int Type;
        public IntPtr Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEvent
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public IntPtr Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnMpvCreate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvInitialize(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnMpvTerminateDestroy(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvSetOptionString(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvSetPropertyString(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvSetPropertyDouble(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, ref double data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnMpvGetPropertyString(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvGetPropertyDouble(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out double data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvGetPropertyInt64(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int format, out long data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnMpvFree(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnMpvCommand(IntPtr ctx, IntPtr[] args);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnMpvWaitEvent(IntPtr ctx, double timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnMpvWakeup(IntPtr ctx);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnRenderUpdateCallback(IntPtr cbCtx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnRenderContextCreate(out IntPtr res, IntPtr mpv, MpvRenderParam[] parameters);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnRenderContextSetUpdateCallback(IntPtr ctx, FnRenderUpdateCallback? cb, IntPtr cbCtx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate ulong FnRenderContextUpdate(IntPtr ctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnRenderContextRender(IntPtr ctx, MpvRenderParam[] parameters);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FnRenderContextFree(IntPtr ctx);

    private static readonly object LibLock = new();
    private static bool _loadAttempted;
    private static bool _libLoaded;
    private static IntPtr _libHandle;

    private static FnMpvCreate? _mpvCreate;
    private static FnMpvInitialize? _mpvInitialize;
    private static FnMpvTerminateDestroy? _mpvTerminateDestroy;
    private static FnMpvSetOptionString? _mpvSetOptionString;
    private static FnMpvSetPropertyString? _mpvSetPropertyString;
    private static FnMpvSetPropertyDouble? _mpvSetPropertyDouble;
    private static FnMpvGetPropertyString? _mpvGetPropertyString;
    private static FnMpvGetPropertyDouble? _mpvGetPropertyDouble;
    private static FnMpvGetPropertyInt64? _mpvGetPropertyInt64;
    private static FnMpvFree? _mpvFree;
    private static FnMpvCommand? _mpvCommand;
    private static FnMpvWaitEvent? _mpvWaitEvent;
    private static FnMpvWakeup? _mpvWakeup;
    private static FnRenderContextCreate? _renderCreate;
    private static FnRenderContextSetUpdateCallback? _renderSetCallback;
    private static FnRenderContextUpdate? _renderUpdate;
    private static FnRenderContextRender? _renderRender;
    private static FnRenderContextFree? _renderFree;

    public static bool IsAvailable => EnsureLoaded();

    private static bool EnsureLoaded()
    {
        if (_libLoaded) return true;
        if (!OperatingSystem.IsMacOS()) return false;
        lock (LibLock)
        {
            if (_libLoaded) return true;
            if (_loadAttempted) return false;
            _loadAttempted = true;

            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "libmpv.2.dylib"),
                "/opt/homebrew/lib/libmpv.2.dylib",
                "/usr/local/lib/libmpv.2.dylib",
                "libmpv.2.dylib"
            };

            foreach (var p in candidates)
            {
                if (NativeLibrary.TryLoad(p, out _libHandle))
                    break;
            }
            if (_libHandle == IntPtr.Zero) return false;

            _mpvCreate = GetFn<FnMpvCreate>("mpv_create");
            _mpvInitialize = GetFn<FnMpvInitialize>("mpv_initialize");
            _mpvTerminateDestroy = GetFn<FnMpvTerminateDestroy>("mpv_terminate_destroy");
            _mpvSetOptionString = GetFn<FnMpvSetOptionString>("mpv_set_option_string");
            _mpvSetPropertyString = GetFn<FnMpvSetPropertyString>("mpv_set_property_string");
            _mpvSetPropertyDouble = GetFn<FnMpvSetPropertyDouble>("mpv_set_property");
            _mpvGetPropertyString = GetFn<FnMpvGetPropertyString>("mpv_get_property_string");
            _mpvGetPropertyDouble = GetFn<FnMpvGetPropertyDouble>("mpv_get_property");
            _mpvGetPropertyInt64 = GetFn<FnMpvGetPropertyInt64>("mpv_get_property");
            _mpvFree = GetFn<FnMpvFree>("mpv_free");
            _mpvCommand = GetFn<FnMpvCommand>("mpv_command");
            _mpvWaitEvent = GetFn<FnMpvWaitEvent>("mpv_wait_event");
            _mpvWakeup = GetFn<FnMpvWakeup>("mpv_wakeup");
            _renderCreate = GetFn<FnRenderContextCreate>("mpv_render_context_create");
            _renderSetCallback = GetFn<FnRenderContextSetUpdateCallback>("mpv_render_context_set_update_callback");
            _renderUpdate = GetFn<FnRenderContextUpdate>("mpv_render_context_update");
            _renderRender = GetFn<FnRenderContextRender>("mpv_render_context_render");
            _renderFree = GetFn<FnRenderContextFree>("mpv_render_context_free");

            if (_mpvCreate == null || _mpvInitialize == null || _mpvTerminateDestroy == null ||
                _mpvSetOptionString == null || _mpvSetPropertyString == null || _mpvCommand == null ||
                _renderCreate == null || _renderSetCallback == null || _renderUpdate == null ||
                _renderRender == null || _renderFree == null)
            {
                NativeLibrary.Free(_libHandle);
                _libHandle = IntPtr.Zero;
                return false;
            }

            _libLoaded = true;
            return true;
        }
    }

    private static T? GetFn<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_libHandle, name, out var ptr)
            ? Marshal.GetDelegateForFunctionPointer<T>(ptr)
            : null;

    private readonly Image _targetImage;
    private readonly object _mpvLock = new();
    private readonly AutoResetEvent _frameSignal = new(false);
    private IntPtr _mpv;
    private IntPtr _renderCtx;
    private FnRenderUpdateCallback? _updateCb;
    private CancellationTokenSource? _cts;
    private Task? _renderTask;
    private Task? _eventTask;
    private WriteableBitmap? _bitmap;
    private int _renderInFlight;
    private int _sessionId;
    private bool _isMuted = true;
    private int _gain = 100;
    private volatile bool _disposed;

    public bool IsConnected { get; private set; }
    public bool IsIdle { get; private set; } = true;
    public bool IsCurrentFrameBlack { get; private set; }
    public double CurrentMbps { get; private set; }
    public string StatsText { get; private set; } = "libmpv 대기 중";

    public MacLibMpvEngine(Image targetImage) => _targetImage = targetImage;

    public bool Start(SlotConfig config, bool unmuted, int gainPercent)
    {
        if (_disposed || !EnsureLoaded()) return false;
        Stop();

        string url = MacMpvHelper.BuildStreamUrl(config);
        if (string.IsNullOrWhiteSpace(url)) return false;

        _isMuted = !unmuted;
        _gain = Math.Clamp(gainPercent, 0, 200);
        int session = Interlocked.Increment(ref _sessionId);

        lock (_mpvLock)
        {
            _mpv = _mpvCreate!();
            if (_mpv == IntPtr.Zero) return false;

            _mpvSetOptionString!(_mpv, "vo", "libmpv");
            _mpvSetOptionString(_mpv, "hwdec", "videotoolbox-copy");
            _mpvSetOptionString(_mpv, "keep-open", "yes");
            _mpvSetOptionString(_mpv, "idle", "yes");
            _mpvSetOptionString(_mpv, "osc", "no");
            _mpvSetOptionString(_mpv, "osd-level", "0");
            _mpvSetOptionString(_mpv, "volume-max", "200");
            _mpvSetOptionString(_mpv, "mute", _isMuted ? "yes" : "no");
            _mpvSetOptionString(_mpv, "volume", _gain.ToString(CultureInfo.InvariantCulture));
            _mpvSetOptionString(_mpv, "network-timeout", "8");

            if (config.Kind is SourceKind.Srt or SourceKind.Rtmp or SourceKind.Hls)
            {
                _mpvSetOptionString(_mpv, "profile", "low-latency");
                _mpvSetOptionString(_mpv, "demuxer-lavf-probe-info", "yes");
                _mpvSetOptionString(_mpv, "demuxer-lavf-analyzeduration", "2.0");
                _mpvSetOptionString(_mpv, "stream-buffer-size", "128k");
                _mpvSetOptionString(_mpv, "cache", config.Kind == SourceKind.Hls ? "yes" : "no");
                if (config.Kind == SourceKind.Srt)
                {
                    _mpvSetOptionString(_mpv, "demuxer-lavf-format", "mpegts");
                    _mpvSetOptionString(_mpv, "demuxer-lavf-o", "fflags=+discardcorrupt,analyzeduration=2000000,probesize=1000000");
                }
                else if (config.Kind == SourceKind.Hls)
                {
                    _mpvSetOptionString(_mpv, "stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_delay_max=3");
                }
            }

            if (_mpvInitialize!(_mpv) < 0)
            {
                CleanupMpvLocked();
                return false;
            }

            var swApiPtr = Marshal.StringToCoTaskMemUTF8("sw");
            try
            {
                var initParams = new[]
                {
                    new MpvRenderParam { Type = MpvRenderParamApiType, Data = swApiPtr },
                    new MpvRenderParam { Type = MpvRenderParamInvalid, Data = IntPtr.Zero }
                };
                if (_renderCreate!(out _renderCtx, _mpv, initParams) < 0 || _renderCtx == IntPtr.Zero)
                {
                    CleanupMpvLocked();
                    return false;
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(swApiPtr);
            }

            _updateCb = OnRenderUpdate;
            _renderSetCallback!(_renderCtx, _updateCb, IntPtr.Zero);

            CommandLocked("loadfile", url, "replace");
        }

        IsIdle = false;
        IsConnected = false;
        StatsText = $"{config.PlatformLabel} (libmpv) 연결 중...";

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _eventTask = Task.Run(() => EventLoop(ct), ct);
        _renderTask = Task.Run(() => RenderLoop(session, ct), ct);
        return true;
    }

    public void SetAudioState(bool unmuted, int gainPercent)
    {
        _isMuted = !unmuted;
        _gain = Math.Clamp(gainPercent, 0, 200);
        lock (_mpvLock)
        {
            if (_mpv == IntPtr.Zero) return;
            try
            {
                _mpvSetPropertyString!(_mpv, "mute", _isMuted ? "yes" : "no");
                double vol = _gain;
                _mpvSetPropertyDouble?.Invoke(_mpv, "volume", MpvFormatDouble, ref vol);
            }
            catch { }
        }
    }

    private void OnRenderUpdate(IntPtr _)
    {
        try { _frameSignal.Set(); } catch { }
    }

    private void EventLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            IntPtr h;
            lock (_mpvLock) { h = _mpv; }
            if (h == IntPtr.Zero || _mpvWaitEvent == null) break;
            try
            {
                var evPtr = _mpvWaitEvent(h, 0.25);
                if (evPtr == IntPtr.Zero) continue;
                var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
                if (ev.EventId == MpvEventShutdown) break;
            }
            catch { break; }
        }
    }

    private unsafe void RenderLoop(int session, CancellationToken ct)
    {
        var lastStatUtc = DateTime.UtcNow;
        var swFmtPtr = Marshal.StringToCoTaskMemUTF8("bgr0");
        try
        {
            while (!ct.IsCancellationRequested && Volatile.Read(ref _sessionId) == session)
            {
                _frameSignal.WaitOne(40);
                if (ct.IsCancellationRequested || Volatile.Read(ref _sessionId) != session) break;

                IntPtr rCtx;
                IntPtr mpv;
                lock (_mpvLock) { rCtx = _renderCtx; mpv = _mpv; }
                if (rCtx == IntPtr.Zero || mpv == IntPtr.Zero) break;

                ulong flags = _renderUpdate!(rCtx);
                if ((flags & MpvRenderUpdateFrame) != 0)
                {
                    int w = (int)(GetInt64(mpv, "video-params/w") ?? 0);
                    int h = (int)(GetInt64(mpv, "video-params/h") ?? 0);
                    if (w > 0 && h > 0)
                    {
                        // Cap software blit surface to 1280x720 for smooth 9-channel multiview on macOS
                        if (w > 1280)
                        {
                            h = Math.Max(2, (h * 1280) / w);
                            w = 1280;
                        }
                        w &= ~1;
                        h &= ~1;
                        int stride = w * 4;
                        int totalBytes = stride * h;

                        if (Interlocked.CompareExchange(ref _renderInFlight, 1, 0) == 0)
                        {
                            byte[]? buf = null;
                            try
                            {
                                buf = ArrayPool<byte>.Shared.Rent(totalBytes);
                                int[] sizeArr = { w, h };
                                nuint strideVal = (nuint)stride;

                                int rc;
                                fixed (int* pSize = sizeArr)
                                fixed (byte* pBuf = buf)
                                {
                                    var renderParams = new[]
                                    {
                                        new MpvRenderParam { Type = MpvRenderParamSwSize, Data = (IntPtr)pSize },
                                        new MpvRenderParam { Type = MpvRenderParamSwFormat, Data = swFmtPtr },
                                        new MpvRenderParam { Type = MpvRenderParamSwStride, Data = (IntPtr)(&strideVal) },
                                        new MpvRenderParam { Type = MpvRenderParamSwPointer, Data = (IntPtr)pBuf },
                                        new MpvRenderParam { Type = MpvRenderParamInvalid, Data = IntPtr.Zero }
                                    };
                                    rc = _renderRender!(rCtx, renderParams);
                                    if (rc >= 0)
                                        IsCurrentFrameBlack = SampleBgraBlack(pBuf, w, h, stride, totalBytes);
                                }

                                if (rc >= 0)
                                {
                                    var rented = buf;
                                    buf = null;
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
                                            int rowBytes = Math.Min(stride, dstStride);
                                            byte* dst = (byte*)fb.Address;
                                            fixed (byte* src = rented)
                                            {
                                                for (int y = 0; y < h; y++)
                                                    Buffer.MemoryCopy(src + y * stride, dst + y * dstStride, dstStride, rowBytes);
                                            }
                                            _targetImage.InvalidateVisual();
                                        }
                                        finally
                                        {
                                            ArrayPool<byte>.Shared.Return(rented);
                                            Interlocked.Exchange(ref _renderInFlight, 0);
                                        }
                                    });
                                }
                                else
                                {
                                    ArrayPool<byte>.Shared.Return(buf);
                                    buf = null;
                                    Interlocked.Exchange(ref _renderInFlight, 0);
                                }
                            }
                            catch
                            {
                                if (buf != null) ArrayPool<byte>.Shared.Return(buf);
                                Interlocked.Exchange(ref _renderInFlight, 0);
                            }
                        }
                    }
                }

                var now = DateTime.UtcNow;
                if ((now - lastStatUtc).TotalMilliseconds >= 1000)
                {
                    lastStatUtc = now;
                    bool idle = GetString(mpv, "idle-active") == "yes";
                    IsIdle = idle;
                    IsConnected = !idle;
                    if (!idle)
                    {
                        string codec = (GetString(mpv, "video-codec") ?? "VIDEO").Split(' ')[0].ToUpperInvariant();
                        long vw = GetInt64(mpv, "video-params/w") ?? 0;
                        long vh = GetInt64(mpv, "video-params/h") ?? 0;
                        double fps = GetDouble(mpv, "estimated-vf-fps") ?? 0;
                        double vBitrate = GetDouble(mpv, "video-bitrate") ?? 0;
                        double aBitrate = GetDouble(mpv, "audio-bitrate") ?? 0;
                        double mbps = Math.Max(0, (vBitrate + aBitrate) / 1_000_000.0);
                        long drops = GetInt64(mpv, "frame-drop-count") ?? 0;
                        CurrentMbps = mbps;
                        StatsText = $"{codec} | {vw}x{vh} | {fps:F1}fps | {mbps:F1} Mbps | Drop {drops}";
                    }
                    else
                    {
                        CurrentMbps = 0;
                    }
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(swFmtPtr);
        }
    }

    private static unsafe bool SampleBgraBlack(byte* data, int w, int h, int stride, int len)
    {
        if (data == null || w <= 0 || h <= 0) return false;
        int sum = 0, max = 0, count = 0;
        for (int r = 1; r <= 9; r++)
        {
            int y = (h * r) / 10;
            int rowOff = y * stride;
            for (int c = 1; c <= 16; c++)
            {
                int x = (w * c) / 17;
                int off = rowOff + x * 4;
                if (off + 2 >= len) continue;
                int luma = (data[off + 2] * 54 + data[off + 1] * 183 + data[off] * 19) >> 8;
                sum += luma;
                if (luma > max) max = luma;
                count++;
            }
        }
        return count > 0 && (sum / count) <= 18 && max <= 28;
    }

    private void CommandLocked(params string[] args)
    {
        if (_mpv == IntPtr.Zero || _mpvCommand == null) return;
        var ptrs = new IntPtr[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                var b = Encoding.UTF8.GetBytes(args[i] + '\0');
                ptrs[i] = Marshal.AllocHGlobal(b.Length);
                Marshal.Copy(b, 0, ptrs[i], b.Length);
            }
            ptrs[args.Length] = IntPtr.Zero;
            _mpvCommand(_mpv, ptrs);
        }
        finally
        {
            for (int i = 0; i < args.Length; i++)
                if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
        }
    }

    private static string? GetString(IntPtr mpv, string name)
    {
        if (mpv == IntPtr.Zero || _mpvGetPropertyString == null || _mpvFree == null) return null;
        var p = _mpvGetPropertyString(mpv, name);
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(p); }
        finally { _mpvFree(p); }
    }

    private static double? GetDouble(IntPtr mpv, string name) =>
        mpv != IntPtr.Zero && _mpvGetPropertyDouble != null && _mpvGetPropertyDouble(mpv, name, MpvFormatDouble, out double v) >= 0 ? v : null;

    private static long? GetInt64(IntPtr mpv, string name) =>
        mpv != IntPtr.Zero && _mpvGetPropertyInt64 != null && _mpvGetPropertyInt64(mpv, name, MpvFormatInt64, out long v) >= 0 ? v : null;

    public void Stop()
    {
        Interlocked.Increment(ref _sessionId);
        try { _cts?.Cancel(); } catch { }
        try { _frameSignal.Set(); } catch { }
        lock (_mpvLock)
        {
            if (_mpv != IntPtr.Zero)
                try { _mpvWakeup?.Invoke(_mpv); } catch { }
        }
        try { _renderTask?.Wait(400); } catch { }
        try { _eventTask?.Wait(300); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        _renderTask = null;
        _eventTask = null;

        lock (_mpvLock) { CleanupMpvLocked(); }

        IsConnected = false;
        IsIdle = true;
        IsCurrentFrameBlack = false;
        CurrentMbps = 0;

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

    private void CleanupMpvLocked()
    {
        if (_renderCtx != IntPtr.Zero)
        {
            try { _renderSetCallback?.Invoke(_renderCtx, null, IntPtr.Zero); } catch { }
            try { _renderFree?.Invoke(_renderCtx); } catch { }
            _renderCtx = IntPtr.Zero;
        }
        if (_mpv != IntPtr.Zero)
        {
            try { _mpvTerminateDestroy?.Invoke(_mpv); } catch { }
            _mpv = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _frameSignal.Dispose(); } catch { }
    }
}
