using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace ShieldDM.Services;

/// <summary>
/// Checks GitHub Releases for newer ShieldDM versions (API with HTML-redirect fallback),
/// strictly verifies downloaded Portable ZIP against CHECKSUMS.sha256.txt,
/// and stages atomic self-replacement with rollback backup on exit.
/// </summary>
public sealed class AppUpdaterService
{
    public sealed record UpdateCheckResult(bool UpdateAvailable, string LatestVersion, string DownloadUrl, string? ChecksumsUrl, string? ReleaseNotes);

    private readonly string _repoSlug;
    private readonly HttpClient _http;
    private readonly AppPathsService _paths;
    private string? _logPath;

    public AppUpdaterService(string repoSlug = "ThanhNguyenVN93/ShieldDM", AppPathsService? paths = null)
    {
        _repoSlug = repoSlug;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM-Updater/1.0");
        _paths = paths ?? new AppPathsService();
    }

    /// <summary>
    /// One log file per AppUpdaterService instance (i.e. per check/update run, whether triggered
    /// by the background startup check or by clicking "Check for Updates" in About), created lazily
    /// on first use so a check that finds nothing new doesn't leave an empty file behind either.
    /// </summary>
    private void Log(string message)
    {
        _logPath ??= ProcessLogService.CreateLogFile(_paths, "Updater",
            $"v{CurrentVersion.ToString(3)}_check");
        ProcessLogService.Append(_logPath, message);
    }

    public string ReleasesPageUrl => $"https://github.com/{_repoSlug}/releases/latest";

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);

    public static bool IsNewerVersion(string remoteTag, Version current)
    {
        string clean = remoteTag.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash > 0) clean = clean[..dash];
        return Version.TryParse(clean, out var remote) && remote > current;
    }

    public static string? ExtractSha256ForFile(string checksumsTxt, string fileName)
    {
        foreach (string raw in checksumsTxt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^1].Equals(fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0].Trim();
        }
        return null;
    }

    public static string? ParseTagFromReleasesRedirectUrl(string? finalUrl)
    {
        if (string.IsNullOrWhiteSpace(finalUrl)) return null;
        const string marker = "/releases/tag/";
        int idx = finalUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        string tag = finalUrl[(idx + marker.Length)..].TrimEnd('/');
        int q = tag.IndexOfAny(['?', '#']);
        if (q >= 0) tag = tag[..q];
        return string.IsNullOrWhiteSpace(tag) ? null : tag;
    }

    public async Task<UpdateCheckResult?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        Log($"Check started. Current version: v{CurrentVersion.ToString(3)}. Repo: {_repoSlug}.");
        // Primary: GitHub Releases REST API
        try
        {
            string apiUrl = $"https://api.github.com/repos/{_repoSlug}/releases/latest";
            Log($"GET {apiUrl}");
            using var resp = await _http.GetAsync(apiUrl, ct);
            Log($"Response: {(int)resp.StatusCode} {resp.StatusCode}");
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var root = doc.RootElement;

                string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    string? zipUrl = null;
                    string? checksumsUrl = null;
                    if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var asset in assets.EnumerateArray())
                        {
                            string name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                            string dl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.Contains("Portable", StringComparison.OrdinalIgnoreCase))
                                zipUrl = dl;
                            else if (name.Equals("CHECKSUMS.sha256.txt", StringComparison.OrdinalIgnoreCase))
                                checksumsUrl = dl;
                        }
                    }

                    var result = new UpdateCheckResult(IsNewerVersion(tag, CurrentVersion), tag, zipUrl ?? "", checksumsUrl, notes);
                    Log($"API check OK. Latest tag: {tag}. UpdateAvailable: {result.UpdateAvailable}. ZipUrl: {(zipUrl ?? "(none)")}.");
                    return result;
                }
            }
        }
        catch (Exception ex)
        {
            // Fall through to HTML redirect fallback on 403/429 rate limit or transient API error
            Log($"API check failed: {ex.GetType().Name}: {ex.Message}. Falling back to HTML redirect.");
        }

        // Fallback 1: HTML redirect on /releases/latest (no API rate limit)
        try
        {
            Log($"GET {ReleasesPageUrl} (HTML redirect fallback)");
            using var headResp = await _http.GetAsync(ReleasesPageUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            string? finalUrl = headResp.RequestMessage?.RequestUri?.AbsoluteUri;
            string? tag = ParseTagFromReleasesRedirectUrl(finalUrl);
            if (!string.IsNullOrWhiteSpace(tag))
            {
                string cleanVer = tag.TrimStart('v', 'V');
                string zipUrl = $"https://github.com/{_repoSlug}/releases/download/{tag}/ShieldDM-Portable-{cleanVer}.zip";
                string checksumsUrl = $"https://github.com/{_repoSlug}/releases/download/{tag}/CHECKSUMS.sha256.txt";
                var result = new UpdateCheckResult(IsNewerVersion(tag, CurrentVersion), tag, zipUrl, checksumsUrl, null);
                Log($"HTML redirect resolved to tag: {tag}. UpdateAvailable: {result.UpdateAvailable}.");
                return result;
            }
            Log($"HTML redirect fallback did not resolve a tag (redirected to: {finalUrl ?? "(null)"}).");
        }
        catch (Exception ex)
        {
            // Offline or unreachable
            Log($"HTML redirect fallback failed: {ex.GetType().Name}: {ex.Message}. Treating as offline/unreachable.");
        }

        Log("Check finished: no update info available (offline, or both API and HTML fallback failed).");
        return null;
    }

    public async Task<bool> DownloadAndStageUpdateAsync(UpdateCheckResult update, string stagingDir, CancellationToken ct = default)
    {
        if (!update.UpdateAvailable || string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.ChecksumsUrl))
        {
            Log("Download skipped: no update available, or DownloadUrl/ChecksumsUrl missing.");
            return false;
        }

        Directory.CreateDirectory(stagingDir);
        string zipName = Path.GetFileName(new Uri(update.DownloadUrl).AbsolutePath);
        string zipPath = Path.Combine(stagingDir, zipName);
        Log($"Downloading {update.DownloadUrl} -> {zipPath}");

        var sw = Stopwatch.StartNew();
        await using (var net = await _http.GetStreamAsync(update.DownloadUrl, ct))
        await using (var fs = File.Create(zipPath))
        {
            await net.CopyToAsync(fs, ct);
        }
        sw.Stop();
        long zipBytes = new FileInfo(zipPath).Length;
        Log($"Download finished: {zipBytes:N0} bytes in {sw.Elapsed.TotalSeconds:F1}s ({(zipBytes / 1024.0 / Math.Max(sw.Elapsed.TotalSeconds, 0.001)):F0} KB/s).");

        // Fallback 2 (Fail-Closed): Strictly require CHECKSUMS.sha256.txt match before staging
        Log($"GET {update.ChecksumsUrl}");
        string sums = await _http.GetStringAsync(update.ChecksumsUrl, ct);
        string? expected = ExtractSha256ForFile(sums, zipName);
        if (string.IsNullOrWhiteSpace(expected))
        {
            Log($"No checksum entry found for '{zipName}' in CHECKSUMS.sha256.txt — fail-closed, deleting downloaded zip.");
            try { File.Delete(zipPath); } catch { }
            return false;
        }

        await using (var vfs = File.OpenRead(zipPath))
        {
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(vfs, ct)).ToLowerInvariant();
            Log($"SHA-256 expected={expected} actual={actual}");
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                Log("Checksum mismatch — deleting downloaded zip, update not staged.");
                try { File.Delete(zipPath); } catch { }
                return false;
            }
        }
        Log("Checksum verified OK.");

        string extractDir = Path.Combine(stagingDir, "extracted");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        Directory.CreateDirectory(extractDir);
        string extractRoot = Path.GetFullPath(extractDir);
        if (!extractRoot.EndsWith(Path.DirectorySeparatorChar))
            extractRoot += Path.DirectorySeparatorChar;

        int entryCount = 0;
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                string destPath = Path.GetFullPath(Path.Combine(extractDir, entry.FullName));
                if (!destPath.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase))
                {
                    Log($"Zip Slip blocked for entry: {entry.FullName}");
                    throw new InvalidOperationException($"Zip Slip blocked in update archive: {entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(destPath);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    using var inStream = entry.Open();
                    await using var outStream = File.Create(destPath);
                    await inStream.CopyToAsync(outStream, ct);
                    entryCount++;
                }
            }
        }
        bool ready = File.Exists(Path.Combine(extractDir, "ShieldDM.exe"));
        Log($"Extracted {entryCount} file(s) to {extractDir}. Staged and ready: {ready}.");
        return ready;
    }

    public static string StagingRootDir => Path.Combine(Path.GetTempPath(), "ShieldDM_Update");

    public static bool IsUpdateStagedReady()
    {
        string stagedExe = Path.Combine(StagingRootDir, "extracted", "ShieldDM.exe");
        if (!File.Exists(stagedExe)) return false;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(stagedExe);
            if (Version.TryParse(vi.FileVersion, out var stagedVer))
            {
                if (stagedVer > CurrentVersion) return true;
            }
            // Stale staging from an already-installed or older version -> clean up
            try { Directory.Delete(StagingRootDir, true); } catch { }
        }
        catch { }
        return false;
    }

    public async Task RunBackgroundCheckAndStageAsync(
        AppPathsService paths,
        Action<string> notifyToast,
        CancellationToken ct = default)
    {
        try
        {
            string stampFile = Path.Combine(paths.DataDirectory, "app_update_stamp.txt");
            if (File.Exists(stampFile) &&
                DateTime.TryParse(File.ReadAllText(stampFile).Trim(), out var lastCheck) &&
                (DateTime.UtcNow - lastCheck).TotalHours < 24)
            {
                Log($"Background check skipped: last check was {DateTime.UtcNow - lastCheck:hh\\:mm\\:ss} ago (< 24h).");
                return;
            }

            File.WriteAllText(stampFile, DateTime.UtcNow.ToString("O"));
            var res = await CheckForUpdateAsync(ct);
            if (res is null || !res.UpdateAvailable)
            {
                Log("Background check: no update available.");
                return;
            }

            notifyToast($"ShieldDM {res.LatestVersion} available — staging update...");
            bool staged = await DownloadAndStageUpdateAsync(res, StagingRootDir, ct);
            if (staged)
            {
                Log($"Background check: v{res.LatestVersion} staged successfully.");
                notifyToast($"ShieldDM {res.LatestVersion} ready! Open About -> Install to restart.");
            }
            else
            {
                Log($"Background check: v{res.LatestVersion} available but staging failed or was skipped (see log above).");
                notifyToast($"ShieldDM {res.LatestVersion} available — open About -> Check for Updates.");
            }
        }
        catch (Exception ex)
        {
            // Silent fallback: never crash app startup on background update check
            Log($"Background check crashed (ignored): {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string EscapePsSingleQuoted(string value) => value.Replace("'", "''");

    public static void LaunchSwapScriptAndExit(string extractedDir, string targetAppDir, AppPathsService? paths = null)
    {
        if (!OperatingSystem.IsWindows()) return;
        int pid = Environment.ProcessId;
        string backupDir = Path.Combine(Path.GetTempPath(), $"shielddm_rollback_{pid}");
        string script = Path.Combine(Path.GetTempPath(), $"shielddm_update_{pid}.ps1");
        string exePath = Path.Combine(targetAppDir, "ShieldDM.exe");
        string logFile = ProcessLogService.CreateLogFile(paths ?? new AppPathsService(), "Updater", "swap-install");
        string psContent = $$"""
            $pidToWait = {{pid}}
            $log = '{{EscapePsSingleQuoted(logFile)}}'
            function Log($msg) { Add-Content -LiteralPath $log -Value "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff')] $msg" }
            Log "Swap script started. Waiting for PID $pidToWait to exit..."
            while (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 300 }
            Log "Old process exited. Beginning file swap."
            $backup = '{{EscapePsSingleQuoted(backupDir)}}'
            $target = '{{EscapePsSingleQuoted(targetAppDir)}}'
            $src = '{{EscapePsSingleQuoted(extractedDir)}}'
            $staging = '{{EscapePsSingleQuoted(StagingRootDir)}}'
            $exe = '{{EscapePsSingleQuoted(exePath)}}'
            $self = '{{EscapePsSingleQuoted(script)}}'
            try {
                if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force }
                New-Item -ItemType Directory -Path $backup | Out-Null
                Get-ChildItem -LiteralPath $target -File | Where-Object { $_.Extension -in '.exe', '.dll', '.json' } | Copy-Item -Destination $backup -Force
                Log "Backup of current install created at $backup."
                Copy-Item -Path (Join-Path $src '*') -Destination $target -Recurse -Force
                Log "New files copied from $src to $target."
                Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
                Log "Backup and staging cleaned up. Swap succeeded."
            } catch {
                Log "Swap FAILED: $($_.Exception.Message). Attempting rollback from backup."
                if (Test-Path -LiteralPath $backup) {
                    Copy-Item -Path (Join-Path $backup '*') -Destination $target -Force -ErrorAction SilentlyContinue
                    Log "Rollback from backup completed."
                }
            }
            Log "Relaunching $exe."
            Start-Process -FilePath $exe
            Log "Swap script finished."
            Remove-Item -LiteralPath $self -Force -ErrorAction SilentlyContinue
            """;
        File.WriteAllText(script, psContent);
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(script);
        Process.Start(psi);
    }
}
