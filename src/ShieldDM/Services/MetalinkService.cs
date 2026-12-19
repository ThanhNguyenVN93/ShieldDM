using System.Xml;
using System.Xml.Linq;

namespace ShieldDM.Services;

public sealed record MetalinkPackage(string FileName, string Sha256, List<string> Urls);

/// <summary>
/// Parses Metalink v4 (.meta4) and v3 (.metalink) XML files/URLs
/// to extract filename, SHA-256 checksum, and mirror URLs.
/// </summary>
public static class MetalinkService
{
    public static bool IsMetalinkPathOrUrl(string urlOrPath) =>
        urlOrPath.EndsWith(".meta4", StringComparison.OrdinalIgnoreCase) ||
        urlOrPath.EndsWith(".metalink", StringComparison.OrdinalIgnoreCase);

    public static async Task<MetalinkPackage?> ParseAsync(string urlOrPath, CancellationToken ct = default)
    {
        string xml;
        if (File.Exists(urlOrPath))
        {
            xml = await File.ReadAllTextAsync(urlOrPath, ct);
        }
        else if (Uri.TryCreate(urlOrPath, UriKind.Absolute, out var uri) &&
                 (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");
            xml = await http.GetStringAsync(uri, ct);
        }
        else
        {
            return null;
        }

        return ParseXml(xml);
    }

    public static MetalinkPackage? ParseXml(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 2_000_000,
                MaxCharactersFromEntities = 0
            };
            using var sr = new StringReader(xml);
            using var reader = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(reader);
            var fileEl = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "file");
            if (fileEl is null) return null;

            string rawName = fileEl.Attribute("name")?.Value ?? "metalink_download.bin";
            string fileName = FileNameSanitizer.Sanitize(rawName, "metalink_download.bin");

            string sha256 = fileEl.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "hash" &&
                                     string.Equals(e.Attribute("type")?.Value, "sha-256", StringComparison.OrdinalIgnoreCase))
                ?.Value.Trim() ?? string.Empty;

            var urls = fileEl.Descendants()
                .Where(e => e.Name.LocalName == "url")
                .Select(e => e.Value.Trim())
                .Where(u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return urls.Count == 0 ? null : new MetalinkPackage(fileName, sha256, urls);
        }
        catch
        {
            return null;
        }
    }
}
