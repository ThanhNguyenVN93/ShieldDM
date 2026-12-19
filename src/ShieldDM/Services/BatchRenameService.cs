using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Applies configurable filename templates ({date}, {domain}, {name}, {ext})
/// while preserving FileNameSanitizer security guarantees.
/// </summary>
public static class BatchRenameService
{
    public static string ApplyTemplate(string originalFileName, string url, AppOptions options)
    {
        if (!options.EnableBatchRename || string.IsNullOrWhiteSpace(options.BatchRenameTemplate))
            return originalFileName;

        string name = Path.GetFileNameWithoutExtension(originalFileName);
        string ext = Path.GetExtension(originalFileName).TrimStart('.');
        string date = DateTime.Now.ToString("yyyy-MM-dd");
        string domain = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? uri.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase)
            : "local";

        string formatted = options.BatchRenameTemplate
            .Replace("{date}", date, StringComparison.OrdinalIgnoreCase)
            .Replace("{domain}", domain, StringComparison.OrdinalIgnoreCase)
            .Replace("{name}", name, StringComparison.OrdinalIgnoreCase)
            .Replace("{ext}", ext, StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(ext) && formatted.EndsWith('.'))
            formatted = formatted.TrimEnd('.');

        return FileNameSanitizer.Sanitize(formatted, originalFileName);
    }
}
