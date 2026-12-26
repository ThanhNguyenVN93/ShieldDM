using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Multi-threaded HLS (.m3u8) downloader: resolves master playlists to highest bandwidth,
/// downloads media segments concurrently (8 workers), and muxes to .mp4 via ffmpeg.
/// </summary>
public sealed class HlsDownloadEngine : IDisposable
{
    private readonly AppPathsService _paths;
    private readonly DatabaseService _db;
    private readonly AppOptions _options;
    private readonly YtDlpEngine _ytDlpFallback;
    private readonly YtDlpUpdaterService? _updater;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _active = new();

    public event Action<DownloadItem>? DownloadCompleted;

    public HlsDownloadEngine(AppPathsService paths, DatabaseService db, AppOptions options, YtDlpEngine ytDlpFallback, YtDlpUpdaterService? updater = null)
    {
        _paths = paths;
        _db = db;
        _options = options;
        _ytDlpFallback = ytDlpFallback;
        _updater = updater;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");
    }

    public bool IsRunning(Guid id) => _active.ContainsKey(id);

    public static bool IsHlsUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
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
        return Task.Run(() => RunHlsAsync(item, cts.Token), cts.Token);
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

    private async Task RunHlsAsync(DownloadItem item, CancellationToken ct)
    {
        string tempDir = Path.Combine(_paths.TempDirectory, $"hls_{item.Id:N}");
        try
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Downloading;
                item.TimeLeftDisplay = "Parsing HLS...";
            });

            var baseUri = new Uri(item.Url);
            string manifest = await FetchStringWithHeadersAsync(baseUri, item, ct);

            // Master playlist -> pick highest bandwidth variant
            if (manifest.Contains("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase))
            {
                Uri? bestVariant = PickHighestBandwidthVariant(baseUri, manifest);
                if (bestVariant is not null)
                {
                    baseUri = bestVariant;
                    manifest = await FetchStringWithHeadersAsync(baseUri, item, ct);
                    Log(item, $"HLS master resolved -> {bestVariant}");
                }
            }

            // Encrypted HLS -> delegate to yt-dlp fallback
            if (manifest.Contains("#EXT-X-KEY", StringComparison.OrdinalIgnoreCase))
            {
                Log(item, "HLS stream is encrypted (#EXT-X-KEY) -> delegating to yt-dlp.");
                if (_active.TryRemove(item.Id, out var c)) c.Dispose();
                await _ytDlpFallback.StartOrResumeAsync(item);
                return;
            }

            var (initSegmentUri, segmentUris) = ParseMediaSegments(baseUri, manifest);
            if (segmentUris.Count == 0)
                throw new InvalidOperationException("No media segments found in .m3u8 playlist.");

            Directory.CreateDirectory(tempDir);
            string? initSegPath = null;
            if (initSegmentUri is not null)
            {
                initSegPath = Path.Combine(tempDir, "init_map.mp4");
                if (!File.Exists(initSegPath) || new FileInfo(initSegPath).Length == 0)
                {
                    byte[] initBytes = await FetchBytesWithHeadersAsync(initSegmentUri, item, ct);
                    await File.WriteAllBytesAsync(initSegPath, initBytes, ct);
                }
            }

            Log(item, $"HLS: Downloading {segmentUris.Count} segment(s) with 8 parallel workers...");

            int totalSegs = segmentUris.Count;
            int doneSegs = 0;
            long totalBytes = 0;
            var segFiles = new string[totalSegs];
            var startTime = DateTime.UtcNow;

            using var sem = new SemaphoreSlim(8, 8);
            var tasks = segmentUris.Select(async (segUri, idx) =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    string segPath = Path.Combine(tempDir, $"seg_{idx:D5}.ts");
                    byte[] data;
                    if (File.Exists(segPath) && new FileInfo(segPath).Length > 0)
                    {
                        data = await File.ReadAllBytesAsync(segPath, ct);
                    }
                    else
                    {
                        data = await FetchBytesWithHeadersAsync(segUri, item, ct);
                        await File.WriteAllBytesAsync(segPath, data, ct);
                    }
                    segFiles[idx] = segPath;

                    int completed = Interlocked.Increment(ref doneSegs);
                    long bytes = Interlocked.Add(ref totalBytes, data.Length);
                    double elapsed = Math.Max(0.2, (DateTime.UtcNow - startTime).TotalSeconds);
                    double bps = bytes / elapsed;
                    long estTotal = completed > 0 ? (long)((double)bytes / completed * totalSegs) : bytes;

                    UpdateUi(item, () =>
                    {
                        item.TotalBytes = Math.Max(bytes, estTotal);
                        item.DownloadedBytes = bytes;
                        item.SpeedBytesPerSec = bps;
                        item.TransferRateDisplay = $"{DownloadItem.FormatBytes((long)bps)}/s";
                        item.TimeLeftDisplay = $"{completed}/{totalSegs} segs";
                    });
                }
                finally
                {
                    sem.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks);

            // Mux via ffmpeg (or binary concat fallback)
            string outDir = Path.GetDirectoryName(item.SavePath) is { Length: > 0 } d ? d : _options.VideoFolder;
            Directory.CreateDirectory(outDir);
            string baseName = Path.GetFileNameWithoutExtension(item.FileName);
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "hls_video";
            string finalMp4 = Path.Combine(outDir, $"{baseName}.mp4");

            if (ResolveFfmpegPath(_paths) is null && _updater is not null)
            {
                Log(item, "HLS: ffmpeg.exe missing -> bootstrapping into .shielddm\\tools\\...");
                await _updater.EnsureFfmpegAvailableAsync(ct);
            }

            string listFile = Path.Combine(tempDir, "concat.txt");
            bool muxed;
            if (initSegPath is not null)
            {
                // fMP4 HLS (#EXT-X-MAP): concatenate init segment + fragments, then remux cleanly
                string rawFmp4 = Path.Combine(tempDir, "raw_fmp4.mp4");
                await using (var rawOut = new FileStream(rawFmp4, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                {
                    await using (var initIn = File.OpenRead(initSegPath))
                        await initIn.CopyToAsync(rawOut, ct);
                    foreach (var sf in segFiles)
                    {
                        await using var inFs = File.OpenRead(sf);
                        await inFs.CopyToAsync(rawOut, ct);
                    }
                }
                muxed = await TryRemuxSingleFileWithFfmpegAsync(_paths, rawFmp4, finalMp4, ct);
                if (!muxed)
                {
                    File.Copy(rawFmp4, finalMp4, overwrite: true);
                    muxed = true;
                }
            }
            else
            {
                var sb = new StringBuilder();
                foreach (var sf in segFiles)
                    sb.AppendLine($"file '{sf.Replace("'", "'\\''")}'");
                await File.WriteAllTextAsync(listFile, sb.ToString(), ct);
                muxed = await TryMuxWithFfmpegAsync(_paths, listFile, finalMp4, ct);
            }
            if (!muxed)
            {
                Log(item, "HLS: ffmpeg unavailable or mux failed -> falling back to raw .ts concatenation.");
                finalMp4 = Path.Combine(outDir, $"{baseName}.ts");
                await using var outFs = new FileStream(finalMp4, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                foreach (var sf in segFiles)
                {
                    await using var inFs = File.OpenRead(sf);
                    await inFs.CopyToAsync(outFs, ct);
                }
            }

            var finalInfo = new FileInfo(finalMp4);
            UpdateUi(item, () =>
            {
                item.SavePath = finalMp4;
                item.FileName = finalInfo.Name;
                item.TotalBytes = finalInfo.Length;
                item.DownloadedBytes = finalInfo.Length;
                item.SpeedBytesPerSec = 0;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                item.State = DownloadState.Complete;
                Log(item, $"HLS complete -> {finalInfo.Name}");
            });

            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            _db.UpsertDownload(item);
            DownloadCompleted?.Invoke(item);
        }
        catch (OperationCanceledException)
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Paused;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                Log(item, "HLS download paused (segments preserved for resume).");
            });
            _db.UpsertDownload(item);
        }
        catch (Exception ex)
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Error;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                Log(item, $"HLS error (segments preserved for retry): {ex.Message}");
            });
            _db.UpsertDownload(item);
        }
        finally
        {
            if (_active.TryRemove(item.Id, out var c)) c.Dispose();
        }
    }

    private static Uri? PickHighestBandwidthVariant(Uri baseUri, string manifest)
    {
        var lines = manifest.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        long maxBw = -1;
        Uri? best = null;
        for (int i = 0; i < lines.Length - 1; i++)
        {
            if (!lines[i].StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(lines[i], @"BANDWIDTH=(\d+)");
            long bw = m.Success ? long.Parse(m.Groups[1].Value) : 0;
            string next = lines[i + 1].Trim();
            if (!next.StartsWith('#') && bw > maxBw && Uri.TryCreate(baseUri, next, out var vUri))
            {
                maxBw = bw;
                best = vUri;
            }
        }
        return best;
    }

    private static (Uri? InitSegment, List<Uri> Segments) ParseMediaSegments(Uri baseUri, string manifest)
    {
        Uri? initSegment = null;
        var list = new List<Uri>();
        foreach (var raw in manifest.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
            {
                var mapMatch = Regex.Match(line, @"URI=""([^""]+)""", RegexOptions.IgnoreCase);
                if (mapMatch.Success && Uri.TryCreate(baseUri, mapMatch.Groups[1].Value, out var mapUri))
                    initSegment = mapUri;
                continue;
            }
            if (line.StartsWith('#')) continue;
            if (Uri.TryCreate(baseUri, line, out var segUri))
                list.Add(segUri);
        }
        return (initSegment, list);
    }

    private async Task<string> FetchStringWithHeadersAsync(Uri uri, DownloadItem item, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri)
                {
                    Version = System.Net.HttpVersion.Version30,
                    VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
                };
                ApplyHeaders(req, item);
                using var resp = await _http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsStringAsync(ct);
            }
            catch (Exception) when (attempt < 3 && !ct.IsCancellationRequested)
            {
                await Task.Delay(300 * attempt, ct);
            }
        }
    }

    private async Task<byte[]> FetchBytesWithHeadersAsync(Uri uri, DownloadItem item, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri)
                {
                    Version = System.Net.HttpVersion.Version30,
                    VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
                };
                ApplyHeaders(req, item);
                using var resp = await _http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                return await resp.Content.ReadAsByteArrayAsync(ct);
            }
            catch (Exception) when (attempt < 3 && !ct.IsCancellationRequested)
            {
                await Task.Delay(300 * attempt, ct);
            }
        }
    }

    private static void ApplyHeaders(HttpRequestMessage req, DownloadItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Referrer) && Uri.TryCreate(item.Referrer, UriKind.Absolute, out var r))
            req.Headers.Referrer = r;
        if (!string.IsNullOrWhiteSpace(item.UserAgent))
            req.Headers.UserAgent.TryParseAdd(item.UserAgent);
        if (!string.IsNullOrWhiteSpace(item.CookiesHeader))
            req.Headers.TryAddWithoutValidation("Cookie", item.CookiesHeader);
    }

    public static string? ResolveFfmpegPath(AppPathsService? paths)
    {
        if (paths is not null)
        {
            string managed = Path.Combine(paths.DataDirectory, "tools", "ffmpeg.exe");
            if (File.Exists(managed)) return managed;
        }

        string appLocal = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(appLocal)) return appLocal;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }
        return null;
    }

    private static async Task<bool> TryRemuxSingleFileWithFfmpegAsync(AppPathsService paths, string inputFile, string outMp4, CancellationToken ct)
    {
        string? ffmpegPath = ResolveFfmpegPath(paths);
        if (string.IsNullOrEmpty(ffmpegPath))
            return false;

        Process? proc = null;
        try
        {
            proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.StartInfo.ArgumentList.Add("-y");
            proc.StartInfo.ArgumentList.Add("-i");
            proc.StartInfo.ArgumentList.Add(inputFile);
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("copy");
            proc.StartInfo.ArgumentList.Add(outMp4);

            proc.Start();
            var outDrain = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var errDrain = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            await proc.WaitForExitAsync(ct);
            await Task.WhenAll(outDrain, errDrain);
            return proc.ExitCode == 0 && File.Exists(outMp4);
        }
        catch (OperationCanceledException)
        {
            try { proc?.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch
        {
            return false;
        }
        finally
        {
            proc?.Dispose();
        }
    }

    private static async Task<bool> TryMuxWithFfmpegAsync(AppPathsService paths, string listFile, string outMp4, CancellationToken ct)
    {
        string? ffmpegPath = ResolveFfmpegPath(paths);
        if (string.IsNullOrEmpty(ffmpegPath))
            return false;

        Process? proc = null;
        try
        {
            proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            proc.StartInfo.ArgumentList.Add("-y");
            proc.StartInfo.ArgumentList.Add("-f");
            proc.StartInfo.ArgumentList.Add("concat");
            proc.StartInfo.ArgumentList.Add("-safe");
            proc.StartInfo.ArgumentList.Add("0");
            proc.StartInfo.ArgumentList.Add("-i");
            proc.StartInfo.ArgumentList.Add(listFile);
            proc.StartInfo.ArgumentList.Add("-c");
            proc.StartInfo.ArgumentList.Add("copy");
            proc.StartInfo.ArgumentList.Add(outMp4);

            proc.Start();
            // Drain stdout & stderr concurrently to prevent OS pipe buffer deadlock on large segment lists
            var outDrain = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var errDrain = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            await proc.WaitForExitAsync(ct);
            await Task.WhenAll(outDrain, errDrain);
            return proc.ExitCode == 0 && File.Exists(outMp4);
        }
        catch (OperationCanceledException)
        {
            try { proc?.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch
        {
            return false;
        }
        finally
        {
            proc?.Dispose();
        }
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
            ProcessLogService.GetOrCreateLogFile(_paths, "HLS", item.Id.ToString(),
                () => $"{item.FileName}_{item.Id:N}"),
            message);
    }

    private static void UpdateUi(DownloadItem item, Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    public void Dispose()
    {
        PauseAll();
        _http.Dispose();
    }
}
