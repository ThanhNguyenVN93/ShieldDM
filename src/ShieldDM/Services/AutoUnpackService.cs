using System.IO.Compression;
using Avalonia.Threading;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Safely unpacks verified-clean archives (.zip) with Zip Slip and Zip Bomb protection.
/// </summary>
public sealed class AutoUnpackService
{
    private const long MaxExtractBytesHardCap = 10L * 1024 * 1024 * 1024; // 10 GB
    private readonly AppOptions _options;
    private readonly DatabaseService _db;
    private readonly AppPathsService _paths;

    public AutoUnpackService(AppOptions options, DatabaseService db, AppPathsService? paths = null)
    {
        _options = options;
        _db = db;
        _paths = paths ?? new AppPathsService();
    }

    public async Task TryUnpackIfCleanAsync(DownloadItem item, CancellationToken ct = default)
    {
        if (!_options.AutoUnpackWhenClean) return;
        if (item.AvState != AvSecurityState.Clean) return;
        if (string.IsNullOrWhiteSpace(item.SavePath) || !File.Exists(item.SavePath)) return;

        if (!item.SavePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            // Non-zip formats (.7z/.rar) require external extractor; keep original safely
            return;
        }

        await Task.Run(() =>
        {
            try
            {
                string parentDir = Path.GetDirectoryName(item.SavePath) ?? AppContext.BaseDirectory;
                string folderName = Path.GetFileNameWithoutExtension(item.SavePath);
                string extractDir = Path.Combine(parentDir, FileNameSanitizer.Sanitize(folderName, "extracted"));
                string extractDirFull = Path.GetFullPath(extractDir);
                if (!extractDirFull.EndsWith(Path.DirectorySeparatorChar))
                    extractDirFull += Path.DirectorySeparatorChar;

                using (var archive = ZipFile.OpenRead(item.SavePath))
                {
                    long totalUncompressed = 0;
                    long archiveSize = new FileInfo(item.SavePath).Length;

                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();

                        // Zip Slip check
                        string candidatePath = Path.GetFullPath(Path.Combine(extractDirFull, entry.FullName));
                        if (!candidatePath.StartsWith(extractDirFull, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException($"Zip Slip blocked: malicious entry '{entry.FullName}'");
                        }

                        totalUncompressed += entry.Length;
                        if (totalUncompressed > MaxExtractBytesHardCap ||
                            (archiveSize > 0 && totalUncompressed > Math.Max(100L * 1024 * 1024, archiveSize * 50)))
                        {
                            throw new InvalidOperationException($"Zip Bomb protection triggered (uncompressed {DownloadItem.FormatBytes(totalUncompressed)}).");
                        }
                    }

                    // Disk space check
                    var root = Path.GetPathRoot(extractDirFull);
                    if (!string.IsNullOrWhiteSpace(root))
                    {
                        var drive = new DriveInfo(root);
                        if (drive.IsReady && drive.AvailableFreeSpace < totalUncompressed)
                        {
                            throw new IOException($"Insufficient disk space for auto-unpack ({DownloadItem.FormatBytes(totalUncompressed)} needed).");
                        }
                    }

                    Directory.CreateDirectory(extractDirFull);

                    long maxAllowedActualBytes = Math.Min(
                        MaxExtractBytesHardCap,
                        archiveSize > 0 ? Math.Max(200L * 1024 * 1024, archiveSize * 50) : MaxExtractBytesHardCap);
                    long actualWrittenTotal = 0;
                    byte[] copyBuf = new byte[81920];

                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        string destPath = Path.GetFullPath(Path.Combine(extractDirFull, entry.FullName));
                        if (!destPath.StartsWith(extractDirFull, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Zip Slip blocked: {entry.FullName}");

                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            Directory.CreateDirectory(destPath);
                            continue;
                        }

                        string? entryDir = Path.GetDirectoryName(destPath);
                        if (!string.IsNullOrWhiteSpace(entryDir))
                            Directory.CreateDirectory(entryDir);

                        using var inStream = entry.Open();
                        using var outStream = File.Create(destPath);
                        int read;
                        while ((read = inStream.Read(copyBuf, 0, copyBuf.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            actualWrittenTotal += read;
                            if (actualWrittenTotal > maxAllowedActualBytes)
                                throw new InvalidOperationException("Zip Bomb protection triggered during extraction (actual stream exceeded safe limit).");
                            outStream.Write(copyBuf, 0, read);
                        }
                    }
                }

                Log(item, $"Auto-Unpack complete -> {extractDir}");

                if (_options.DeleteArchiveAfterUnpack)
                {
                    File.Delete(item.SavePath);
                    Log(item, "Deleted original archive after successful unpack.");
                }
            }
            catch (InvalidDataException)
            {
                Log(item, "Auto-Unpack skipped: archive is password-protected or corrupted.");
            }
            catch (Exception ex)
            {
                Log(item, $"Auto-Unpack stopped safely: {ex.Message}");
            }
        }, ct);
    }

    private void Log(DownloadItem item, string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (Dispatcher.UIThread.CheckAccess())
        {
            item.LatestLog = entry;
            item.SecurityLogs.Add(entry);
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                item.LatestLog = entry;
                item.SecurityLogs.Add(entry);
            });
        }
        _db.AddSecurityLog(item.Id, entry);
        ProcessLogService.Append(
            ProcessLogService.GetOrCreateLogFile(_paths, "Unpack", item.Id.ToString(),
                () => $"{item.FileName}_{item.Id:N}"),
            message);
    }
}
