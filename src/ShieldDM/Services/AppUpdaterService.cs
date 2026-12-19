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

    public AppUpdaterService(string repoSlug = "ThanhNguyenVN93/ShieldDM")
    {
        _repoSlug = repoSlug;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM-Updater/1.0");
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
        // Primary: GitHub Releases REST API
        try
        {
            string apiUrl = $"https://api.github.com/repos/{_repoSlug}/releases/latest";
            using var resp = await _http.GetAsync(apiUrl, ct);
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

                    return new UpdateCheckResult(IsNewerVersion(tag, CurrentVersion), tag, zipUrl ?? "", checksumsUrl, notes);
                }
            }
        }
        catch
        {
            // Fall through to HTML redirect fallback on 403/429 rate limit or transient API error
        }

        // Fallback 1: HTML redirect on /releases/latest (no API rate limit)
        try
        {
            using var headResp = await _http.GetAsync(ReleasesPageUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            string? finalUrl = headResp.RequestMessage?.RequestUri?.AbsoluteUri;
            string? tag = ParseTagFromReleasesRedirectUrl(finalUrl);
            if (!string.IsNullOrWhiteSpace(tag))
            {
                string cleanVer = tag.TrimStart('v', 'V');
                string zipUrl = $"https://github.com/{_repoSlug}/releases/download/{tag}/ShieldDM-Portable-{cleanVer}.zip";
                string checksumsUrl = $"https://github.com/{_repoSlug}/releases/download/{tag}/CHECKSUMS.sha256.txt";
                return new UpdateCheckResult(IsNewerVersion(tag, CurrentVersion), tag, zipUrl, checksumsUrl, null);
            }
        }
        catch
        {
            // Offline or unreachable
        }

        return null;
    }

    public async Task<bool> DownloadAndStageUpdateAsync(UpdateCheckResult update, string stagingDir, CancellationToken ct = default)
    {
        if (!update.UpdateAvailable || string.IsNullOrWhiteSpace(update.DownloadUrl) || string.IsNullOrWhiteSpace(update.ChecksumsUrl))
            return false;

        Directory.CreateDirectory(stagingDir);
        string zipName = Path.GetFileName(new Uri(update.DownloadUrl).AbsolutePath);
        string zipPath = Path.Combine(stagingDir, zipName);

        await using (var net = await _http.GetStreamAsync(update.DownloadUrl, ct))
        await using (var fs = File.Create(zipPath))
        {
            await net.CopyToAsync(fs, ct);
        }

        // Fallback 2 (Fail-Closed): Strictly require CHECKSUMS.sha256.txt match before staging
        string sums = await _http.GetStringAsync(update.ChecksumsUrl, ct);
        string? expected = ExtractSha256ForFile(sums, zipName);
        if (string.IsNullOrWhiteSpace(expected))
        {
            try { File.Delete(zipPath); } catch { }
            return false;
        }

        await using (var vfs = File.OpenRead(zipPath))
        {
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(vfs, ct)).ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(zipPath); } catch { }
                return false;
            }
        }

        string extractDir = Path.Combine(stagingDir, "extracted");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);
        Directory.CreateDirectory(extractDir);
        string extractRoot = Path.GetFullPath(extractDir);
        if (!extractRoot.EndsWith(Path.DirectorySeparatorChar))
            extractRoot += Path.DirectorySeparatorChar;

        using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                string destPath = Path.GetFullPath(Path.Combine(extractDir, entry.FullName));
                if (!destPath.StartsWith(extractRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Zip Slip blocked in update archive: {entry.FullName}");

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
                }
            }
        }
        return File.Exists(Path.Combine(extractDir, "ShieldDM.exe"));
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
                return;
            }

            File.WriteAllText(stampFile, DateTime.UtcNow.ToString("O"));
            var res = await CheckForUpdateAsync(ct);
            if (res is null || !res.UpdateAvailable) return;

            notifyToast($"ShieldDM {res.LatestVersion} available — staging update...");
            bool staged = await DownloadAndStageUpdateAsync(res, StagingRootDir, ct);
            if (staged)
            {
                notifyToast($"ShieldDM {res.LatestVersion} ready! Open About -> Install to restart.");
            }
            else
            {
                notifyToast($"ShieldDM {res.LatestVersion} available — open About -> Check for Updates.");
            }
        }
        catch
        {
            // Silent fallback: never crash app startup on background update check
        }
    }

    private static string EscapePsSingleQuoted(string value) => value.Replace("'", "''");

    public static void LaunchSwapScriptAndExit(string extractedDir, string targetAppDir)
    {
        if (!OperatingSystem.IsWindows()) return;
        int pid = Environment.ProcessId;
        string backupDir = Path.Combine(Path.GetTempPath(), $"shielddm_rollback_{pid}");
        string script = Path.Combine(Path.GetTempPath(), $"shielddm_update_{pid}.ps1");
        string exePath = Path.Combine(targetAppDir, "ShieldDM.exe");
        string psContent = $$"""
            $pidToWait = {{pid}}
            while (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 300 }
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
                Copy-Item -Path (Join-Path $src '*') -Destination $target -Recurse -Force
                Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
            } catch {
                if (Test-Path -LiteralPath $backup) {
                    Copy-Item -Path (Join-Path $backup '*') -Destination $target -Force -ErrorAction SilentlyContinue
                }
            }
            Start-Process -FilePath $exe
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
