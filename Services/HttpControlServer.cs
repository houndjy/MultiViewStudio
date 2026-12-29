using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using MultiViewStudio.Models;

namespace MultiViewStudio.Services;

public sealed class HttpControlServer : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _concurrency = new(16, 16);
    private int _port;
    private string _apiKey = string.Empty;

    public bool IsRunning { get; private set; }
    public int Port => _port;

    public Func<object>? OnGetStatus;
    public Action<int, bool>? OnSelectAudio; // index 0..8, multi
    public Action? OnMuteAll;
    public Action<LayoutMode>? OnSetLayout;
    public Func<string, bool>? OnLoadPreset;
    public Action? OnSyncAll;

    public bool Start(int port, string? apiKey = null)
    {
        Stop();
        _port = port;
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
        catch
        {
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _cts?.Dispose(); } catch { }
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
                if (!await _concurrency.WaitAsync(0, ct))
                {
                    try { client.Dispose(); } catch { }
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await HandleClientAsync(client, ct); }
                    finally { _concurrency.Release(); }
                }, CancellationToken.None);
            }
            catch
            {
                break;
            }
        }
    }

    private static bool ConstantTimeEquals(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided)) return false;
        var a = Encoding.UTF8.GetBytes(provided);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt))
        {
            timeoutCts.CancelAfter(2000);
            var ct = timeoutCts.Token;
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);

                var requestLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(requestLine) || requestLine.Length > 2048) return;

                // Read headers (bounded; reject browser cross-origin and cross-site requests)
                string? headerLine;
                string? providedKey = null;
                bool hasBrowserCrossSite = false;
                int headerCount = 0;
                while (!string.IsNullOrEmpty(headerLine = await reader.ReadLineAsync(ct)))
                {
                    if (++headerCount > 48 || headerLine.Length > 4096) return;
                    if (headerLine.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase))
                        hasBrowserCrossSite = true;
                    else if (headerLine.StartsWith("Sec-Fetch-Site:", StringComparison.OrdinalIgnoreCase))
                    {
                        var site = headerLine["Sec-Fetch-Site:".Length..].Trim();
                        if (!site.Equals("none", StringComparison.OrdinalIgnoreCase))
                            hasBrowserCrossSite = true;
                    }
                    else if (headerLine.StartsWith("X-Api-Key:", StringComparison.OrdinalIgnoreCase))
                        providedKey = headerLine["X-Api-Key:".Length..].Trim();
                }

                var parts = requestLine.Split(' ');
                if (parts.Length < 2) return;

                var method = parts[0].ToUpperInvariant();
                var rawTarget = parts[1];
                var qIdx = rawTarget.IndexOf('?');
                var path = (qIdx >= 0 ? rawTarget[..qIdx] : rawTarget).TrimEnd('/').ToLowerInvariant();
                var query = qIdx >= 0 ? HttpUtility.ParseQueryString(rawTarget[(qIdx + 1)..]) : null;
                if (string.IsNullOrEmpty(providedKey)) providedKey = query?["key"];

                int statusCode = 200;
                string statusText = "OK";
                object responseObj = new { ok = true };

                if (hasBrowserCrossSite)
                {
                    statusCode = 403;
                    statusText = "Forbidden";
                    responseObj = new { ok = false, error = "Cross-origin browser requests are blocked" };
                }
                else if (!string.IsNullOrEmpty(_apiKey) && !ConstantTimeEquals(providedKey, _apiKey))
                {
                    statusCode = 401;
                    statusText = "Unauthorized";
                    responseObj = new { ok = false, error = "Invalid or missing X-Api-Key" };
                }
                else if (path == "/api/status")
                {
                    responseObj = OnGetStatus?.Invoke() ?? new { ok = true };
                }
                else if (method != "POST")
                {
                    statusCode = 405;
                    statusText = "Method Not Allowed";
                    responseObj = new { ok = false, error = "Use POST for state-changing endpoints" };
                }
                else if (path == "/api/audio/mute")
                {
                    OnMuteAll?.Invoke();
                    responseObj = new { ok = true, action = "mute_all" };
                }
                else if (path.StartsWith("/api/audio/solo/"))
                {
                    if (int.TryParse(path.Split('/').Last(), out int ch) && ch >= 1 && ch <= 9)
                    {
                        OnSelectAudio?.Invoke(ch - 1, false);
                        responseObj = new { ok = true, channel = ch, mode = "solo" };
                    }
                    else
                    {
                        statusCode = 400;
                        statusText = "Bad Request";
                        responseObj = new { ok = false, error = "Channel must be 1..9" };
                    }
                }
                else if (path.StartsWith("/api/audio/toggle/"))
                {
                    if (int.TryParse(path.Split('/').Last(), out int ch) && ch >= 1 && ch <= 9)
                    {
                        OnSelectAudio?.Invoke(ch - 1, true);
                        responseObj = new { ok = true, channel = ch, mode = "multi" };
                    }
                    else
                    {
                        statusCode = 400;
                        statusText = "Bad Request";
                        responseObj = new { ok = false, error = "Channel must be 1..9" };
                    }
                }
                else if (path.StartsWith("/api/layout/"))
                {
                    var modeStr = path.Split('/').Last();
                    LayoutMode? parsed = modeStr switch
                    {
                        "2x2" => LayoutMode.Grid2x2,
                        "3x3" => LayoutMode.Grid3x3,
                        "2+5" or "2plus5" or "top2bottom5" or "2+4" or "2plus4" or "top2bottom4" => LayoutMode.Top2Bottom5,
                        _ => null
                    };
                    if (parsed is LayoutMode mode)
                    {
                        OnSetLayout?.Invoke(mode);
                        responseObj = new { ok = true, layout = mode.ToString() };
                    }
                    else
                    {
                        statusCode = 400;
                        statusText = "Bad Request";
                        responseObj = new { ok = false, error = "Layout must be 2x2, 3x3, or 2+5" };
                    }
                }
                else if (path == "/api/preset/load")
                {
                    var name = query?["name"] ?? "";
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        statusCode = 400;
                        statusText = "Bad Request";
                        responseObj = new { ok = false, error = "Missing preset name" };
                    }
                    else if (OnLoadPreset?.Invoke(name) == true)
                    {
                        responseObj = new { ok = true, preset = name };
                    }
                    else
                    {
                        statusCode = 404;
                        statusText = "Not Found";
                        responseObj = new { ok = false, error = $"Preset not found: {name}" };
                    }
                }
                else if (path == "/api/sync")
                {
                    OnSyncAll?.Invoke();
                    responseObj = new { ok = true, action = "sync_all" };
                }
                else
                {
                    statusCode = 404;
                    statusText = "Not Found";
                    responseObj = new { ok = false, error = "Unknown endpoint" };
                }

                var bodyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(responseObj));
                var header = $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                             "Content-Type: application/json; charset=utf-8\r\n" +
                             $"Content-Length: {bodyBytes.Length}\r\n" +
                             "Connection: close\r\n\r\n";
                var headerBytes = Encoding.ASCII.GetBytes(header);
                await stream.WriteAsync(headerBytes, ct);
                await stream.WriteAsync(bodyBytes, ct);
                await stream.FlushAsync(ct);
            }
            catch { }
        }
    }

    public void Dispose() => Stop();
}
