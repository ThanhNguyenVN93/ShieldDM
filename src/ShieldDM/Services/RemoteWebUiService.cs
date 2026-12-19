using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Lightweight LAN/Mobile Remote WebUI & JSON-RPC server over TcpListener.
/// Requires no admin URLACL, auto-falls back to the next available port,
/// and protects all endpoints with a per-install Bearer/Query token.
/// </summary>
public sealed class RemoteWebUiService : IDisposable
{
    private readonly AppOptions _options;
    private readonly Func<IReadOnlyList<DownloadItem>> _getDownloads;
    private readonly Action<string> _onAddUrl;
    private readonly Action _onStartQueue;
    private readonly Action _onPauseAll;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public int BoundPort { get; private set; }
    public string Token { get; private set; } = string.Empty;

    public RemoteWebUiService(
        AppOptions options,
        Func<IReadOnlyList<DownloadItem>> getDownloads,
        Action<string> onAddUrl,
        Action onStartQueue,
        Action onPauseAll)
    {
        _options = options;
        _getDownloads = getDownloads;
        _onAddUrl = onAddUrl;
        _onStartQueue = onStartQueue;
        _onPauseAll = onPauseAll;
    }

    public bool Start()
    {
        if (!_options.EnableRemoteWebUi) return false;

        if (string.IsNullOrWhiteSpace(_options.RemoteWebUiToken))
        {
            _options.RemoteWebUiToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }
        Token = _options.RemoteWebUiToken;

        int basePort = Math.Clamp(_options.RemoteWebUiPort, 1024, 65500);
        for (int p = basePort; p < basePort + 10; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Any, p);
                l.Start();
                _listener = l;
                BoundPort = p;
                break;
            }
            catch
            {
                // Port in use -> try next
            }
        }

        if (_listener is null) return false;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(ct), ct);
        return true;
    }

    public string GetAccessUrl()
    {
        string ip = GetLocalLanIp() ?? "127.0.0.1";
        return $"http://{ip}:{BoundPort}/?token={Token}";
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct);
            }
        }
    }

    private static bool FixedTimeTokenEquals(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided) || string.IsNullOrEmpty(expected))
            return false;
        byte[] a = Encoding.UTF8.GetBytes(provided);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static bool IsAllowedRemoteUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 4096) return false;
        if (url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        try
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            await using var stream = client.GetStream();

            byte[] buf = new byte[16384];
            int read = await stream.ReadAsync(buf, ct);
            if (read <= 0) return;

            string raw = Encoding.UTF8.GetString(buf, 0, read);
            int headerEnd = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            string head = headerEnd >= 0 ? raw[..headerEnd] : raw;
            string body = headerEnd >= 0 ? raw[(headerEnd + 4)..] : string.Empty;

            var lines = head.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;

            var parts = lines[0].Split(' ');
            if (parts.Length < 2) return;

            string method = parts[0].ToUpperInvariant();
            string target = parts[1];
            string path = target.Split('?')[0];
            string query = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : string.Empty;

            string? authHeader = lines
                .FirstOrDefault(l => l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))?
                .Split(':', 2)[1].Trim();
            string? queryToken = ExtractQueryParam(query, "token");

            bool bearerValid = authHeader is not null &&
                               authHeader.StartsWith("Bearer ", StringComparison.Ordinal) &&
                               FixedTimeTokenEquals(authHeader[7..], Token);

            if (!FixedTimeTokenEquals(queryToken, Token) && !bearerValid)
            {
                await WriteResponseAsync(stream, 401, "application/json", "{\"ok\":false,\"error\":\"Invalid or missing token\"}", ct);
                return;
            }

            if (method == "GET" && path == "/")
            {
                await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", BuildWebUiHtml(Token), ct);
                return;
            }

            if (method == "GET" && path == "/api/status")
            {
                var snapshot = await Dispatcher.UIThread.InvokeAsync(() =>
                    _getDownloads().Take(30).Select(d => new
                    {
                        fileName = d.FileName,
                        size = d.SizeDisplay,
                        progress = Math.Round(d.ProgressPercent, 1),
                        status = d.StatusDisplay,
                        speed = d.TransferRateDisplay,
                        speedHistory = d.SpeedHistory.ToArray(),
                        av = d.AvStatusDisplay,
                        isBlocked = d.IsBlocked
                    }).ToList());

                await WriteResponseAsync(stream, 200, "application/json", JsonSerializer.Serialize(new { ok = true, items = snapshot }), ct);
                return;
            }

            if (method == "POST" && path == "/api/add")
            {
                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                }
                catch (JsonException)
                {
                    await WriteResponseAsync(stream, 400, "application/json", "{\"ok\":false,\"error\":\"Invalid JSON\"}", ct);
                    return;
                }

                using (doc)
                {
                    string? url = doc.RootElement.TryGetProperty("url", out var u) ? u.GetString()?.Trim() : null;
                    if (string.IsNullOrWhiteSpace(url) || !IsAllowedRemoteUrl(url))
                    {
                        await WriteResponseAsync(stream, 400, "application/json", "{\"ok\":false,\"error\":\"Invalid or unsupported URL scheme\"}", ct);
                        return;
                    }

                    Dispatcher.UIThread.Post(() => _onAddUrl(url));
                }
                await WriteResponseAsync(stream, 200, "application/json", "{\"ok\":true}", ct);
                return;
            }

            if (method == "POST" && path == "/api/queue/start")
            {
                Dispatcher.UIThread.Post(_onStartQueue);
                await WriteResponseAsync(stream, 200, "application/json", "{\"ok\":true}", ct);
                return;
            }

            if (method == "POST" && path == "/api/queue/stop")
            {
                Dispatcher.UIThread.Post(_onPauseAll);
                await WriteResponseAsync(stream, 200, "application/json", "{\"ok\":true}", ct);
                return;
            }

            await WriteResponseAsync(stream, 404, "application/json", "{\"ok\":false,\"error\":\"Not found\"}", ct);
        }
        catch
        {
            // Ignore malformed client disconnects / socket timeouts
        }
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int code, string contentType, string content, CancellationToken ct)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(content);
        string statusText = code switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", _ => "Not Found" };
        string headers = $"HTTP/1.1 {code} {statusText}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);

        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static string? ExtractQueryParam(string query, string key)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && string.Equals(kv[0], key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(kv[1]);
        }
        return null;
    }

    private static string? GetLocalLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return null;
    }

    private static string BuildWebUiHtml(string token) => $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8"/>
<meta name="viewport" content="width=device-width, initial-scale=1"/>
<title>ShieldDM Remote</title>
<style>
  body{margin:0;padding:16px;font-family:system-ui,-apple-system,sans-serif;background:#0b1120;color:#f1f5f9}
  .card{background:#111827;border:1px solid #334155;border-radius:10px;padding:14px;margin-bottom:14px}
  h2{margin:0 0 10px 0;font-size:18px;color:#38bdf8}
  input{width:100%;box-sizing:border-box;padding:10px;border-radius:6px;border:1px solid #334155;background:#1e293b;color:#fff;font-size:14px;margin-bottom:10px}
  .row{display:flex;gap:8px;flex-wrap:wrap}
  button{padding:10px 14px;border:none;border-radius:6px;font-weight:600;cursor:pointer;font-size:13px}
  .primary{background:#2563eb;color:#fff;flex:1}
  .secondary{background:#1e293b;color:#cbd5e1;border:1px solid #334155}
  .item{padding:10px;border-bottom:1px solid #1e293b;display:flex;justify-content:space-between;gap:8px;font-size:13px}
  .meta{color:#94a3b8;font-size:11px;margin-top:3px}
</style>
</head>
<body>
  <div class="card">
    <h2>🛡 ShieldDM Remote</h2>
    <input id="url" placeholder="Paste HTTP, YouTube, or Magnet link..." />
    <div class="row">
      <button class="primary" onclick="sendUrl()">Send to PC</button>
      <button class="secondary" onclick="cmd('start')">Start Queue</button>
      <button class="secondary" onclick="cmd('stop')">Pause All</button>
    </div>
    <div id="msg" style="margin-top:8px;font-size:12px;color:#34d399"></div>
  </div>
  <div class="card">
    <div style="font-weight:600;margin-bottom:6px">Active &amp; Recent Downloads</div>
    <div id="list">Loading...</div>
  </div>
<script>
const tok = {{JsonSerializer.Serialize(token)}};
if (window.location.search.includes('token=')) {
  try { history.replaceState(null, '', '/'); } catch {}
}
const authHeaders = { 'Authorization': 'Bearer ' + tok };
function escHtml(s){
  return String(s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
}
async function sendUrl(){
  const u = document.getElementById('url').value.trim();
  if(!u) return;
  const r = await fetch('/api/add',{method:'POST',headers:{...authHeaders,'Content-Type':'application/json'},body:JSON.stringify({url:u})});
  const d = await r.json();
  document.getElementById('msg').textContent = d.ok ? '✓ Sent to ShieldDM!' : ('Error: '+d.error);
  if(d.ok) document.getElementById('url').value = '';
  load();
}
async function cmd(c){
  await fetch('/api/queue/'+c,{method:'POST',headers:authHeaders});
  load();
}
function sparkSvg(hist){
  if(!Array.isArray(hist) || hist.length < 2) return '';
  const w=80, h=20, max=Math.max(1024, ...hist);
  const pts = hist.map((v,idx) => `${(idx*(w/(hist.length-1))).toFixed(1)},${(h - Math.min(1,v/max)*(h-3) - 1.5).toFixed(1)}`).join(' ');
  return `<svg width="${w}" height="${h}" style="vertical-align:middle;margin-right:6px"><polyline fill="none" stroke="#38bdf8" stroke-width="1.5" points="${pts}"/></svg>`;
}
async function load(){
  const r = await fetch('/api/status',{headers:authHeaders});
  const d = await r.json();
  const el = document.getElementById('list');
  if(!d.ok || !d.items.length){ el.textContent = 'No downloads yet.'; return; }
  el.innerHTML = d.items.map(i => `<div class="item"><div style="overflow:hidden"><div style="white-space:nowrap;overflow:hidden;text-overflow:ellipsis">${escHtml(i.fileName)}</div><div class="meta">${sparkSvg(i.speedHistory)}${escHtml(i.size)} • ${escHtml(i.status)} • ${escHtml(i.speed)}</div></div><div style="white-space:nowrap">${escHtml(i.av)}</div></div>`).join('');
}
load(); setInterval(load, 2000);
</script>
</body>
</html>
""";

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        try { _listener?.Stop(); } catch { }
    }
}
