using System.Text.RegularExpressions;

namespace ShieldDM.Services;

/// <summary>
/// Extracts unique, valid HTTP/HTTPS/Magnet URLs from arbitrary messy text or .txt files.
/// </summary>
public static partial class BatchLinkExtractor
{
    public static List<string> ExtractUrls(string? rawText)
    {
        var results = new List<string>();
        if (string.IsNullOrWhiteSpace(rawText))
            return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in UrlRegex().Matches(rawText))
        {
            string candidate = m.Value.TrimEnd('.', ',', ';', ')', ']', '>', '"', '\'');
            if (candidate.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                if (seen.Add(candidate)) results.Add(candidate);
                continue;
            }

            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                if (seen.Add(uri.AbsoluteUri))
                    results.Add(uri.AbsoluteUri);
            }
        }
        return results;
    }

    [GeneratedRegex(@"(?:https?://[^\s<>""']+|magnet:\?xt=urn:btih:[^\s<>""']+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UrlRegex();
}
