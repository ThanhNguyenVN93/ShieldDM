using System.Net;

namespace ShieldDM.Services;

/// <summary>
/// Parses per-host connection limits from AppOptions.ServerExceptions (e.g. "mega.nz: 4")
/// and server congestion signals (HTTP 429/503 Retry-After).
/// </summary>
public static class HostPolicyHelper
{
    public static int GetMaxConnectionsForUrl(string url, int defaultMax, string? serverExceptions)
    {
        int clampedDefault = Math.Clamp(defaultMax, 1, 16);
        if (string.IsNullOrWhiteSpace(serverExceptions) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return clampedDefault;
        }

        string host = uri.Host;
        foreach (string rawLine in serverExceptions.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.StartsWith('#')) continue;
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;

            string pattern = line[..colon].Trim().TrimStart('*', '.');
            if (string.IsNullOrWhiteSpace(pattern)) continue;
            if (!int.TryParse(line[(colon + 1)..].Trim(), out int limit)) continue;

            if (host.Equals(pattern, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + pattern, StringComparison.OrdinalIgnoreCase))
            {
                return Math.Clamp(limit, 1, clampedDefault);
            }
        }

        return clampedDefault;
    }

    public static TimeSpan? GetCongestionDelay(HttpResponseMessage resp, int retryAttempt)
    {
        if (resp.StatusCode != HttpStatusCode.TooManyRequests &&
            resp.StatusCode != HttpStatusCode.ServiceUnavailable)
        {
            return null;
        }

        if (resp.Headers.RetryAfter?.Delta is TimeSpan delta && delta > TimeSpan.Zero)
        {
            double clamped = Math.Clamp(delta.TotalSeconds, 1, 30);
            return TimeSpan.FromSeconds(clamped);
        }

        if (resp.Headers.RetryAfter?.Date is DateTimeOffset date)
        {
            double sec = Math.Clamp((date - DateTimeOffset.UtcNow).TotalSeconds, 1, 30);
            return TimeSpan.FromSeconds(sec);
        }

        return TimeSpan.FromSeconds(Math.Min(15, 2 * Math.Max(1, retryAttempt)));
    }
}
