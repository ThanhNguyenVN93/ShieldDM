using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ShieldDM.Models;

namespace ShieldDM.Services;

public sealed record UrlReputationResult(bool IsMalicious, string ThreatName, string Summary);

/// <summary>
/// Pre-download URL reputation check (0 bytes downloaded):
/// 1. URLhaus (abuse.ch) — free malware URL database
/// 2. Optional VirusTotal URL v3 API (when API key is configured)
/// Always fails open (graceful fallback) if offline or timed out.
/// </summary>
public sealed class UrlReputationService : IDisposable
{
    private readonly AppOptions _options;
    private readonly HttpClient _http;

    public UrlReputationService(AppOptions options)
    {
        _options = options;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");
    }

    public async Task<UrlReputationResult> CheckBeforeDownloadAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url) ||
            (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
             !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return new UrlReputationResult(false, "", "Pre-check skipped (non-HTTP)");
        }

        // 1. URLhaus (abuse.ch)
        try
        {
            using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("url", url)]);
            using var resp = await _http.PostAsync("https://urlhaus-api.abuse.ch/v1/url/", content, ct);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (doc.RootElement.TryGetProperty("query_status", out var qs) &&
                    string.Equals(qs.GetString(), "ok", StringComparison.OrdinalIgnoreCase))
                {
                    string threat = doc.RootElement.TryGetProperty("threat", out var th) ? th.GetString() ?? "malware_download" : "malware_download";
                    string status = doc.RootElement.TryGetProperty("url_status", out var st) ? st.GetString() ?? "" : "";
                    return new UrlReputationResult(
                        true,
                        $"URLhaus.{threat}",
                        $"URLhaus BLOCKED: Known malware distribution URL ({threat}, status={status})");
                }
            }
        }
        catch
        {
            // Fallback silently if URLhaus is unreachable/timed out
        }

        // 2. Optional VirusTotal URL v3 API
        if (_options.EnableVirusTotalHashCheck && !string.IsNullOrWhiteSpace(_options.VirusTotalApiKey))
        {
            try
            {
                string urlId = Convert.ToBase64String(Encoding.UTF8.GetBytes(url))
                    .TrimEnd('=')
                    .Replace('+', '-')
                    .Replace('/', '_');

                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.virustotal.com/api/v3/urls/{urlId}");
                req.Headers.Add("x-apikey", _options.VirusTotalApiKey.Trim());
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var resp = await _http.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("attributes", out var attrs) &&
                        attrs.TryGetProperty("last_analysis_stats", out var stats))
                    {
                        int malicious = stats.TryGetProperty("malicious", out var m) ? m.GetInt32() : 0;
                        if (malicious > 0)
                        {
                            return new UrlReputationResult(
                                true,
                                $"VirusTotal.URL ({malicious} engines)",
                                $"VirusTotal URL BLOCKED: {malicious} security vendor(s) flagged this URL");
                        }
                    }
                }
            }
            catch
            {
                // Fallback silently
            }
        }

        return new UrlReputationResult(false, "", "Pre-download URL check: Clean / Not flagged");
    }

    public void Dispose() => _http.Dispose();
}
