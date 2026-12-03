using System.Diagnostics;
using System.Net.NetworkInformation;

namespace MultiViewStudio.Services;

public sealed class SystemMonitorService
{
    private readonly Process _process = Process.GetCurrentProcess();
    private TimeSpan _lastCpuTime;
    private DateTime _lastCheck = DateTime.UtcNow;
    private long _lastBytesReceived;

    public SystemMonitorService()
    {
        _lastCpuTime = _process.TotalProcessorTime;
        _lastBytesReceived = GetTotalBytesReceived();
    }

    public (double CpuPercent, double RamGb, double NetMbps) Sample()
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

        _lastCpuTime = curCpu;
        _lastCheck = now;
        _lastBytesReceived = curBytes;

        return (Math.Clamp(cpuPct, 0, 100), ramGb, netMbps);
    }

    private static long GetTotalBytesReceived()
    {
        long total = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus == OperationalStatus.Up &&
                    ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                {
                    total += ni.GetIPv4Statistics().BytesReceived;
                }
            }
        }
        catch { }
        return total;
    }
}
