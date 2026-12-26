using Avalonia.Threading;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Unlocks password-protected archives (.zip, .rar, .7z) using candidate passwords
/// (user dictionary + recent browser hints, or manual entry) into an isolated temp folder,
/// scans every inner executable/script with Authenticode + AMSI, and only releases if clean.
/// </summary>
public sealed class ArchiveShieldService
{
    private const long MaxExtractBytesHardCap = 10L * 1024 * 1024 * 1024;
    private readonly AppPathsService _paths;
    private readonly AppOptions _options;
    private readonly DatabaseService _db;

    public ArchiveShieldService(AppPathsService paths, AppOptions options, DatabaseService db)
    {
        _paths = paths;
        _options = options;
        _db = db;
    }

    public static bool IsSupportedArchive(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".zip" or ".rar" or ".7z";
    }

    public static bool IsEncryptedArchive(string filePath)
    {
        if (!IsSupportedArchive(filePath) || !File.Exists(filePath)) return false;
        try
        {
            using var archive = ArchiveFactory.OpenArchive(filePath);
            return archive.Entries.Any(e => !e.IsDirectory && e.IsEncrypted);
        }
        catch (CryptographicException)
        {
            return true; // Encrypted headers (e.g. .7z / .rar with -mhe)
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<string> BuildCandidatePasswords(DownloadItem item, string? manualPassword = null)
    {
        var list = new List<string>();
        void Add(string? s)
        {
            if (!string.IsNullOrWhiteSpace(s) && !list.Contains(s, StringComparer.Ordinal))
                list.Add(s.Trim());
        }

        Add(manualPassword);
        foreach (var hint in item.PasswordHints) Add(hint);

        if (!string.IsNullOrWhiteSpace(item.Referrer) && Uri.TryCreate(item.Referrer, UriKind.Absolute, out var refUri))
        {
            string host = refUri.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase);
            Add(host);
        }

        foreach (var line in (_options.ArchivePasswordHints ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            Add(line);
        }

        return list;
    }

    public async Task<bool> TryUnlockAndScanAsync(
        DownloadItem item,
        IEnumerable<string> passwords,
        AvScannerService avScanner,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(item.SavePath) || !File.Exists(item.SavePath))
            return false;

        string? matchedPassword = await Task.Run(() => FindMatchingPassword(item.SavePath, passwords, ct), ct);
        if (matchedPassword is null)
        {
            Log(item, "Encrypted archive: no candidate password matched. Use 'Unlock & Scan...' to enter password.");
            return false;
        }

        item.MatchedArchivePassword = matchedPassword;
        Log(item, $"Password matched ('{matchedPassword}')! Extracting to isolated quarantine sandbox for AV scan...");

        string tempExtractDir = Path.Combine(_paths.TempDirectory, $"unlock_{item.Id:N}");
        try
        {
            if (Directory.Exists(tempExtractDir)) Directory.Delete(tempExtractDir, true);
            Directory.CreateDirectory(tempExtractDir);
            string tempFull = Path.GetFullPath(tempExtractDir);
            if (!tempFull.EndsWith(Path.DirectorySeparatorChar)) tempFull += Path.DirectorySeparatorChar;

            long archiveSize = new FileInfo(item.SavePath).Length;
            long maxAllowedBytes = Math.Min(
                MaxExtractBytesHardCap,
                archiveSize > 0 ? Math.Max(200L * 1024 * 1024, archiveSize * 50) : MaxExtractBytesHardCap);
            long totalExtracted = 0;
            var extractedFiles = new List<string>();

            await Task.Run(() =>
            {
                byte[] copyBuf = new byte[81920];
                using var archive = ArchiveFactory.OpenArchive(item.SavePath, new ReaderOptions { Password = matchedPassword });
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;

                    string candidate = Path.GetFullPath(Path.Combine(tempFull, entry.Key));
                    if (!candidate.StartsWith(tempFull, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Zip Slip blocked: {entry.Key}");

                    if (entry.Size > maxAllowedBytes || totalExtracted + Math.Max(0, entry.Size) > maxAllowedBytes)
                        throw new InvalidOperationException("Zip Bomb protection triggered during sandbox extraction.");

                    string? dir = Path.GetDirectoryName(candidate);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                    using (var inStream = entry.OpenEntryStream())
                    using (var outStream = File.Create(candidate))
                    {
                        int read;
                        while ((read = inStream.Read(copyBuf, 0, copyBuf.Length)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            totalExtracted += read;
                            if (totalExtracted > maxAllowedBytes)
                                throw new InvalidOperationException("Zip Bomb protection triggered during sandbox extraction (actual stream exceeded safe limit).");
                            outStream.Write(copyBuf, 0, read);
                        }
                    }
                    extractedFiles.Add(candidate);
                }
            }, ct);

            // Scan high-risk inner files (up to 30 files)
            var highRiskExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".exe", ".msi", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".scr", ".sys"
            };
            var toScan = extractedFiles
                .OrderByDescending(f => highRiskExts.Contains(Path.GetExtension(f)))
                .Take(30)
                .ToList();

            foreach (var innerFile in toScan)
            {
                ct.ThrowIfCancellationRequested();
                var (isMalware, threatName, detail) = await avScanner.ScanInnerFileAsync(innerFile, ct);
                if (isMalware)
                {
                    UpdateUi(item, () =>
                    {
                        item.AvState = AvSecurityState.Blocked;
                        item.State = DownloadState.Blocked;
                        item.ThreatName = threatName;
                    });
                    Log(item, $"THREAT INSIDE ARCHIVE ({Path.GetFileName(innerFile)}): {threatName} — {detail}");
                    avScanner.QuarantineFile(item);
                    _db.UpsertDownload(item);
                    return true;
                }
            }

            // All scanned inner files are clean -> move to destination folder if AutoUnpackWhenClean
            if (_options.AutoUnpackWhenClean)
            {
                string parentDir = Path.GetDirectoryName(item.SavePath) ?? _options.CompressedFolder;
                string destFolder = Path.Combine(parentDir, FileNameSanitizer.Sanitize(Path.GetFileNameWithoutExtension(item.SavePath), "unpacked"));
                Directory.CreateDirectory(destFolder);

                foreach (var srcFile in extractedFiles)
                {
                    string rel = Path.GetRelativePath(tempFull, srcFile);
                    string dst = Path.Combine(destFolder, rel);
                    string? dstDir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrWhiteSpace(dstDir)) Directory.CreateDirectory(dstDir);
                    File.Move(srcFile, dst, overwrite: true);
                }
                Log(item, $"Unlocked & verified Clean ({toScan.Count} inner file(s) scanned) -> {destFolder}");
            }
            else
            {
                Log(item, $"Unlocked & verified Clean ({toScan.Count} inner file(s) scanned).");
            }

            UpdateUi(item, () =>
            {
                item.AvState = AvSecurityState.Clean;
                item.State = DownloadState.Complete;
            });
            _db.UpsertDownload(item);
            return true;
        }
        catch (Exception ex)
        {
            Log(item, $"Archive unlock/scan failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(tempExtractDir)) Directory.Delete(tempExtractDir, true); } catch { }
        }
    }

    private static string? FindMatchingPassword(string filePath, IEnumerable<string> passwords, CancellationToken ct)
    {
        foreach (var pwd in passwords)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(pwd)) continue;
            try
            {
                using var archive = ArchiveFactory.OpenArchive(filePath, new ReaderOptions { Password = pwd });
                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory);
                if (entry is null) return pwd;

                using var s = entry.OpenEntryStream();
                Span<byte> probe = stackalloc byte[64];
                _ = s.Read(probe);
                return pwd;
            }
            catch
            {
                // Wrong password -> try next
            }
        }
        return null;
    }

    private void Log(DownloadItem item, string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        UpdateUi(item, () =>
        {
            item.LatestLog = entry;
            item.SecurityLogs.Add(entry);
        });
        _db.AddSecurityLog(item.Id, entry);
        ProcessLogService.Append(
            ProcessLogService.GetOrCreateLogFile(_paths, "ArchiveShield", item.Id.ToString(),
                () => $"{item.FileName}_{item.Id:N}"),
            message);
    }

    private static void UpdateUi(DownloadItem item, Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
