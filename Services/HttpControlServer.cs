using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;
using MultiViewStudio.Models;

namespace MultiViewStudio.Services;

public sealed class HttpControlServer : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private int _port;
    private string _apiKey = string.Empty;

    public bool IsRunning { get; private set; }
    public int Port => _port;

    public Func<object>? OnGetStatus;
    public Action<int, bool>? OnSelectAudio; // index 0..8, multi
    public Action? OnMuteAll;
    public Action<LayoutMode>? OnSetLayout;
    public Action<string>? OnLoadPreset;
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
            catch
            {
                break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 2000;
                client.SendTimeout = 2000;
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);

                var requestLine = await reader.ReadLineAsync();
                if (string.IsNullOrWhiteSpace(requestLine)) return;

                // Read headers (check optional X-Api-Key and reject browser cross-origin calls)
                string? headerLine;
                string? providedKey = null;
                bool hasBrowserOrigin = false;
                while (!string.IsNullOrEmpty(headerLine = await reader.ReadLineAsync()))
                {
                    if (headerLine.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase))
                        hasBrowserOrigin = true;
                    else if (headerLine.StartsWith("X-Api-Key:", StringComparison.OrdinalIgnoreCase))
                        providedKey = headerLine["X-Api-Key:".Length..].Trim();
                }

                var parts = requestLine.Split(' ');
                if (parts.Length < 2) return;

                var rawTarget = parts[1];
                var qIdx = rawTarget.IndexOf('?');
                var path = (qIdx >= 0 ? rawTarget[..qIdx] : rawTarget).TrimEnd('/').ToLowerInvariant();
                var query = qIdx >= 0 ? HttpUtility.ParseQueryString(rawTarget[(qIdx + 1)..]) : null;
                if (string.IsNullOrEmpty(providedKey)) providedKey = query?["key"];

                int statusCode = 200;
                string statusText = "OK";
                object responseObj = new { ok = true };

                if (hasBrowserOrigin)
                {
                    statusCode = 403;
                    statusText = "Forbidden";
                    responseObj = new { ok = false, error = "Cross-origin browser requests are blocked" };
                }
                else if (!string.IsNullOrEmpty(_apiKey) && !string.Equals(providedKey, _apiKey, StringComparison.Ordinal))
                {
                    statusCode = 401;
                    statusText = "Unauthorized";
                    responseObj = new { ok = false, error = "Invalid or missing X-Api-Key" };
                }
                else if (path == "/api/status")
                {
                    responseObj = OnGetStatus?.Invoke() ?? new { ok = true };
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
                    var mode = modeStr switch
                    {
                        "2x2" => LayoutMode.Grid2x2,
                        "3x3" => LayoutMode.Grid3x3,
                        "2+5" or "2plus5" or "top2bottom5" or "2+4" or "2plus4" or "top2bottom4" => LayoutMode.Top2Bottom5,
                        _ => LayoutMode.Grid2x2
                    };
                    OnSetLayout?.Invoke(mode);
                    responseObj = new { ok = true, layout = mode.ToString() };
                }
                else if (path == "/api/preset/load")
                {
                    var name = query?["name"] ?? "";
                    if (!string.IsNullOrWhiteSpace(name))
                        OnLoadPreset?.Invoke(name);
                    responseObj = new { ok = true, preset = name };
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
                await stream.WriteAsync(headerBytes);
                await stream.WriteAsync(bodyBytes);
                await stream.FlushAsync();
            }
            catch { }
        }
    }

    public void Dispose() => Stop();
}
