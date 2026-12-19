using System.Text.RegularExpressions;

namespace ShieldDM.Services;

/// <summary>
/// Rewrites common web-viewer sharing URLs (GitHub blob, Dropbox, Google Drive)
/// into direct raw/download endpoints before probing.
/// </summary>
public static partial class SmartUrlRewriter
{
    public static string Rewrite(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return url;

        string host = uri.Host;

        // 1. GitHub: https://github.com/{owner}/{repo}/blob/{branch}/{path} -> raw.githubusercontent.com
        if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var m = GitHubBlobRegex().Match(uri.AbsolutePath);
            if (m.Success)
            {
                return $"https://raw.githubusercontent.com/{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}/{m.Groups[4].Value}";
            }
        }

        // 2. Dropbox: ?dl=0 -> ?dl=1 (or append dl=1)
        if (host.EndsWith("dropbox.com", StringComparison.OrdinalIgnoreCase))
        {
            string abs = uri.AbsoluteUri;
            if (abs.Contains("dl=0", StringComparison.OrdinalIgnoreCase))
                return Regex.Replace(abs, @"([?&])dl=0\b", "$1dl=1", RegexOptions.IgnoreCase);
            if (!abs.Contains("dl=1", StringComparison.OrdinalIgnoreCase))
                return abs + (string.IsNullOrEmpty(uri.Query) ? "?dl=1" : "&dl=1");
        }

        // 3. Google Drive: https://drive.google.com/file/d/{id}/view -> uc?export=download&id={id}
        if (host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase))
        {
            var m = GDriveFileRegex().Match(uri.AbsolutePath);
            if (m.Success)
            {
                return $"https://drive.google.com/uc?export=download&id={m.Groups[1].Value}";
            }
        }

        return url;
    }

    [GeneratedRegex(@"^/([^/]+)/([^/]+)/blob/([^/]+)/(.+)$", RegexOptions.Compiled)]
    private static partial Regex GitHubBlobRegex();

    [GeneratedRegex(@"^/file/d/([a-zA-Z0-9_-]+)(?:/|$)", RegexOptions.Compiled)]
    private static partial Regex GDriveFileRegex();
}
