namespace ShieldDM.Services;

/// <summary>
/// Keeps the hidden .shielddm\ directory compact via log rotation (size &amp; age caps),
/// old Temp file cleanup, and SQLite security_logs trimming.
/// </summary>
public sealed class LogMaintenanceService
{
    private readonly AppPathsService _paths;
    private readonly DatabaseService _db;
    private readonly object _logLock = new();

    public long MaxLogFileBytes { get; init; } = 2L * 1024 * 1024; // 2 MB
    public int MaxRotatedFiles { get; init; } = 5;
    public int MaxLogAgeDays { get; init; } = 14;
    public int MaxTempAgeDays { get; init; } = 7;

    public LogMaintenanceService(AppPathsService paths, DatabaseService db)
    {
        _paths = paths;
        _db = db;
    }

    public string CurrentLogPath => Path.Combine(_paths.LogsDirectory, "shielddm.log");

    public void WriteAppLog(string message)
    {
        try
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            lock (_logLock)
            {
                RotateIfNeeded();
                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
                File.AppendAllText(CurrentLogPath, line);
            }
        }
        catch
        {
            // Non-fatal
        }
    }

    public void RotateIfNeeded()
    {
        if (!File.Exists(CurrentLogPath)) return;
        var info = new FileInfo(CurrentLogPath);
        if (info.Length < MaxLogFileBytes) return;

        string oldest = $"{CurrentLogPath}.{MaxRotatedFiles}";
        if (File.Exists(oldest)) File.Delete(oldest);

        for (int i = MaxRotatedFiles - 1; i >= 1; i--)
        {
            string src = $"{CurrentLogPath}.{i}";
            string dst = $"{CurrentLogPath}.{i + 1}";
            if (File.Exists(src))
                File.Move(src, dst, overwrite: true);
        }

        File.Move(CurrentLogPath, $"{CurrentLogPath}.1", overwrite: true);
    }

    public (int DeletedLogs, int DeletedTempFiles, int TrimmedDbRows) RunStartupMaintenance()
    {
        int deletedLogs = 0;
        int deletedTemp = 0;
        int trimmedRows = 0;

        try
        {
            RotateIfNeeded();

            var logCutoff = DateTime.UtcNow.AddDays(-MaxLogAgeDays);
            if (Directory.Exists(_paths.LogsDirectory))
            {
                foreach (var file in Directory.GetFiles(_paths.LogsDirectory))
                {
                    if (string.Equals(file, CurrentLogPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (File.GetLastWriteTimeUtc(file) < logCutoff)
                    {
                        File.Delete(file);
                        deletedLogs++;
                    }
                }
            }

            var tempCutoff = DateTime.UtcNow.AddDays(-MaxTempAgeDays);
            if (Directory.Exists(_paths.TempDirectory))
            {
                foreach (var file in Directory.GetFiles(_paths.TempDirectory))
                {
                    if (File.GetLastWriteTimeUtc(file) < tempCutoff)
                    {
                        File.Delete(file);
                        deletedTemp++;
                    }
                }
            }

            trimmedRows = _db.TrimOldSecurityLogs();
            WriteAppLog($"Startup maintenance: rotated/cleaned {deletedLogs} old log(s), {deletedTemp} temp file(s), {trimmedRows} DB log row(s).");
        }
        catch
        {
            // Non-fatal
        }

        return (deletedLogs, deletedTemp, trimmedRows);
    }
}
