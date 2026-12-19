using System.Diagnostics;
using System.Security.Cryptography;

namespace ShieldDM.Services;

/// <summary>
/// Silently bootstraps yt-dlp.exe into .shielddm\tools\ if missing on the machine
/// (with official GitHub SHA2-256SUMS verification) and runs background self-update (-U)
/// at most once per 24 hours.
/// </summary>
public sealed class YtDlpUpdaterService
{
    private const string YtDlpDownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string YtDlpShaSumsUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";
    private const string FfmpegZipUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/ffmpeg-master-latest-win64-gpl.zip";

    private readonly AppPathsService _paths;
    private readonly LogMaintenanceService _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public YtDlpUpdaterService(AppPathsService paths, LogMaintenanceService log)
    {
        _paths = paths;
        _log = log;
    }

    public string ToolsDir => Path.Combine(_paths.DataDirectory, "tools");
    public string LocalYtDlpPath => Path.Combine(ToolsDir, "yt-dlp.exe");
    public string LocalFfmpegPath => Path.Combine(ToolsDir, "ffmpeg.exe");

    public string? FindExistingYtDlpPath()
    {
        if (File.Exists(LocalYtDlpPath)) return LocalYtDlpPath;

        string wingetLink = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Links", "yt-dlp.exe");
        if (File.Exists(wingetLink)) return wingetLink;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir.Trim(), "yt-dlp.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    public async Task<string?> EnsureYtDlpAvailableAsync(CancellationToken ct = default)
    {
        string? existing = FindExistingYtDlpPath();
        if (!string.IsNullOrEmpty(existing)) return existing;

        await _gate.WaitAsync(ct);
        try
        {
            existing = FindExistingYtDlpPath();
            if (!string.IsNullOrEmpty(existing)) return existing;

            Directory.CreateDirectory(ToolsDir);
            string tmpPath = LocalYtDlpPath + ".tmp";

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");

            _log.WriteAppLog("yt-dlp.exe not found; downloading official release into .shielddm\\tools\\...");
            await using (var netStream = await http.GetStreamAsync(YtDlpDownloadUrl, ct))
            await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await netStream.CopyToAsync(fs, ct);
            }

            // Verify SHA-256 against official SHA2-256SUMS if reachable
            try
            {
                string sums = await http.GetStringAsync(YtDlpShaSumsUrl, ct);
                string? expectedHash = sums
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    .FirstOrDefault(parts => parts.Length >= 2 && parts[^1].Equals("yt-dlp.exe", StringComparison.OrdinalIgnoreCase))
                    ?[0];

                if (!string.IsNullOrWhiteSpace(expectedHash))
                {
                    await using var verifyFs = File.OpenRead(tmpPath);
                    string actual = Convert.ToHexString(await SHA256.HashDataAsync(verifyFs, ct)).ToLowerInvariant();
                    if (!string.Equals(actual, expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(tmpPath);
                        _log.WriteAppLog($"yt-dlp.exe SHA-256 mismatch! Expected {expectedHash}, got {actual}");
                        return null;
                    }
                    _log.WriteAppLog($"yt-dlp.exe SHA-256 verified ({actual[..12]}...).");
                }
            }
            catch
            {
                // Non-fatal if SHA2-256SUMS fetch fails
            }

            if (File.Exists(LocalYtDlpPath)) File.Delete(LocalYtDlpPath);
            File.Move(tmpPath, LocalYtDlpPath);
            MarkUpdatedNow();
            _log.WriteAppLog("yt-dlp.exe installed silently to .shielddm\\tools\\yt-dlp.exe.");
            return LocalYtDlpPath;
        }
        catch (Exception ex)
        {
            _log.WriteAppLog($"yt-dlp auto-bootstrap failed (fallback to Extension Media Sniffer): {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> EnsureFfmpegAvailableAsync(CancellationToken ct = default)
    {
        string? existing = HlsDownloadEngine.ResolveFfmpegPath(_paths);
        if (!string.IsNullOrEmpty(existing)) return existing;

        await _gate.WaitAsync(ct);
        try
        {
            existing = HlsDownloadEngine.ResolveFfmpegPath(_paths);
            if (!string.IsNullOrEmpty(existing)) return existing;

            Directory.CreateDirectory(ToolsDir);
            string tmpZip = Path.Combine(ToolsDir, "ffmpeg_tmp.zip");
            string tmpExe = LocalFfmpegPath + ".tmp";

            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");

            _log.WriteAppLog("ffmpeg.exe not found; downloading yt-dlp/FFmpeg-Builds into .shielddm\\tools\\...");
            await using (var netStream = await http.GetStreamAsync(FfmpegZipUrl, ct))
            await using (var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await netStream.CopyToAsync(fs, ct);
            }

            using (var archive = System.IO.Compression.ZipFile.OpenRead(tmpZip))
            {
                var entry = archive.Entries.FirstOrDefault(e =>
                    e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                {
                    _log.WriteAppLog("ffmpeg.exe not found inside downloaded FFmpeg archive.");
                    return null;
                }
                using var inStream = entry.Open();
                await using var outStream = File.Create(tmpExe);
                await inStream.CopyToAsync(outStream, ct);
            }

            try { File.Delete(tmpZip); } catch { }
            if (File.Exists(LocalFfmpegPath)) File.Delete(LocalFfmpegPath);
            File.Move(tmpExe, LocalFfmpegPath);
            _log.WriteAppLog("ffmpeg.exe installed silently to .shielddm\\tools\\ffmpeg.exe.");
            return LocalFfmpegPath;
        }
        catch (Exception ex)
        {
            _log.WriteAppLog($"ffmpeg auto-bootstrap failed: {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RunBackgroundMaintenanceAsync(CancellationToken ct = default)
    {
        string? exe = await EnsureYtDlpAvailableAsync(ct);
        if (string.IsNullOrEmpty(exe)) return;

        string stampFile = Path.Combine(ToolsDir, ".last_ytdlp_update");
        if (File.Exists(stampFile) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(stampFile)).TotalHours < 24)
            return;

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "-U",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.Start();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
            await proc.WaitForExitAsync(timeoutCts.Token);
            MarkUpdatedNow();
            _log.WriteAppLog($"Background yt-dlp -U finished (ExitCode={proc.ExitCode}).");
        }
        catch
        {
            // Non-fatal
        }
    }

    private void MarkUpdatedNow()
    {
        try
        {
            Directory.CreateDirectory(ToolsDir);
            File.WriteAllText(Path.Combine(ToolsDir, ".last_ytdlp_update"), DateTime.UtcNow.ToString("O"));
        }
        catch { }
    }
}
