using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using ShieldDM.Models;

namespace ShieldDM.Services;

public sealed record PlaylistEntry(int Index, string Title, string Url, string DurationDisplay);
public sealed record PlaylistInfo(string Title, List<PlaylistEntry> Entries);

/// <summary>
/// Video-site download engine powered by yt-dlp + ffmpeg.
/// Automatically handles YouTube, TikTok, Vimeo, Twitch, etc., parses live progress,
/// and hands off the merged .mp4 to AvScannerService on completion.
/// </summary>
public sealed partial class YtDlpEngine : IDisposable
{
    private readonly AppPathsService _paths;
    private readonly DatabaseService _db;
    private readonly AppOptions _options;
    private readonly YtDlpUpdaterService? _updater;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _active = new();
    private static readonly HttpClient _metaHttp = new() { Timeout = TimeSpan.FromSeconds(4) };

    public event Action<DownloadItem>? DownloadCompleted;

    public YtDlpEngine(AppPathsService paths, DatabaseService db, AppOptions options, YtDlpUpdaterService? updater = null)
    {
        _paths = paths;
        _db = db;
        _options = options;
        _updater = updater;
    }

    public bool IsRunning(Guid id) => _active.ContainsKey(id);

    public static bool IsVideoSiteUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        string host = uri.Host.ToLowerInvariant();
        return host.Contains("youtube.com") ||
               host == "youtu.be" ||
               host == "vm.tiktok.com" ||
               host == "vt.tiktok.com" ||
               (host.Contains("tiktok.com") &&
                Regex.IsMatch(uri.AbsolutePath, @"^/(?:@[^/]+/(?:video|photo)/\d+|t/[A-Za-z0-9]+)(?:/|$)", RegexOptions.IgnoreCase)) ||
               host.Contains("vimeo.com") ||
               host.Contains("twitch.tv") ||
               host.Contains("bilibili.com") ||
               host.Contains("dailymotion.com") ||
               host == "fb.watch" ||
               (host.Contains("facebook.com") &&
                Regex.IsMatch(uri.AbsolutePath, @"/(?:watch|reel|reels|videos|share/[vr])(?:/|$)", RegexOptions.IgnoreCase));
    }

    public static bool IsPlaylistUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        string host = uri.Host.ToLowerInvariant();
        if (host.Contains("youtube.com") || host == "youtu.be")
        {
            return uri.AbsolutePath.Contains("/playlist", StringComparison.OrdinalIgnoreCase) ||
                   Regex.IsMatch(uri.Query, @"[?&]list=[a-zA-Z0-9_-]+");
        }
        return false;
    }

    public static async Task<PlaylistInfo?> FetchPlaylistEntriesAsync(string url, AppPathsService? paths = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUri) ||
            (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
            return null;

        string? ytDlpPath = FindYtDlpExecutable(paths);
        if (string.IsNullOrEmpty(ytDlpPath)) return null;

        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ytDlpPath,
                WorkingDirectory = paths?.TempDirectory ?? Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };
        proc.StartInfo.ArgumentList.Add("--flat-playlist");
        proc.StartInfo.ArgumentList.Add("-J");
        proc.StartInfo.ArgumentList.Add("--no-warnings");
        proc.StartInfo.ArgumentList.Add("--encoding");
        proc.StartInfo.ArgumentList.Add("utf-8");
        proc.StartInfo.ArgumentList.Add("--");
        proc.StartInfo.ArgumentList.Add(parsedUri.AbsoluteUri);

        proc.Start();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));
        var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        string json = await outTask;
        await proc.WaitForExitAsync(timeoutCts.Token);
        await errTask;

        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(json))
            return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string playlistTitle = root.TryGetProperty("title", out var pt) ? pt.GetString() ?? "Playlist" : "Playlist";

        var list = new List<PlaylistEntry>();
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            int idx = 1;
            foreach (var e in entries.EnumerateArray())
            {
                string title = e.TryGetProperty("title", out var t) ? t.GetString() ?? $"Video {idx}" : $"Video {idx}";
                if (title is "[Deleted video]" or "[Private video]") continue;

                string? entryUrl = e.TryGetProperty("webpage_url", out var wu) ? wu.GetString() : null;
                if (string.IsNullOrWhiteSpace(entryUrl))
                    entryUrl = e.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(entryUrl))
                {
                    string? vid = e.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(vid))
                        entryUrl = $"https://www.youtube.com/watch?v={vid}";
                }
                if (string.IsNullOrWhiteSpace(entryUrl)) continue;

                string durDisplay = "-";
                if (e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number)
                {
                    var ts = TimeSpan.FromSeconds(d.GetDouble());
                    durDisplay = ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
                }

                list.Add(new PlaylistEntry(idx++, FileNameSanitizer.Sanitize(title, $"Video_{idx}"), entryUrl, durDisplay));
            }
        }

        return new PlaylistInfo(playlistTitle, list);
    }

    public static string GuessSuggestedFileName(Uri uri)
    {
        string host = uri.Host.ToLowerInvariant();
        if (host.Contains("youtube.com"))
        {
            var m = Regex.Match(uri.Query, @"[?&]v=([a-zA-Z0-9_-]{6,})");
            if (m.Success) return $"youtube_{m.Groups[1].Value}.mp4";
        }
        else if (host == "youtu.be")
        {
            var id = uri.AbsolutePath.Trim('/');
            if (!string.IsNullOrWhiteSpace(id)) return $"youtube_{id}.mp4";
        }

        string seg = Path.GetFileNameWithoutExtension(uri.AbsolutePath.Trim('/'));
        return string.IsNullOrWhiteSpace(seg) ? "video_download.mp4" : $"{FileNameSanitizer.Sanitize(seg, "video")}.mp4";
    }

    /// <summary>
    /// Resolves the human-readable video title quickly (YouTube oEmbed ~200ms, fallback to yt-dlp --get-title).
    /// </summary>
    public static async Task<string?> ResolveVideoTitleAsync(string url, CancellationToken ct = default, AppPathsService? paths = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        string host = uri.Host.ToLowerInvariant();

        // Fast path for YouTube via oEmbed
        if (host.Contains("youtube.com") || host == "youtu.be")
        {
            try
            {
                string oembedUrl = $"https://www.youtube.com/oembed?url={Uri.EscapeDataString(url)}&format=json";
                using var resp = await _metaHttp.GetAsync(oembedUrl, ct);
                if (resp.IsSuccessStatusCode)
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    using var doc = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: ct);
                    if (doc.RootElement.TryGetProperty("title", out var t))
                    {
                        string? raw = t.GetString();
                        if (!string.IsNullOrWhiteSpace(raw))
                            return FileNameSanitizer.Sanitize(raw, "video");
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* Fall through to yt-dlp */ }
        }

        // Fallback: yt-dlp --get-title
        string? ytDlpPath = FindYtDlpExecutable(paths ?? new AppPathsService());
        if (string.IsNullOrEmpty(ytDlpPath)) return null;

        Process? proc = null;
        try
        {
            proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ytDlpPath,
                    WorkingDirectory = (paths ?? new AppPathsService()).TempDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };
            proc.StartInfo.ArgumentList.Add("--get-title");
            proc.StartInfo.ArgumentList.Add("--no-playlist");
            proc.StartInfo.ArgumentList.Add("--no-warnings");
            proc.StartInfo.ArgumentList.Add("--");
            proc.StartInfo.ArgumentList.Add(url);

            proc.Start();
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            await proc.WaitForExitAsync(ct);
            string output = await outTask;
            await errTask;
            string? title = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(title))
                return FileNameSanitizer.Sanitize(title.Trim(), "video");
        }
        catch (OperationCanceledException)
        {
            try { proc?.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch { }
        finally
        {
            proc?.Dispose();
        }

        return null;
    }

    public Task StartOrResumeAsync(DownloadItem item)
    {
        if (_active.ContainsKey(item.Id)) return Task.CompletedTask;

        var cts = new CancellationTokenSource();
        if (!_active.TryAdd(item.Id, cts))
        {
            cts.Dispose();
            return Task.CompletedTask;
        }

        return Task.Run(() => RunYtDlpAsync(item, cts.Token), cts.Token);
    }

    public void Pause(Guid id)
    {
        if (_active.TryRemove(id, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    public void PauseAll()
    {
        foreach (var id in _active.Keys.ToList())
            Pause(id);
    }

    private async Task RunYtDlpAsync(DownloadItem item, CancellationToken ct)
    {
        Process? proc = null;
        try
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Downloading;
                item.TimeLeftDisplay = "Resolving stream...";
                item.TransferRateDisplay = "-";
            });

            string? ytDlpPath = ResolveYtDlpPath();
            if (string.IsNullOrEmpty(ytDlpPath) && _updater is not null)
            {
                UpdateUi(item, () => item.TimeLeftDisplay = "Installing yt-dlp...");
                ytDlpPath = await _updater.EnsureYtDlpAvailableAsync(ct);
            }
            if (string.IsNullOrEmpty(ytDlpPath))
            {
                throw new FileNotFoundException("yt-dlp.exe unavailable (offline or blocked). Use Extension Media Sniffer as fallback.");
            }

            string saveDir = Path.GetDirectoryName(item.SavePath) is { Length: > 0 } dir
                ? dir
                : _options.VideoFolder;
            Directory.CreateDirectory(saveDir);

            if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var parsedUrl) ||
                (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("Unsupported URL scheme for yt-dlp.");
            }

            string baseName = Path.GetFileNameWithoutExtension(item.FileName);
            string outputTemplate = !string.IsNullOrWhiteSpace(baseName) &&
                                    !baseName.Equals("watch", StringComparison.OrdinalIgnoreCase) &&
                                    !baseName.StartsWith("youtube_", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(saveDir, $"{baseName}.%(ext)s")
                : Path.Combine(saveDir, "%(title).120B.%(ext)s");
            var args = new List<string>
            {
                "--newline",
                "--no-playlist",
                "--encoding", "utf-8",
                "--retries", "3",
                "--fragment-retries", "3",
                "--socket-timeout", "30"
            };

            string? ffmpegPath = HlsDownloadEngine.ResolveFfmpegPath(_paths);
            if (!string.IsNullOrEmpty(ffmpegPath))
            {
                args.Add("--ffmpeg-location");
                args.Add(ffmpegPath);
                if (!item.IsSubtitleDownload)
                {
                    args.Add("--embed-metadata");
                    args.Add("--embed-thumbnail");
                }
            }

            if (!string.IsNullOrWhiteSpace(_options.CookiesFilePath) && File.Exists(_options.CookiesFilePath))
            {
                args.Add("--cookies");
                args.Add(_options.CookiesFilePath);
            }

            if (item.IsSubtitleDownload)
            {
                string rawLang = string.IsNullOrWhiteSpace(item.SubtitleLang) ? "en" : item.SubtitleLang.Trim();
                string lang = Regex.IsMatch(rawLang, @"^[a-zA-Z0-9,._-]{1,32}$") ? rawLang : "en";
                args.Add("--skip-download");
                args.Add("--write-subs");
                args.Add("--write-auto-subs");
                args.Add("--sub-langs");
                args.Add(lang);
                args.Add("--convert-subs");
                args.Add("srt");
            }
            else if (string.Equals(item.PreferredFormatId, "audio", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-x");
                args.Add("--audio-format");
                args.Add("mp3");
            }
            else if (string.Equals(item.PreferredFormatId, "max720", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-f");
                args.Add("bv*[height<=720]+ba/b");
                args.Add("--merge-output-format");
                args.Add("mp4");
            }
            else if (string.Equals(item.PreferredFormatId, "max480", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-f");
                args.Add("bv*[height<=480]+ba/b");
                args.Add("--merge-output-format");
                args.Add("mp4");
            }
            else if (!string.IsNullOrWhiteSpace(item.PreferredFormatId) &&
                     Regex.IsMatch(item.PreferredFormatId.Trim(), @"^[a-zA-Z0-9_+./-]{1,64}$"))
            {
                args.Add("-f");
                args.Add($"{item.PreferredFormatId.Trim()}+bestaudio/best");
                args.Add("--merge-output-format");
                args.Add("mp4");
            }
            else
            {
                args.Add("-f");
                args.Add("bv*+ba/b");
                args.Add("--merge-output-format");
                args.Add("mp4");
            }

            args.Add("-o");
            args.Add(outputTemplate);

            if (_options.SpeedLimitKbPerSec > 0)
            {
                args.Add("--limit-rate");
                args.Add($"{_options.SpeedLimitKbPerSec}K");
            }

            args.Add("--");
            args.Add(parsedUrl.AbsoluteUri);

            proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ytDlpPath,
                    WorkingDirectory = saveDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                }
            };
            foreach (var a in args)
                proc.StartInfo.ArgumentList.Add(a);

            proc.Start();
            Log(item, $"yt-dlp started -> {saveDir}");

            string? detectedOutputPath = null;
            string? lastErrorLine = null;

            var stderrTask = Task.Run(async () =>
            {
                while (!proc.StandardError.EndOfStream)
                {
                    var line = await proc.StandardError.ReadLineAsync(ct);
                    if (!string.IsNullOrWhiteSpace(line))
                        lastErrorLine = line.Trim();
                }
            }, ct);

            while (!proc.StandardOutput.EndOfStream && !ct.IsCancellationRequested)
            {
                string? line = await proc.StandardOutput.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(line)) continue;

                // [Merger] Merging formats into "D:\Downloads\Video\Title.mp4"
                var mergeMatch = MergerRegex().Match(line);
                if (mergeMatch.Success)
                {
                    detectedOutputPath = mergeMatch.Groups[1].Value.Trim();
                    continue;
                }

                // [download] Destination: D:\Downloads\Video\Title.mp4
                var destMatch = DestinationRegex().Match(line);
                if (destMatch.Success)
                {
                    detectedOutputPath = destMatch.Groups[1].Value.Trim();
                    string name = Path.GetFileName(detectedOutputPath);
                    UpdateUi(item, () => item.FileName = name);
                    continue;
                }

                // [download] D:\Downloads\Video\Title.mp4 has already been downloaded
                var alreadyMatch = AlreadyDownloadedRegex().Match(line);
                if (alreadyMatch.Success)
                {
                    detectedOutputPath = alreadyMatch.Groups[1].Value.Trim();
                    continue;
                }

                // [download]  42.5% of  123.45MiB at  12.34MiB/s ETA 00:08
                var progMatch = ProgressRegex().Match(line);
                if (progMatch.Success)
                {
                    double pct = double.Parse(progMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                    long total = ParseSizeToBytes(progMatch.Groups[2].Value, progMatch.Groups[3].Value);
                    double speedBps = ParseSizeToBytes(progMatch.Groups[4].Value, progMatch.Groups[5].Value);
                    string eta = progMatch.Groups[6].Value;

                    UpdateUi(item, () =>
                    {
                        if (total > 0)
                        {
                            item.TotalBytes = total;
                            item.DownloadedBytes = (long)(total * (pct / 100.0));
                        }
                        item.SpeedBytesPerSec = speedBps;
                        item.TransferRateDisplay = speedBps > 0 ? $"{DownloadItem.FormatBytes((long)speedBps)}/s" : "-";
                        item.TimeLeftDisplay = eta;
                    });
                }
            }

            await proc.WaitForExitAsync(ct);
            await stderrTask;

            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException(lastErrorLine ?? $"yt-dlp exited with code {proc.ExitCode}");
            }

            if (string.IsNullOrWhiteSpace(detectedOutputPath) || !File.Exists(detectedOutputPath))
            {
                string expectedExt = item.IsSubtitleDownload ? ".srt"
                    : string.Equals(item.PreferredFormatId, "audio", StringComparison.OrdinalIgnoreCase) ? ".mp3"
                    : ".mp4";
                string expectedPath = Path.Combine(saveDir, $"{baseName}{expectedExt}");
                if (File.Exists(expectedPath))
                {
                    detectedOutputPath = expectedPath;
                }
                else
                {
                    detectedOutputPath = Directory.GetFiles(saveDir, $"*{expectedExt}")
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                }
            }

            if (!string.IsNullOrWhiteSpace(detectedOutputPath) && File.Exists(detectedOutputPath))
            {
                var info = new FileInfo(detectedOutputPath);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    item.SavePath = detectedOutputPath;
                    item.FileName = info.Name;
                    item.TotalBytes = info.Length;
                    item.DownloadedBytes = info.Length;
                });
            }

            UpdateUi(item, () =>
            {
                item.SpeedBytesPerSec = 0;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                item.State = DownloadState.Complete;
                Log(item, $"yt-dlp complete -> {item.FileName}");
            });

            _db.UpsertDownload(item);
            DownloadCompleted?.Invoke(item);
        }
        catch (OperationCanceledException)
        {
            try { if (proc is { HasExited: false }) proc.Kill(entireProcessTree: true); } catch { }
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Paused;
                item.SpeedBytesPerSec = 0;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                Log(item, "yt-dlp paused/cancelled.");
            });
            _db.UpsertDownload(item);
        }
        catch (Exception ex)
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Error;
                item.SpeedBytesPerSec = 0;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                Log(item, $"yt-dlp error: {ex.Message}");
            });
            _db.UpsertDownload(item);
        }
        finally
        {
            proc?.Dispose();
            if (_active.TryRemove(item.Id, out var cts))
                cts.Dispose();
        }
    }

    private string? ResolveYtDlpPath() => FindYtDlpExecutable(_paths);

    private static string? FindYtDlpExecutable(AppPathsService? paths)
    {
        if (paths is not null)
        {
            string localTool = Path.Combine(paths.DataDirectory, "tools", "yt-dlp.exe");
            if (File.Exists(localTool)) return localTool;
        }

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

    private static long ParseSizeToBytes(string numStr, string unit)
    {
        if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
            return 0;

        double mult = unit.ToUpperInvariant() switch
        {
            "KIB" or "KB" => 1024.0,
            "MIB" or "MB" => 1024.0 * 1024.0,
            "GIB" or "GB" => 1024.0 * 1024.0 * 1024.0,
            _ => 1.0
        };
        return (long)(val * mult);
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
            ProcessLogService.GetOrCreateLogFile(_paths, "YtDlp", item.Id.ToString(),
                () => $"{item.FileName}_{item.Id:N}"),
            message);
    }

    private static void UpdateUi(DownloadItem item, Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    public void Dispose()
    {
        PauseAll();
    }

    [GeneratedRegex(@"\[Merger\] Merging formats into ""(.+?)""")]
    private static partial Regex MergerRegex();

    [GeneratedRegex(@"\[download\] Destination:\s+(.+)$")]
    private static partial Regex DestinationRegex();

    [GeneratedRegex(@"\[download\]\s+(.+?)\s+has already been downloaded")]
    private static partial Regex AlreadyDownloadedRegex();

    [GeneratedRegex(@"\[download\]\s+([\d.]+)%\s+of\s+~?([\d.]+)([KMG]i?B)\s+at\s+([\d.]+)([KMG]i?B)/s\s+ETA\s+(\S+)")]
    private static partial Regex ProgressRegex();
}
