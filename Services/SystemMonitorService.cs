using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MultiViewStudio.Services;

public sealed class SystemMonitorService : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    private readonly Process _process = Process.GetCurrentProcess();
    private TimeSpan _lastCpuTime;
    private DateTime _lastCheck = DateTime.UtcNow;
    private long _lastBytesReceived;
    private ulong _lastProcReadBytes;

    public SystemMonitorService()
    {
        _lastCpuTime = _process.TotalProcessorTime;
        _lastBytesReceived = GetTotalBytesReceived();
        _lastProcReadBytes = GetProcessReadBytes();
    }

    public (double CpuPercent, double RamGb, double NetMbps) Sample()
    {
        var r = SampleDetailed(0, 0, false);
        return (r.CpuPercent, r.RamGb, r.NetMbps);
    }

    /// <summary>
    /// Samples CPU %, RAM GB, MultiView App RX Mbps (measured OMT/SRT/RTMP/HLS/WebView2 + NDI socket delta), and total PC NET RX Mbps.
    /// </summary>
    public (double CpuPercent, double RamGb, double AppMbps, double NetMbps) SampleDetailed(
        double measuredSlotNetMbps,
        double localDiskReadMbps,
        bool hasActiveNdi)
    {
        var now = DateTime.UtcNow;
        var elapsedSec = Math.Max(0.1, (now - _lastCheck).TotalSeconds);

        _process.Refresh();
        var curCpu = _process.TotalProcessorTime;
        var cpuUsedMs = (curCpu - _lastCpuTime).TotalMilliseconds;
        var cpuPct = (cpuUsedMs / (elapsedSec * 1000.0 * Environment.ProcessorCount)) * 100.0;

        var ramGb = _process.WorkingSet64 / (1024.0 * 1024.0 * 1024.0);

        var curBytes = GetTotalBytesReceived();
        var deltaBytes = Math.Max(0, curBytes - _lastBytesReceived);
        var netMbps = (deltaBytes * 8.0) / (elapsedSec * 1_000_000.0);

        var curProcRead = GetProcessReadBytes();
        double procReadMbps = curProcRead >= _lastProcReadBytes
            ? ((curProcRead - _lastProcReadBytes) * 8.0) / (elapsedSec * 1_000_000.0)
            : 0;

        double appMbps = Math.Max(0, measuredSlotNetMbps);
        if (hasActiveNdi)
        {
            // NDI SDK exposes uncompressed BGRA only; estimate NDI socket RX from process I/O minus known local disk reads & other engines
            double estNdiMbps = Math.Max(0, procReadMbps - localDiskReadMbps - measuredSlotNetMbps);
            appMbps += Math.Min(estNdiMbps, Math.Max(0, netMbps - measuredSlotNetMbps));
        }

        _lastCpuTime = curCpu;
        _lastCheck = now;
        _lastBytesReceived = curBytes;
        _lastProcReadBytes = curProcRead;

        return (Math.Clamp(cpuPct, 0, 100), ramGb, Math.Max(0, appMbps), Math.Max(0, netMbps));
    }

    private ulong GetProcessReadBytes()
    {
        try
        {
            if (GetProcessIoCounters(_process.Handle, out var io))
                return io.ReadTransferCount;
        }
        catch { }
        return _lastProcReadBytes;
    }

    private static long GetTotalBytesReceived()
    {
        long total = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus == OperationalStatus.Up &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                {
                    total += ni.GetIPStatistics().BytesReceived;
                }
            }
        }
        catch { }
        return total;
    }

    public void Dispose()
    {
        try { _process.Dispose(); } catch { }
    }
}
