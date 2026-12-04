using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MultiViewStudio.Engines;

/// <summary>
/// Relays an SRT stream to a local loopback UDP port using official Haivision srt-live-transmit.exe
/// while parsing exact 1Hz JSON telemetry: RTT (ms), retransmission rate (%), packet loss, and bitrate.
/// </summary>
public sealed class SrtStatsBridge : IDisposable
{
    private Process? _proc;
    private bool _disposed;

    public double RttMs { get; private set; }
    public double RetransPercent { get; private set; }
    public long PacketsLost { get; private set; }
    public long PacketsDropped { get; private set; }
    public double RecvMbps { get; private set; }
    public bool HasLiveTelemetry { get; private set; }
    public string LocalUdpUrl { get; private set; } = string.Empty;

    public static string? FindBinaryPath()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "srt-bin", "srt-live-transmit.exe"),
            Path.Combine(AppContext.BaseDirectory, "srt-live-transmit.exe"),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? "", "srt-bin", "srt-live-transmit.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public bool TryStart(string srtUrl)
    {
        Stop();
        var bin = FindBinaryPath();
        if (bin == null || string.IsNullOrWhiteSpace(srtUrl)) return false;

        int port = AllocateFreeUdpPort();
        LocalUdpUrl = $"udp://127.0.0.1:{port}?overrun_nonfatal=1&fifo_size=500000";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bin,
                WorkingDirectory = Path.GetDirectoryName(bin) ?? AppContext.BaseDirectory,
                Arguments = $"-s:1000 -pf:json -q \"{srtUrl}\" \"udp://127.0.0.1:{port}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _proc = Process.Start(psi);
            if (_proc == null) return false;

            _proc.OutputDataReceived += (_, e) => ParseStatsLine(e.Data);
            _proc.ErrorDataReceived += (_, e) => ParseStatsLine(e.Data);
            _proc.BeginOutputReadLine();
            _proc.BeginErrorReadLine();
            return true;
        }
        catch
        {
            Stop();
            return false;
        }
    }

    private void ParseStatsLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        int idx = line.IndexOf('{');
        if (idx < 0) return;

        try
        {
            using var doc = JsonDocument.Parse(line[idx..]);
            var root = doc.RootElement;

            if (root.TryGetProperty("link", out var link) && link.TryGetProperty("rtt", out var rttEl))
                RttMs = rttEl.GetDouble();

            if (root.TryGetProperty("recv", out var recv))
            {
                long pkts = recv.TryGetProperty("packets", out var p) ? p.GetInt64() : 0;
                long lost = recv.TryGetProperty("packetsLost", out var l) ? l.GetInt64() : 0;
                long retx = recv.TryGetProperty("packetsRetransmitted", out var rx) ? rx.GetInt64() : 0;
                long drop = recv.TryGetProperty("packetsDropped", out var d) ? d.GetInt64() : 0;
                double mbps = recv.TryGetProperty("mbitRate", out var m) ? m.GetDouble() : 0;

                PacketsLost = lost;
                PacketsDropped = drop;
                RecvMbps = mbps;
                RetransPercent = pkts > 0 ? Math.Clamp((retx * 100.0) / pkts, 0, 100) : 0;
                HasLiveTelemetry = true;
            }
        }
        catch { }
    }

    public string FormatStats() =>
        HasLiveTelemetry
            ? $"RTT {RttMs:F1}ms · Retx {RetransPercent:F1}% · Loss {PacketsLost}"
            : "SRT telemetry waiting";

    private static int AllocateFreeUdpPort()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }

    public void Stop()
    {
        HasLiveTelemetry = false;
        RttMs = 0;
        RetransPercent = 0;
        PacketsLost = 0;
        PacketsDropped = 0;
        RecvMbps = 0;
        try
        {
            if (_proc != null && !_proc.HasExited)
                _proc.Kill(entireProcessTree: true);
        }
        catch { }
        try { _proc?.Dispose(); } catch { }
        _proc = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
