using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;
using libomtnet;
using MultiViewStudio.Mac.Models;

namespace MultiViewStudio.Mac.Services;

public static class MacPresetService
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: true) }
    };

    public static string DataRoot
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", "MultiViewStudio");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string SettingsPath => Path.Combine(DataRoot, "settings.json");
    private static string PresetsPath => Path.Combine(DataRoot, "presets.json");

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOpts) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public static void SaveSettings(AppSettings s)
    {
        try { File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s, JsonOpts)); } catch { }
    }

    private static readonly HashSet<string> LegacyDefaultSlotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CH 1 · YouTube", "CH 2 · Twitch", "CH 3 · SOOP",
        "CH 4 · OMT (LAN)", "CH 5 · SRT Feed", "CH 6 · RTMP Feed",
        "CH 7 · Kick", "CH 8 · X (Twitter)", "CH 8 · X",
        "CH 9 · Local Video", "빈 슬롯"
    };

    public static List<PresetProfile> LoadPresets()
    {
        try
        {
            if (File.Exists(PresetsPath))
            {
                var list = JsonSerializer.Deserialize<List<PresetProfile>>(File.ReadAllText(PresetsPath), JsonOpts);
                if (list is { Count: > 0 })
                {
                    bool migrated = false;
                    foreach (var p in list)
                    {
                        if (p.Layout == LayoutMode.Top2Bottom4) { p.Layout = LayoutMode.Top2Bottom5; migrated = true; }
                        if (p.Name == "빅2 + 스몰4 관제 (2+4)") { p.Name = "빅2 + 스몰5 관제 (2+5)"; migrated = true; }
                        p.EnsureNineSlots();
                        for (int i = 0; i < p.Slots.Count; i++)
                        {
                            if (string.IsNullOrWhiteSpace(p.Slots[i].Name) || LegacyDefaultSlotNames.Contains(p.Slots[i].Name.Trim()))
                            {
                                p.Slots[i].Name = $"CH {i + 1}";
                                migrated = true;
                            }
                        }
                    }
                    if (list.Count >= 2 &&
                        list[0].Name == "기본 멀티뷰 (3x3)" && list[0].Layout == LayoutMode.Grid3x3 &&
                        list[1].Name == "웹 플랫폼 관제 (2x2)" && list[1].Layout == LayoutMode.Grid2x2)
                    {
                        (list[0], list[1]) = (list[1], list[0]);
                        list[0].Name = "기본 멀티뷰 (2x2)";
                        list[1].Name = "멀티뷰 관제 (3x3)";
                        migrated = true;
                    }
                    if (migrated) SavePresets(list);
                    return list;
                }
            }
        }
        catch { }
        return PresetProfile.CreateDefaults();
    }

    public static void SavePresets(List<PresetProfile> presets)
    {
        try { File.WriteAllText(PresetsPath, JsonSerializer.Serialize(presets, JsonOpts)); } catch { }
    }
}

public static class MacOmtDiscoveryService
{
    public static List<string> DiscoverSources()
    {
        var results = new List<string>();
        try
        {
            var addresses = OMTDiscovery.GetInstance()?.GetAddresses();
            if (addresses != null)
                results.AddRange(addresses.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct());
        }
        catch { }
        return results;
    }
}

public sealed class MacHttpControlServer : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _apiKey = string.Empty;

    public bool IsRunning { get; private set; }
    public int Port { get; private set; }

    public Func<object>? OnGetStatus;
    public Action<int, bool>? OnSelectAudio;
    public Action? OnMuteAll;
    public Action<LayoutMode>? OnSetLayout;
    public Action<string>? OnLoadPreset;
    public Action? OnSyncAll;

    public bool Start(int port, string? apiKey = null)
    {
        Stop();
        Port = port;
        _apiKey = apiKey?.Trim() ?? string.Empty;
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            IsRunning = true;
            _cts = new CancellationTokenSource();
            _ = AcceptLoopAsync(_cts.Token);
            return true;
        }
        catch { Stop(); return false; }
    }

    public void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client), ct);
            }
            catch { break; }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
                var reqLine = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(reqLine)) return;
                bool hasOrigin = false;
                string? providedKey = null;
                string? hLine;
                while (!string.IsNullOrEmpty(hLine = await reader.ReadLineAsync()))
                {
                    if (hLine.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase)) hasOrigin = true;
                    else if (hLine.StartsWith("X-Api-Key:", StringComparison.OrdinalIgnoreCase))
                        providedKey = hLine["X-Api-Key:".Length..].Trim();
                }

                var parts = reqLine.Split(' ');
                if (parts.Length < 2) return;
                var raw = parts[1];
                var qIdx = raw.IndexOf('?');
                var path = (qIdx >= 0 ? raw[..qIdx] : raw).TrimEnd('/').ToLowerInvariant();
                var query = qIdx >= 0 ? HttpUtility.ParseQueryString(raw[(qIdx + 1)..]) : null;
                if (string.IsNullOrEmpty(providedKey)) providedKey = query?["key"];

                int code = 200;
                string reason = "OK";
                object res = new { ok = true };

                if (hasOrigin)
                {
                    code = 403; reason = "Forbidden"; res = new { ok = false, error = "Cross-origin browser requests are blocked" };
                }
                else if (!string.IsNullOrEmpty(_apiKey) && !string.Equals(providedKey, _apiKey, StringComparison.Ordinal))
                {
                    code = 401; reason = "Unauthorized"; res = new { ok = false, error = "Invalid or missing X-Api-Key" };
                }
                else if (path == "/api/status") res = OnGetStatus?.Invoke() ?? new { ok = true };
                else if (path == "/api/audio/mute") OnMuteAll?.Invoke();
                else if (path.StartsWith("/api/audio/solo/"))
                {
                    if (int.TryParse(path.Split('/').Last(), out int ch) && ch is >= 1 and <= 9)
                        OnSelectAudio?.Invoke(ch - 1, false);
                    else { code = 400; reason = "Bad Request"; res = new { ok = false, error = "Channel must be 1..9" }; }
                }
                else if (path.StartsWith("/api/audio/toggle/"))
                {
                    if (int.TryParse(path.Split('/').Last(), out int tch) && tch is >= 1 and <= 9)
                        OnSelectAudio?.Invoke(tch - 1, true);
                    else { code = 400; reason = "Bad Request"; res = new { ok = false, error = "Channel must be 1..9" }; }
                }
                else if (path.StartsWith("/api/layout/"))
                {
                    var m = path.Split('/').Last() switch
                    {
                        "2x2" => LayoutMode.Grid2x2,
                        "2+5" or "2plus5" or "top2bottom5" or "2+4" or "2plus4" or "top2bottom4" => LayoutMode.Top2Bottom5,
                        _ => LayoutMode.Grid3x3
                    };
                    OnSetLayout?.Invoke(m);
                }
                else if (path == "/api/preset/load")
                {
                    var name = query?["name"] ?? "";
                    if (!string.IsNullOrWhiteSpace(name)) OnLoadPreset?.Invoke(name);
                    res = new { ok = true, preset = name };
                }
                else if (path == "/api/sync") OnSyncAll?.Invoke();
                else { code = 404; reason = "Not Found"; res = new { ok = false, error = "Unknown endpoint" }; }

                var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(res));
                var hdr = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(hdr);
                await stream.WriteAsync(body);
            }
            catch { }
        }
    }

    public void Dispose() => Stop();
}

public sealed class MacSystemMonitorService
{
    private readonly Process _proc = Process.GetCurrentProcess();
    private TimeSpan _lastCpu;
    private DateTime _lastCheck = DateTime.UtcNow;
    private long _lastBytes;

    public MacSystemMonitorService()
    {
        _lastCpu = _proc.TotalProcessorTime;
        _lastBytes = GetBytes();
    }

    public (double Cpu, double RamGb, double NetMbps) Sample()
    {
        var now = DateTime.UtcNow;
        var sec = Math.Max(0.1, (now - _lastCheck).TotalSeconds);
        _proc.Refresh();
        var cpu = ((_proc.TotalProcessorTime - _lastCpu).TotalMilliseconds / (sec * 1000.0 * Environment.ProcessorCount)) * 100.0;
        var ram = _proc.WorkingSet64 / (1024.0 * 1024.0 * 1024.0);
        var curBytes = GetBytes();
        var mbps = (Math.Max(0, curBytes - _lastBytes) * 8.0) / (sec * 1_000_000.0);
        _lastCpu = _proc.TotalProcessorTime;
        _lastCheck = now;
        _lastBytes = curBytes;
        return (Math.Clamp(cpu, 0, 100), ram, mbps);
    }

    private static long GetBytes()
    {
        long t = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                if (ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    t += ni.GetIPv4Statistics().BytesReceived;
        }
        catch { }
        return t;
    }
}
