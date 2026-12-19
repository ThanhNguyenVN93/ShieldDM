using System.Text.RegularExpressions;

namespace ShieldDM.Services;

/// <summary>
/// Production-hardened filename sanitizer (RFC 5987, Path Traversal, Windows reserved names, Unicode RLO U+202E).
/// </summary>
public static partial class FileNameSanitizer
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] BidiControlChars =
    [
        '\u202A', '\u202B', '\u202C', '\u202D', '\u202E', // LRE, RLE, PDF, LRO, RLO
        '\u2066', '\u2067', '\u2068', '\u2069',           // LRI, RLI, FSI, PDI
        '\u200E', '\u200F'                                // LRM, RLM
    ];

    public static string Sanitize(string? rawName, string fallback = "download.bin")
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return fallback;

        // 1. Decode URL-encoded sequences safely (literal '%' like "50%off.pdf" must not throw)
        string name = rawName.Trim();
        try
        {
            name = Uri.UnescapeDataString(name);
        }
        catch (UriFormatException)
        {
            // Keep raw text if '%' is not a valid percent-encoded sequence
        }

        // 2. Strip directory components (Path Traversal protection)
        name = name.Replace('\\', '/');
        int lastSlash = name.LastIndexOf('/');
        if (lastSlash >= 0)
            name = name[(lastSlash + 1)..];

        // 3. Strip Unicode Bidi / RLO spoofing characters (e.g. U+202E)
        foreach (char bidi in BidiControlChars)
            name = name.Replace(bidi.ToString(), string.Empty);

        // 4. Remove Windows forbidden characters & control chars
        var invalidChars = Path.GetInvalidFileNameChars();
        var cleaned = new char[name.Length];
        int idx = 0;
        foreach (char c in name)
        {
            if (c < 32 || Array.IndexOf(invalidChars, c) >= 0)
                cleaned[idx++] = '_';
            else
                cleaned[idx++] = c;
        }
        name = new string(cleaned, 0, idx).Trim().TrimEnd('.');

        if (string.IsNullOrWhiteSpace(name))
            return fallback;

        // 5. Prefix Windows reserved device names (CON, NUL, PRN, AUX, COM1..)
        string baseName = Path.GetFileNameWithoutExtension(name);
        if (ReservedDeviceNames.Contains(baseName))
            name = "_" + name;

        // 6. Cap overly long filenames
        if (name.Length > 200)
        {
            string ext = Path.GetExtension(name);
            name = name[..Math.Max(1, 200 - ext.Length)] + ext;
        }

        return name;
    }

    public static string ExtractFromContentDisposition(string? headerValue, string fallbackUrl)
    {
        if (!string.IsNullOrWhiteSpace(headerValue))
        {
            // Try RFC 5987 filename*=UTF-8'<lang>'...
            var rfc5987 = Rfc5987Regex().Match(headerValue);
            if (rfc5987.Success)
                return Sanitize(rfc5987.Groups[1].Value.Trim('"'));

            // Try standard filename="..." or filename=...
            var std = StandardFilenameRegex().Match(headerValue);
            if (std.Success)
            {
                string matched = std.Groups[1].Success ? std.Groups[1].Value : std.Groups[2].Value;
                return Sanitize(matched);
            }
        }

        if (Uri.TryCreate(fallbackUrl, UriKind.Absolute, out var uri))
        {
            string seg = Path.GetFileName(uri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(seg))
                return Sanitize(seg);
        }

        return "download.bin";
    }

    [GeneratedRegex(@"filename\*\s*=\s*utf-8'[^']*'([^;\r\n]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex Rfc5987Regex();

    [GeneratedRegex(@"filename\s*=\s*(?:""([^""\r\n]+)""|([^;\r\n]+))", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex StandardFilenameRegex();
}
