namespace ShieldDM.Services;

/// <summary>
/// Parses Netscape cookies.txt files and extracts matching HTTP Cookie headers
/// for authenticated downloads (CLI --headless, HTTP engine, and yt-dlp).
/// </summary>
public static class CookieJarService
{
    public sealed record CookieEntry(
        string Domain,
        bool IncludeSubdomains,
        string Path,
        bool Secure,
        long ExpiresEpoch,
        string Name,
        string Value);

    public static List<CookieEntry> LoadFromFile(string filePath)
    {
        var entries = new List<CookieEntry>();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return entries;

        foreach (string raw in File.ReadLines(filePath))
        {
            string line = raw.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            if (line.StartsWith('#') && !line.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase))
                continue;

            if (line.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase))
                line = line["#HttpOnly_".Length..];

            string[] parts = line.Split('\t');
            if (parts.Length < 7) continue;

            string domain = parts[0].Trim();
            bool includeSubdomains = string.Equals(parts[1].Trim(), "TRUE", StringComparison.OrdinalIgnoreCase);
            string path = string.IsNullOrWhiteSpace(parts[2]) ? "/" : parts[2].Trim();
            bool secure = string.Equals(parts[3].Trim(), "TRUE", StringComparison.OrdinalIgnoreCase);
            long.TryParse(parts[4].Trim(), out long expires);
            string name = parts[5].Trim();
            string value = parts[6].Trim();

            if (!string.IsNullOrEmpty(domain) && !string.IsNullOrEmpty(name))
                entries.Add(new CookieEntry(domain, includeSubdomains, path, secure, expires, name, value));
        }
        return entries;
    }

    public static string BuildCookieHeader(IEnumerable<CookieEntry> entries, Uri targetUri, DateTimeOffset? now = null)
    {
        long nowEpoch = (now ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        string host = targetUri.Host;
        string reqPath = targetUri.AbsolutePath;
        bool isHttps = targetUri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        var pairs = new List<string>();
        foreach (var c in entries)
        {
            if (c.ExpiresEpoch > 0 && c.ExpiresEpoch < nowEpoch) continue;
            if (c.Secure && !isHttps) continue;

            string dom = c.Domain.TrimStart('.');
            bool domainMatch = host.Equals(dom, StringComparison.OrdinalIgnoreCase) ||
                               (c.IncludeSubdomains && host.EndsWith("." + dom, StringComparison.OrdinalIgnoreCase));
            if (!domainMatch) continue;

            if (!reqPath.StartsWith(c.Path, StringComparison.Ordinal)) continue;
            pairs.Add($"{c.Name}={c.Value}");
        }

        return string.Join("; ", pairs);
    }
}
