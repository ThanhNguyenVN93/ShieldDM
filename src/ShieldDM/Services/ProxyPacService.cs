using System.Net;
using System.Text.RegularExpressions;

namespace ShieldDM.Services;

/// <summary>
/// Parses Proxy Auto-Configuration (PAC) directives (PROXY, SOCKS5, SOCKS, DIRECT)
/// from a local .pac file or http/https PAC URL.
/// </summary>
public static partial class ProxyPacService
{
    public static IWebProxy? ResolveFromPacText(string pacContent)
    {
        if (string.IsNullOrWhiteSpace(pacContent))
            return null;

        // Match first PROXY / SOCKS5 / SOCKS directive in PAC script
        var match = PacDirectiveRegex().Match(pacContent);
        if (!match.Success)
            return null;

        string kind = match.Groups[1].Value.ToUpperInvariant();
        string hostPort = match.Groups[2].Value.Trim();
        if (string.IsNullOrWhiteSpace(hostPort))
            return null;

        string scheme = kind switch
        {
            "SOCKS5" => "socks5",
            "SOCKS" => "socks4",
            _ => "http"
        };
        return new WebProxy($"{scheme}://{hostPort}");
    }

    public static async Task<IWebProxy?> LoadAndResolveAsync(string pacLocation, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pacLocation))
            return null;

        try
        {
            string text;
            if (File.Exists(pacLocation))
            {
                text = await File.ReadAllTextAsync(pacLocation, ct);
            }
            else if (Uri.TryCreate(pacLocation, UriKind.Absolute, out var uri) &&
                     (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                text = await http.GetStringAsync(uri, ct);
            }
            else
            {
                return null;
            }

            return ResolveFromPacText(text);
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"\b(PROXY|SOCKS5|SOCKS)\s+([a-zA-Z0-9.\-]+:\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PacDirectiveRegex();
}
