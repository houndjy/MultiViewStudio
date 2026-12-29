using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MultiViewStudio.Models;
using MultiViewStudio.Services;

namespace MultiViewStudio.Engines;

/// <summary>
/// Zero-external-process Haivision libsrt 1.5.7 in-process bridge.
/// Sets SRTO_PASSPHRASE and SRTO_STREAMID directly on the native SRT socket (never exposed on any command line),
/// relays received SRT payloads to a dynamically allocated local loopback UDP port for libmpv,
/// and reads exact 1Hz telemetry (RTT ms, retransmission %, packet loss, bitrate) via srt_bstats().
/// Because no child process is spawned, crash/kill cannot leave orphan processes.
/// </summary>
public sealed class SrtStatsBridge : IDisposable
{
    private const int SRT_INVALID_SOCK = -1;
    private const int SRT_ERROR = -1;

    // Exact enum values from Haivision libsrt 1.5.7 srt.h
    private const int SRTO_RCVSYN = 2;
    private const int SRTO_RENDEZVOUS = 12;
    private const int SRTO_RCVTIMEO = 14;
    private const int SRTO_REUSEADDR = 15;
    private const int SRTO_PASSPHRASE = 26;
    private const int SRTO_PBKEYLEN = 27;
    private const int SRTO_CONNTIMEO = 36;
    private const int SRTO_RCVLATENCY = 43;
    private const int SRTO_STREAMID = 46;
    private const int SRTO_TRANSTYPE = 50;
    private const int SRTT_LIVE = 0;

    // Exact CBytePerfMon (SRT_TRACEBSTATS) layout from Haivision libsrt 1.5.7 srt.h (lines 305-410)
    [StructLayout(LayoutKind.Sequential)]
    private struct SRT_TRACEBSTATS
    {
        public long msTimeStamp;
        public long pktSentTotal;
        public long pktRecvTotal;
        public int pktSndLossTotal;
        public int pktRcvLossTotal;
        public int pktRetransTotal;
        public int pktSentACKTotal;
        public int pktRecvACKTotal;
        public int pktSentNAKTotal;
        public int pktRecvNAKTotal;
        public long usSndDurationTotal;
        public int pktSndDropTotal;
        public int pktRcvDropTotal;
        public int pktRcvUndecryptTotal;
        public ulong byteSentTotal;
        public ulong byteRecvTotal;
        public ulong byteRcvLossTotal;
        public ulong byteRetransTotal;
        public ulong byteSndDropTotal;
        public ulong byteRcvDropTotal;
        public ulong byteRcvUndecryptTotal;

        public long pktSent;
        public long pktRecv;
        public int pktSndLoss;
        public int pktRcvLoss;
        public int pktRetrans;
        public int pktRcvRetrans;
        public int pktSentACK;
        public int pktRecvACK;
        public int pktSentNAK;
        public int pktRecvNAK;
        public double mbpsSendRate;
        public double mbpsRecvRate;
        public long usSndDuration;
        public int pktReorderDistance;
        public double pktRcvAvgBelatedTime;
        public long pktRcvBelated;
        public int pktSndDrop;
        public int pktRcvDrop;
        public int pktRcvUndecrypt;
        public ulong byteSent;
        public ulong byteRecv;
        public ulong byteRcvLoss;
        public ulong byteRetrans;
        public ulong byteSndDrop;
        public ulong byteRcvDrop;
        public ulong byteRcvUndecrypt;

        public double usPktSndPeriod;
        public int pktFlowWindow;
        public int pktCongestionWindow;
        public int pktFlightSize;
        public double msRTT;
        public double mbpsBandwidth;
        public int byteAvailSndBuf;
        public int byteAvailRcvBuf;
        public double mbpsMaxBW;
        public int byteMSS;

        public int pktSndBuf;
        public int byteSndBuf;
        public int msSndBuf;
        public int msSndTsbPdDelay;

        public int pktRcvBuf;
        public int byteRcvBuf;
        public int msRcvBuf;
        public int msRcvTsbPdDelay;

        public int pktSndFilterExtraTotal;
        public int pktRcvFilterExtraTotal;
        public int pktRcvFilterSupplyTotal;
        public int pktRcvFilterLossTotal;

        public int pktSndFilterExtra;
        public int pktRcvFilterExtra;
        public int pktRcvFilterSupply;
        public int pktRcvFilterLoss;
        public int pktReorderTolerance;

        public long pktSentUniqueTotal;
        public long pktRecvUniqueTotal;
        public ulong byteSentUniqueTotal;
        public ulong byteRecvUniqueTotal;

        public long pktSentUnique;
        public long pktRecvUnique;
        public ulong byteSentUnique;
        public ulong byteRecvUnique;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtStartup();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtCleanup();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtCreateSocket();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtClose(int u);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtSetSockFlag(int u, int opt, IntPtr optval, int optlen);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtBind(int u, byte[] name, int namelen);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtListen(int u, int backlog);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtAccept(int u, byte[] addr, ref int addrlen);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtConnect(int u, byte[] name, int namelen);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtRecv(int u, byte[] buf, int len);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtBStats(int u, ref SRT_TRACEBSTATS perf, int clear);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr FnSrtGetLastErrorStr();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FnSrtGetLastError(IntPtr errnoLoc);

    private static readonly object LibLock = new();
    private static bool _libLoaded;
    private static bool _libLoadAttempted;
    private static string _libLoadFailReason = string.Empty;
    private static IntPtr _libHandle;
    private static FnSrtStartup? _srtStartup;
    private static FnSrtCleanup? _srtCleanup;
    private static FnSrtCreateSocket? _srtCreateSocket;
    private static FnSrtClose? _srtClose;
    private static FnSrtSetSockFlag? _srtSetSockFlag;
    private static FnSrtBind? _srtBind;
    private static FnSrtListen? _srtListen;
    private static FnSrtAccept? _srtAccept;
    private static FnSrtConnect? _srtConnect;
    private static FnSrtRecv? _srtRecv;
    private static FnSrtBStats? _srtBStats;
    private static FnSrtGetLastErrorStr? _srtGetLastErrorStr;
    private static FnSrtGetLastError? _srtGetLastError;

    // Collision-free loopback port registry across concurrent SRT slots
    private static readonly object PortLock = new();
    private static readonly HashSet<int> AllocatedPorts = new();

    private CancellationTokenSource? _cts;
    private Task? _worker;
    private int _srtSock = SRT_INVALID_SOCK;
    private int _listenSock = SRT_INVALID_SOCK;
    private int _allocatedPort;
    private int _sessionGen;
    private bool _disposed;

    public double RttMs { get; private set; }
    public double RetransPercent { get; private set; }
    public long PacketsLost { get; private set; }
    public long PacketsDropped { get; private set; }
    public double RecvMbps { get; private set; }
    public bool HasLiveTelemetry { get; private set; }
    public bool IsConnected { get; private set; }
    public bool IsListening { get; private set; }
    public bool IsEncrypted { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public string LocalUdpUrl { get; private set; } = string.Empty;
    public int LocalUdpPort => _allocatedPort;

    public static bool IsLibraryAvailable => EnsureLoaded();

    public static string? FindLibraryDirectory()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "srt-bin"),
            AppContext.BaseDirectory,
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "srt-bin")
        };
        return candidates.FirstOrDefault(dir => !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "libsrt.dll")));
    }

    private static bool EnsureLoaded()
    {
        if (_libLoaded) return true;
        lock (LibLock)
        {
            if (_libLoaded) return true;
            if (_libLoadAttempted) return false;
            _libLoadAttempted = true;

            try
            {
                var dir = FindLibraryDirectory();
                if (dir == null)
                {
                    _libLoadFailReason = "srt-bin\\libsrt.dll 없음";
                    return false;
                }

                // Preload sibling MSYS2 UCRT64 runtime dependencies in topological order
                foreach (var dep in new[] { "libwinpthread-1.dll", "libgcc_s_seh-1.dll", "libstdc++-6.dll", "libcrypto-4-x64.dll" })
                {
                    var depPath = Path.Combine(dir, dep);
                    if (!File.Exists(depPath))
                    {
                        _libLoadFailReason = $"{dep} 누락";
                        return false;
                    }
                    if (!NativeLibrary.TryLoad(depPath, out _))
                    {
                        _libLoadFailReason = $"{dep} 로드 실패 (Err {Marshal.GetLastPInvokeError()})";
                        return false;
                    }
                }

                if (!NativeLibrary.TryLoad(Path.Combine(dir, "libsrt.dll"), out _libHandle))
                {
                    _libLoadFailReason = $"libsrt.dll 로드 실패 (Err {Marshal.GetLastPInvokeError()})";
                    return false;
                }

                _srtStartup = GetFn<FnSrtStartup>("srt_startup");
                _srtCleanup = GetFn<FnSrtCleanup>("srt_cleanup");
                _srtCreateSocket = GetFn<FnSrtCreateSocket>("srt_create_socket");
                _srtClose = GetFn<FnSrtClose>("srt_close");
                _srtSetSockFlag = GetFn<FnSrtSetSockFlag>("srt_setsockflag");
                _srtBind = GetFn<FnSrtBind>("srt_bind");
                _srtListen = GetFn<FnSrtListen>("srt_listen");
                _srtAccept = GetFn<FnSrtAccept>("srt_accept");
                _srtConnect = GetFn<FnSrtConnect>("srt_connect");
                _srtRecv = GetFn<FnSrtRecv>("srt_recv");
                _srtBStats = GetFn<FnSrtBStats>("srt_bstats");
                _srtGetLastErrorStr = GetFn<FnSrtGetLastErrorStr>("srt_getlasterror_str");
                _srtGetLastError = GetFn<FnSrtGetLastError>("srt_getlasterror");

                if (_srtStartup == null || _srtCreateSocket == null || _srtClose == null ||
                    _srtSetSockFlag == null || _srtBind == null || _srtListen == null || _srtAccept == null ||
                    _srtConnect == null || _srtRecv == null || _srtBStats == null)
                {
                    if (_libHandle != IntPtr.Zero) { NativeLibrary.Free(_libHandle); _libHandle = IntPtr.Zero; }
                    return false;
                }

                if (_srtStartup() < 0)
                {
                    if (_libHandle != IntPtr.Zero) { NativeLibrary.Free(_libHandle); _libHandle = IntPtr.Zero; }
                    return false;
                }

                _libLoaded = true;
                return true;
            }
            catch
            {
                if (_libHandle != IntPtr.Zero) { try { NativeLibrary.Free(_libHandle); } catch { } _libHandle = IntPtr.Zero; }
                return false;
            }
        }
    }

    private static T? GetFn<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_libHandle, name, out var ptr)
            ? Marshal.GetDelegateForFunctionPointer<T>(ptr)
            : null;

    /// <summary>
    /// Starts an in-process libsrt relay from the configured SRT source to a dynamically allocated loopback UDP port.
    /// Passphrase is decrypted transiently to a byte[] only for srt_setsockflag(SRTO_PASSPHRASE) and immediately zeroed.
    /// </summary>
    public bool TryStart(SlotConfig config)
    {
        if (_disposed) return false;
        Stop();
        LastError = string.Empty;

        if (config.Kind != SourceKind.Srt || string.IsNullOrWhiteSpace(config.Url))
            return false;

        if (!EnsureLoaded())
        {
            LastError = string.IsNullOrEmpty(_libLoadFailReason) ? "libsrt.dll 로드 실패" : $"libsrt.dll 로드 실패 ({_libLoadFailReason})";
            return false;
        }

        if (!TryParseSrtConfig(config, out var parsed, out var parseErr))
        {
            LastError = parseErr;
            return false;
        }

        int port = TryAllocateUniqueUdpPort();
        if (port <= 0)
        {
            ClearParsedSecrets(ref parsed);
            LastError = "로컬 중계 UDP 포트 할당 실패";
            return false;
        }

        int gen = Interlocked.Increment(ref _sessionGen);
        _allocatedPort = port;
        LocalUdpUrl = $"udp://127.0.0.1:{port}?overrun_nonfatal=1&fifo_size=65536";
        IsEncrypted = parsed.PassphraseBytes.Length > 0;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _worker = Task.Run(() => RelayLoop(parsed, port, gen, ct), ct);
        return true;
    }

    private struct ParsedSrtParams
    {
        public string Host;
        public int Port;
        public string Mode; // caller, listener, rendezvous
        public int LatencyMs;
        public int PbKeyLen;
        public string StreamId;
        public byte[] PassphraseBytes;
    }

    private static void ClearParsedSecrets(ref ParsedSrtParams p)
    {
        if (p.PassphraseBytes != null && p.PassphraseBytes.Length > 0)
            CryptographicOperations.ZeroMemory(p.PassphraseBytes);
        p.PassphraseBytes = Array.Empty<byte>();
    }

    private static bool TryParseSrtConfig(SlotConfig config, out ParsedSrtParams result, out string error)
    {
        result = new ParsedSrtParams
        {
            Host = string.Empty,
            Port = 0,
            Mode = "caller",
            LatencyMs = config.SrtLatencyMs > 0 ? config.SrtLatencyMs : 120,
            PbKeyLen = 0,
            StreamId = config.SrtStreamId?.Trim() ?? string.Empty,
            PassphraseBytes = Array.Empty<byte>()
        };
        error = string.Empty;

        var raw = config.Url.Trim();
        if (!raw.Contains("://", StringComparison.Ordinal))
            raw = "srt://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals("srt", StringComparison.OrdinalIgnoreCase) ||
            uri.Port <= 0 || uri.Port > 65535)
        {
            error = "SRT 주소 형식 오류 (예: srt://host:10000)";
            return false;
        }

        result.Host = uri.Host;
        result.Port = uri.Port;

        // Parse query parameters without leaving secrets in exceptions
        var query = uri.Query.TrimStart('?');
        string? inlinePass = null;
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var key = Uri.UnescapeDataString(part[..eq]).Trim().ToLowerInvariant();
                var val = Uri.UnescapeDataString(part[(eq + 1)..]);
                switch (key)
                {
                    case "mode":
                        result.Mode = val.Trim().ToLowerInvariant();
                        break;
                    case "latency":
                    case "rcvlatency":
                        if (int.TryParse(val, out int lat) && lat > 0)
                            result.LatencyMs = lat > 10000 ? lat / 1000 : lat;
                        break;
                    case "pbkeylen":
                        if (int.TryParse(val, out int kl) && (kl == 16 || kl == 24 || kl == 32))
                            result.PbKeyLen = kl;
                        break;
                    case "streamid":
                        if (string.IsNullOrEmpty(result.StreamId))
                            result.StreamId = val;
                        break;
                    case "passphrase":
                        inlinePass = val;
                        break;
                }
            }
        }

        // Priority: DPAPI-protected SlotConfig.SrtPassphrase, fallback to inline URI passphrase
        if (!string.IsNullOrEmpty(config.SrtPassphrase))
        {
            if (!SecretProtector.TryUnprotectToUtf8Bytes(config.SrtPassphrase, out var decrypted, out bool decFailed) || decFailed)
            {
                ClearParsedSecrets(ref result);
                error = "SRT Passphrase 복호화 실패 — 소스 설정에서 암호를 다시 입력해 주세요";
                return false;
            }
            result.PassphraseBytes = decrypted;
        }
        else if (!string.IsNullOrEmpty(inlinePass))
        {
            result.PassphraseBytes = Encoding.UTF8.GetBytes(inlinePass);
        }

        if (result.PassphraseBytes.Length > 0 && (result.PassphraseBytes.Length < 10 || result.PassphraseBytes.Length > 79))
        {
            ClearParsedSecrets(ref result);
            error = "SRT Passphrase는 10~79자여야 합니다";
            return false;
        }

        return true;
    }

    private void RelayLoop(ParsedSrtParams p, int localUdpPort, int gen, CancellationToken ct)
    {
        UdpClient? udpOut = null;

        try
        {
            int sock = _srtCreateSocket!();
            if (sock == SRT_INVALID_SOCK)
            {
                if (Volatile.Read(ref _sessionGen) == gen)
                    LastError = $"SRT 소켓 생성 실패 ({GetSafeSrtError()})";
                return;
            }

            if (p.Mode == "listener")
                Interlocked.Exchange(ref _listenSock, sock);
            else
                Interlocked.Exchange(ref _srtSock, sock);

            SetIntOpt(sock, SRTO_TRANSTYPE, SRTT_LIVE);
            SetBoolOpt(sock, SRTO_RCVSYN, true);
            SetIntOpt(sock, SRTO_RCVLATENCY, Math.Clamp(p.LatencyMs, 20, 8000));
            SetIntOpt(sock, SRTO_CONNTIMEO, 4000);
            SetIntOpt(sock, SRTO_RCVTIMEO, 500);
            SetBoolOpt(sock, SRTO_REUSEADDR, true);

            if (p.Mode != "listener" && !string.IsNullOrEmpty(p.StreamId))
            {
                var sidBytes = Encoding.UTF8.GetBytes(p.StreamId);
                SetBytesOpt(sock, SRTO_STREAMID, sidBytes);
            }

            if (p.PassphraseBytes.Length > 0)
            {
                if (p.PbKeyLen is 16 or 24 or 32)
                    SetIntOpt(sock, SRTO_PBKEYLEN, p.PbKeyLen);

                int rcPass = SetBytesOpt(sock, SRTO_PASSPHRASE, p.PassphraseBytes);
                // Immediately scrub plaintext passphrase from memory right after passing to libsrt socket
                ClearParsedSecrets(ref p);
                if (rcPass == SRT_ERROR)
                {
                    if (Volatile.Read(ref _sessionGen) == gen)
                        LastError = $"SRT 암호화 설정 실패 ({GetSafeSrtError()})";
                    return;
                }
            }

            var ipAddr = ResolveIpv4(p.Host, p.Mode == "listener", ct);
            if (ipAddr == null || ct.IsCancellationRequested)
            {
                if (!ct.IsCancellationRequested && Volatile.Read(ref _sessionGen) == gen)
                    LastError = "SRT 호스트 주소 해석 실패";
                return;
            }
            var sockAddr = BuildSockAddrIn(ipAddr, p.Port);

            int dataSock = SRT_INVALID_SOCK;
            if (p.Mode == "listener")
            {
                if (_srtBind!(sock, sockAddr, sockAddr.Length) == SRT_ERROR ||
                    _srtListen!(sock, 1) == SRT_ERROR)
                {
                    if (Volatile.Read(ref _sessionGen) == gen)
                        LastError = $"SRT Listener 바인드 실패 ({GetSafeSrtError()})";
                    return;
                }
                IsListening = true;

                var peerAddr = new byte[16];
                while (!ct.IsCancellationRequested)
                {
                    int peerLen = peerAddr.Length;
                    dataSock = _srtAccept!(sock, peerAddr, ref peerLen);
                    if (dataSock != SRT_INVALID_SOCK) break;
                    int err = _srtGetLastError?.Invoke(IntPtr.Zero) ?? 0;
                    if (err == 6003 || err == 6002) continue; // timeout / async again
                    if (ct.IsCancellationRequested) return;
                    if (Volatile.Read(ref _sessionGen) == gen)
                        LastError = $"SRT 연결 대기 오류 ({GetSafeSrtError()})";
                    return;
                }
                if (ct.IsCancellationRequested)
                {
                    CloseSocketSafe(ref dataSock);
                    return;
                }
                Interlocked.Exchange(ref _srtSock, dataSock);
                SetIntOpt(dataSock, SRTO_RCVTIMEO, 500);
            }
            else
            {
                if (p.Mode == "rendezvous")
                {
                    SetBoolOpt(sock, SRTO_RENDEZVOUS, true);
                    var anyAddr = BuildSockAddrIn(IPAddress.Any, p.Port);
                    if (_srtBind!(sock, anyAddr, anyAddr.Length) == SRT_ERROR)
                    {
                        if (Volatile.Read(ref _sessionGen) == gen)
                            LastError = $"SRT Rendezvous 바인드 실패 ({GetSafeSrtError()})";
                        return;
                    }
                }

                if (_srtConnect!(sock, sockAddr, sockAddr.Length) == SRT_ERROR)
                {
                    if (Volatile.Read(ref _sessionGen) == gen)
                        LastError = $"SRT 연결 실패 ({GetSafeSrtError()})";
                    return;
                }
                dataSock = sock;
            }

            if (ct.IsCancellationRequested || Volatile.Read(ref _sessionGen) != gen) return;

            IsConnected = true;
            LastError = string.Empty;

            udpOut = new UdpClient();
            // Disable Windows SIO_UDP_CONNRESET so ICMP Port Unreachable while libmpv binds never kills the SRT relay
            try { udpOut.Client.IOControl(-1744830452, new byte[] { 0 }, null); } catch { }
            var localEp = new IPEndPoint(IPAddress.Loopback, localUdpPort);
            var recvBuf = new byte[4096];
            var lastStatsUtc = DateTime.UtcNow;

            while (!ct.IsCancellationRequested && Volatile.Read(ref _sessionGen) == gen)
            {
                int activeSock = Volatile.Read(ref _srtSock);
                if (activeSock == SRT_INVALID_SOCK) break;

                int n = _srtRecv!(activeSock, recvBuf, recvBuf.Length);
                if (n > 0)
                {
                    try { udpOut.Send(recvBuf, n, localEp); }
                    catch (SocketException) { /* Ignore transient loopback bind race */ }
                }
                else if (n == SRT_ERROR)
                {
                    int err = _srtGetLastError?.Invoke(IntPtr.Zero) ?? 0;
                    // 6002 = SRT_EASYNCRCV, 6003 = SRT_ETIMEOUT (expected on 500ms rcv timeout)
                    if (err != 6002 && err != 6003)
                    {
                        if (!ct.IsCancellationRequested && Volatile.Read(ref _sessionGen) == gen)
                            LastError = $"SRT 수신 종료 ({GetSafeSrtError()})";
                        break;
                    }
                }

                var now = DateTime.UtcNow;
                if ((now - lastStatsUtc).TotalMilliseconds >= 1000)
                {
                    lastStatsUtc = now;
                    var perf = default(SRT_TRACEBSTATS);
                    if (_srtBStats!(activeSock, ref perf, 1) == 0 && Volatile.Read(ref _sessionGen) == gen)
                    {
                        RttMs = double.IsFinite(perf.msRTT) ? Math.Max(0, perf.msRTT) : 0;
                        RecvMbps = double.IsFinite(perf.mbpsRecvRate) ? Math.Max(0, perf.mbpsRecvRate) : 0;
                        PacketsLost = perf.pktRcvLossTotal;
                        PacketsDropped = perf.pktRcvDropTotal;
                        RetransPercent = perf.pktRecv > 0
                            ? Math.Clamp((perf.pktRcvRetrans * 100.0) / perf.pktRecv, 0, 100)
                            : 0;
                        HasLiveTelemetry = true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested && Volatile.Read(ref _sessionGen) == gen)
                LastError = $"SRT 브리지 예외: {SecretProtector.SanitizeUrlForLogs(ex.Message)}";
        }
        finally
        {
            ClearParsedSecrets(ref p);
            try { udpOut?.Dispose(); } catch { }
            if (Volatile.Read(ref _sessionGen) == gen)
            {
                IsConnected = false;
                IsListening = false;
                CloseSocketSafe(ref _srtSock);
                CloseSocketSafe(ref _listenSock);
            }
            ReleasePortValue(localUdpPort);
        }
    }

    private static int SetBoolOpt(int sock, int opt, bool value)
    {
        IntPtr mem = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(mem, value ? (byte)1 : (byte)0);
            return _srtSetSockFlag!(sock, opt, mem, 1);
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }

    private static int SetIntOpt(int sock, int opt, int value)
    {
        IntPtr mem = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(mem, value);
            return _srtSetSockFlag!(sock, opt, mem, sizeof(int));
        }
        finally
        {
            Marshal.FreeHGlobal(mem);
        }
    }

    private static unsafe int SetBytesOpt(int sock, int opt, byte[] bytes)
    {
        if (bytes.Length == 0) return 0;
        fixed (byte* ptr = bytes)
        {
            return _srtSetSockFlag!(sock, opt, (IntPtr)ptr, bytes.Length);
        }
    }

    private static string GetSafeSrtError()
    {
        try
        {
            var ptr = _srtGetLastErrorStr?.Invoke() ?? IntPtr.Zero;
            var msg = ptr != IntPtr.Zero ? Marshal.PtrToStringUTF8(ptr) ?? "SRT error" : "SRT error";
            return SecretProtector.SanitizeUrlForLogs(msg);
        }
        catch
        {
            return "SRT error";
        }
    }

    private static IPAddress? ResolveIpv4(string host, bool isListener, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host) || host == "0.0.0.0")
            return isListener ? IPAddress.Any : IPAddress.Loopback;

        if (IPAddress.TryParse(host, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
            return parsed;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(3000);
            var addrs = Dns.GetHostAddressesAsync(host, timeoutCts.Token).GetAwaiter().GetResult();
            return addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] BuildSockAddrIn(IPAddress ipv4, int port)
    {
        // Win32 sockaddr_in (16 bytes): sin_family (AF_INET=2), sin_port (big-endian), sin_addr (4 bytes), sin_zero (8 bytes)
        var buf = new byte[16];
        buf[0] = 2; // AF_INET little-endian
        buf[1] = 0;
        buf[2] = (byte)((port >> 8) & 0xFF);
        buf[3] = (byte)(port & 0xFF);
        var ipBytes = ipv4.GetAddressBytes();
        Buffer.BlockCopy(ipBytes, 0, buf, 4, 4);
        return buf;
    }

    private static int TryAllocateUniqueUdpPort()
    {
        lock (PortLock)
        {
            for (int attempt = 0; attempt < 24; attempt++)
            {
                try
                {
                    using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                    int port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
                    if (port > 0 && AllocatedPorts.Add(port))
                        return port;
                }
                catch { }
            }
            return -1;
        }
    }

    private static void ReleasePortValue(int port)
    {
        if (port <= 0) return;
        lock (PortLock)
        {
            AllocatedPorts.Remove(port);
        }
    }

    private static void CloseSocketSafe(ref int sock)
    {
        int s = Interlocked.Exchange(ref sock, SRT_INVALID_SOCK);
        if (s != SRT_INVALID_SOCK)
        {
            try { _srtClose?.Invoke(s); } catch { }
        }
    }

    public string FormatStats()
    {
        if (!string.IsNullOrWhiteSpace(LastError) && !IsConnected)
            return LastError;

        string encTag = IsEncrypted ? "🔒 " : "";
        if (IsListening && !IsConnected)
            return $"{encTag}SRT Listener 대기 중...";
        return HasLiveTelemetry
            ? $"{encTag}RTT {RttMs:F1}ms · Retx {RetransPercent:F1}% · Loss {PacketsLost}"
            : $"{encTag}SRT 연결 중...";
    }

    public void Stop()
    {
        Interlocked.Increment(ref _sessionGen);
        HasLiveTelemetry = false;
        IsConnected = false;
        IsListening = false;
        IsEncrypted = false;
        RttMs = 0;
        RetransPercent = 0;
        PacketsLost = 0;
        PacketsDropped = 0;
        RecvMbps = 0;

        try { _cts?.Cancel(); } catch { }
        CloseSocketSafe(ref _srtSock);
        CloseSocketSafe(ref _listenSock);

        var worker = _worker;
        _worker = null;
        if (worker != null && !worker.IsCompleted)
        {
            try { worker.Wait(250); } catch { }
        }

        try { _cts?.Dispose(); } catch { }
        _cts = null;
        LocalUdpUrl = string.Empty;
        // Only release port immediately if worker already exited; otherwise worker finally releases it
        if (worker == null || worker.IsCompleted)
        {
            ReleasePortValue(_allocatedPort);
        }
        _allocatedPort = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
