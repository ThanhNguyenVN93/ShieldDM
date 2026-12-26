using System.Collections.Concurrent;
using System.Text;

namespace ShieldDM.Services;

/// <summary>
/// Writes a dedicated, human-readable log file per running operation (download, AV scan, unpack,
/// torrent/HLS/yt-dlp job, update check...), grouped into one subfolder of Logs\ per process kind.
/// This is in addition to the per-item SecurityLogs already stored in the DB/UI — those are visible
/// only inside the app, while these are plain files on disk for quick inspection without opening it.
/// </summary>
public static class ProcessLogService
{
    private static readonly object WriteLock = new();
    private static readonly ConcurrentDictionary<string, string> ActiveLogFiles = new();

    /// <summary>
    /// Returns the log file path for (category, key), creating a new file the first time this
    /// (category, key) pair is seen. Subsequent calls with the same pair reuse the same file so a
    /// whole operation's lifetime ends up in one place.
    /// </summary>
    public static string GetOrCreateLogFile(AppPathsService paths, string category, string key, Func<string> detailFactory)
    {
        return ActiveLogFiles.GetOrAdd(category + "|" + key, _ => CreateLogFile(paths, category, detailFactory()));
    }

    /// <summary>Always starts a brand-new file, even if one already exists for this logical key.</summary>
    public static string CreateLogFile(AppPathsService paths, string category, string detail)
    {
        try
        {
            string dir = Path.Combine(paths.LogsDirectory, Sanitize(category));
            Directory.CreateDirectory(dir);

            string baseName = $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{Sanitize(detail)}";
            string path = Path.Combine(dir, baseName + ".log");
            int suffix = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(dir, $"{baseName}_{suffix}.log");
                suffix++;
            }
            return path;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static void Append(string logFilePath, string message)
    {
        if (string.IsNullOrEmpty(logFilePath)) return;
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
        lock (WriteLock)
        {
            try { File.AppendAllText(logFilePath, line); }
            catch { /* best-effort; never let logging break the operation it's logging */ }
        }
    }

    /// <summary>Drops the cached file path for (category, key) so the next call starts a fresh file.</summary>
    public static void Forget(string category, string key) => ActiveLogFiles.TryRemove(category + "|" + key, out _);

    private static string Sanitize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "unknown";
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        string result = sb.ToString().Trim('_');
        if (result.Length == 0) result = "unknown";
        return result.Length > 100 ? result[..100] : result;
    }
}
