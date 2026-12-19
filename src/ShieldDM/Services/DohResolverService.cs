using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace ShieldDM.Services;

/// <summary>
/// Lightweight DNS-over-HTTPS (DoH) resolver using Cloudflare 1.1.1.1 JSON API
/// with an in-memory TTL cache and automatic fallback to system DNS.
/// </summary>
public sealed class DohResolverService : IDisposable
{
    private readonly HttpClient _dohClient;
    private readonly ConcurrentDictionary<string, (IPAddress[] Addresses, DateTime ExpiresUtc)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public DohResolverService()
    {
        _dohClient = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        _dohClient.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/dns-json");
    }

    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var literal))
            return [literal];

        if (_cache.TryGetValue(host, out var entry) && entry.ExpiresUtc > DateTime.UtcNow)
            return entry.Addresses;

        try
        {
            string url = $"https://1.1.1.1/dns-query?name={Uri.EscapeDataString(host)}&type=A";
            using var resp = await _dohClient.GetAsync(url, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("Answer", out var answers) && answers.ValueKind == JsonValueKind.Array)
                {
                    var ips = new List<IPAddress>();
                    int minTtl = 300;
                    foreach (var ans in answers.EnumerateArray())
                    {
                        if (ans.TryGetProperty("type", out var t) && t.GetInt32() == 1 &&
                            ans.TryGetProperty("data", out var d) &&
                            IPAddress.TryParse(d.GetString(), out var ip))
                        {
                            ips.Add(ip);
                            if (ans.TryGetProperty("TTL", out var ttlProp) && ttlProp.TryGetInt32(out int ttlVal))
                                minTtl = Math.Clamp(ttlVal, 30, 3600);
                        }
                    }

                    if (ips.Count > 0)
                    {
                        var arr = ips.ToArray();
                        _cache[host] = (arr, DateTime.UtcNow.AddSeconds(minTtl));
                        return arr;
                    }
                }
            }
        }
        catch
        {
            // Fall through to system DNS
        }

        return await Dns.GetHostAddressesAsync(host, ct);
    }

    public async ValueTask<Stream> ConnectWithDohAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addrs = await ResolveAsync(context.DnsEndPoint.Host, ct);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addrs, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose() => _dohClient.Dispose();
}
