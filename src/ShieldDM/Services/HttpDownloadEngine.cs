using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Avalonia.Threading;
using Microsoft.Win32.SafeHandles;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// High-speed HTTP/HTTPS download engine using SocketsHttpHandler, RandomAccess.WriteAsync,
/// Dynamic Segmentation (Work-Stealing), and single-stream fallback.
/// </summary>
public sealed class HttpDownloadEngine : IDisposable
{
    private readonly DatabaseService _db;
    private readonly AppOptions _options;
    private readonly AppPathsService _paths;
    private readonly BandwidthLimiter _limiter;
    private readonly UrlReputationService _urlReputation;
    private readonly DohResolverService _dohResolver = new();
    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeDownloads = new();

    public event Action<DownloadItem>? DownloadCompleted;

    public HttpDownloadEngine(DatabaseService db, AppOptions options, AppPathsService? paths = null)
    {
        _db = db;
        _options = options;
        _paths = paths ?? new AppPathsService();
        _limiter = new BandwidthLimiter(options);
        _urlReputation = new UrlReputationService(options);

        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 32,
            EnableMultipleHttp2Connections = true,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            AutomaticDecompression = DecompressionMethods.All
        };

        if (options.EnableDnsOverHttps &&
            !string.Equals(options.ProxyMode, "Manual", StringComparison.OrdinalIgnoreCase))
        {
            handler.ConnectCallback = _dohResolver.ConnectWithDohAsync;
        }

        if (string.Equals(options.ProxyMode, "Manual", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(options.ProxyHost))
        {
            string scheme = options.UseSocks5 ? "socks5" : "http";
            handler.Proxy = new WebProxy($"{scheme}://{options.ProxyHost.Trim()}:{options.ProxyPort}");
            handler.UseProxy = true;
        }
        else if ((string.Equals(options.ProxyMode, "Auto (PAC)", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(options.ProxyMode, "PAC", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(options.ProxyMode, "Auto", StringComparison.OrdinalIgnoreCase)) &&
                 !string.IsNullOrWhiteSpace(options.ProxyPacUrl))
        {
            var pacProxy = ProxyPacService.LoadAndResolveAsync(options.ProxyPacUrl).GetAwaiter().GetResult();
            if (pacProxy is not null)
            {
                handler.Proxy = pacProxy;
                handler.UseProxy = true;
            }
        }
        else if (string.Equals(options.ProxyMode, "No proxy", StringComparison.OrdinalIgnoreCase))
        {
            handler.UseProxy = false;
        }

        _httpClient = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0 (Windows NT 10.0; Win64; x64)");
    }

    public bool IsRunning(Guid id) => _activeDownloads.ContainsKey(id);

    public void Pause(Guid id)
    {
        if (_activeDownloads.TryGetValue(id, out var cts))
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    public void PauseAll()
    {
        foreach (var id in _activeDownloads.Keys.ToList())
        {
            Pause(id);
        }
    }

    public Task StartOrResumeAsync(DownloadItem item)
    {
        if (_activeDownloads.ContainsKey(item.Id))
            return Task.CompletedTask;

        var cts = new CancellationTokenSource();
        if (!_activeDownloads.TryAdd(item.Id, cts))
        {
            cts.Dispose();
            return Task.CompletedTask;
        }

        return Task.Run(() => RunDownloadAsync(item, cts.Token), cts.Token);
    }

    private sealed class SegmentWorkerState
    {
        public int Index { get; init; }
        public long StartByte { get; set; }
        public long EndByte { get; set; }
        public long DownloadedBytes { get; set; }
        public bool IsDone { get; set; }
        public double CurrentSpeedBps { get; set; }
        public DateTime LastDataUtc { get; set; } = DateTime.UtcNow;
        public string StateText { get; set; } = "Connecting...";
        public readonly object Sync = new();

        public long CurrentOffset => StartByte + DownloadedBytes;
        public long RemainingBytes => Math.Max(0, EndByte - CurrentOffset + 1);
    }

    private readonly record struct SegmentSnapshot(
        int Index,
        long StartByte,
        long EndByte,
        long DownloadedBytes,
        bool IsDone,
        double SpeedBps,
        string StateText);

    private static List<SegmentSnapshot> CaptureSegmentSnapshots(List<SegmentWorkerState> workers)
    {
        List<SegmentWorkerState> copy;
        lock (workers)
        {
            copy = workers.ToList();
        }

        var now = DateTime.UtcNow;
        var result = new List<SegmentSnapshot>(copy.Count);
        foreach (var w in copy)
        {
            lock (w.Sync)
            {
                double speed = w.IsDone ? 0 : w.CurrentSpeedBps;
                if (!w.IsDone && (now - w.LastDataUtc).TotalSeconds > 2.5)
                {
                    speed = 0;
                    w.CurrentSpeedBps = 0;
                }
                result.Add(new SegmentSnapshot(w.Index, w.StartByte, w.EndByte, w.DownloadedBytes, w.IsDone, speed, w.StateText));
            }
        }
        return result;
    }

    private async Task RunDownloadAsync(DownloadItem item, CancellationToken ct)
    {
        try
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Downloading;
                item.TimeLeftDisplay = "Checking URL...";
                item.TransferRateDisplay = "-";
            });

            _db.UpsertDownload(item);

            string rewritten = SmartUrlRewriter.Rewrite(item.Url);
            if (!string.Equals(rewritten, item.Url, StringComparison.Ordinal))
            {
                Log(item, $"Smart URL Rewrite -> {rewritten}");
                UpdateUi(item, () => item.Url = rewritten);
                _db.UpsertDownload(item);
            }

            // 0. Pre-Download URL Reputation Check (0 bytes downloaded if flagged)
            var urlRep = await _urlReputation.CheckBeforeDownloadAsync(item.Url, ct);
            Log(item, urlRep.Summary);
            if (urlRep.IsMalicious)
            {
                UpdateUi(item, () =>
                {
                    item.State = DownloadState.Blocked;
                    item.AvState = AvSecurityState.Blocked;
                    item.ThreatName = urlRep.ThreatName;
                    item.TimeLeftDisplay = "-";
                    item.TransferRateDisplay = "-";
                });
                _db.UpsertDownload(item);
                return;
            }

            UpdateUi(item, () => item.TimeLeftDisplay = "Connecting...");

            // 1. Probe server (HEAD with Range GET fallback)
            var probe = await ProbeUrlAsync(item, ct);

            // Check ETag/Size mismatch when resuming
            string partPath = GetPartPath(item);
            bool isResuming = item.DownloadedBytes > 0 && item.Segments.Count > 0 && File.Exists(partPath);
            if (isResuming && !string.IsNullOrEmpty(item.ETag) && !string.IsNullOrEmpty(probe.ETag) && item.ETag != probe.ETag)
            {
                Log(item, $"Server ETag changed ({item.ETag} -> {probe.ETag}). Restarting from 0 to prevent corruption.");
                isResuming = false;
                item.DownloadedBytes = 0;
                item.Segments.Clear();
            }
            else if (isResuming && probe.TotalBytes > 0 && item.TotalBytes > 0 && probe.TotalBytes != item.TotalBytes)
            {
                Log(item, $"Server file size changed ({item.TotalBytes} -> {probe.TotalBytes}). Restarting from 0 to prevent corruption.");
                isResuming = false;
                item.DownloadedBytes = 0;
                item.Segments.Clear();
            }

            string resolvedSavePath = item.SavePath;
            if (!isResuming)
            {
                string resolvedName = FileNameSanitizer.ExtractFromContentDisposition(probe.ContentDisposition, probe.FinalUrl);
                bool hasExplicitHeader = !string.IsNullOrWhiteSpace(probe.ContentDisposition);
                if (hasExplicitHeader || string.IsNullOrWhiteSpace(item.FileName) || item.FileName == "download.bin")
                {
                    string oldPartPath = partPath;
                    string dir = Path.GetDirectoryName(resolvedSavePath) ?? string.Empty;
                    string updatedSavePath = string.IsNullOrWhiteSpace(dir) ? resolvedName : Path.Combine(dir, resolvedName);
                    string updatedTypeCode = Path.GetExtension(resolvedName).TrimStart('.').ToUpperInvariant();
                    if (string.IsNullOrWhiteSpace(updatedTypeCode)) updatedTypeCode = item.FileTypeCode;

                    resolvedSavePath = updatedSavePath;
                    partPath = updatedSavePath + ".shielddm.part";

                    if (!string.Equals(oldPartPath, partPath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldPartPath))
                    {
                        try { File.Delete(oldPartPath); } catch { }
                    }

                    UpdateUi(item, () =>
                    {
                        item.FileName = resolvedName;
                        item.SavePath = updatedSavePath;
                        item.FileTypeCode = updatedTypeCode;
                    });
                }
            }

            // Ensure target directory exists
            string? targetDir = Path.GetDirectoryName(resolvedSavePath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            // Verify disk space before pre-allocation (account for already-allocated .part file on resume)
            if (probe.TotalBytes > 0 && !string.IsNullOrWhiteSpace(targetDir))
            {
                long existingPartSize = isResuming && File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
                long requiredAdditionalBytes = Math.Max(0, probe.TotalBytes - existingPartSize);
                var root = Path.GetPathRoot(Path.GetFullPath(targetDir));
                if (requiredAdditionalBytes > 0 && !string.IsNullOrWhiteSpace(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.AvailableFreeSpace < requiredAdditionalBytes)
                    {
                        throw new IOException($"Insufficient disk space on {root}: need {DownloadItem.FormatBytes(requiredAdditionalBytes)}, available {DownloadItem.FormatBytes(drive.AvailableFreeSpace)}.");
                    }
                }
            }

            UpdateUi(item, () =>
            {
                item.TotalBytes = probe.TotalBytes;
                item.ResumeSupported = probe.AcceptRanges && probe.TotalBytes > 0;
                item.ETag = probe.ETag ?? string.Empty;
                item.LastModified = probe.LastModified ?? string.Empty;
            });

            // 2. Decide Multi-Segment vs Single-Stream Fallback (respect per-host ServerExceptions)
            int connCount = (probe.AcceptRanges && probe.TotalBytes >= 1_048_576)
                ? HostPolicyHelper.GetMaxConnectionsForUrl(probe.FinalUrl, _options.MaxConnectionsPerFile, _options.ServerExceptions)
                : 1;

            if (connCount == 1 && !probe.AcceptRanges)
            {
                Log(item, "Server lacks Accept-Ranges or Content-Length -> Fallback to single-stream sequential download.");
            }
            else if (!isResuming)
            {
                Log(item, $"HTTP {probe.StatusCode} | Size: {DownloadItem.FormatBytes(probe.TotalBytes)} | Starting {connCount} dynamic segments");
            }

            if (connCount == 1 && probe.TotalBytes <= 0)
            {
                // Chunked / unknown-length single-stream fallback
                await DownloadUnknownLengthStreamAsync(item, partPath, ct);
            }
            else
            {
                var validMirrors = await ValidateMirrorsAsync(item, probe.TotalBytes, ct);
                await DownloadSegmentedRandomAccessAsync(item, partPath, connCount, isResuming, validMirrors, ct);
            }

            // 3. Finalize file: rename .part -> final SavePath & compute SHA-256
            string finalPath = GetUniqueFilePath(resolvedSavePath);
            if (File.Exists(finalPath)) File.Delete(finalPath);
            File.Move(partPath, finalPath);

            string sha256 = await ComputeSha256Async(finalPath, ct);

            if (!string.IsNullOrWhiteSpace(item.ExpectedChecksum))
            {
                var (isValid, alg, actual) = await ChecksumVerifier.VerifyFileAsync(finalPath, item.ExpectedChecksum, ct);
                if (!isValid)
                {
                    throw new InvalidDataException($"{alg} checksum mismatch! Expected {item.ExpectedChecksum.Trim()}, got {actual}.");
                }
                Log(item, $"{alg} checksum verified ({actual[..12]}...).");
            }

            UpdateUi(item, () =>
            {
                item.SavePath = finalPath;
                item.FileName = Path.GetFileName(finalPath);
                if (item.TotalBytes <= 0) item.TotalBytes = item.DownloadedBytes;
                item.DownloadedBytes = item.TotalBytes;
                item.Sha256 = sha256;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                item.SpeedBytesPerSec = 0;
                item.State = DownloadState.Complete;
                Log(item, $"Download complete -> Saved to {finalPath} (SHA-256: {sha256[..12]}...)");
            });

            _db.UpsertDownload(item);
            DownloadCompleted?.Invoke(item);
        }
        catch (OperationCanceledException)
        {
            UpdateUi(item, () =>
            {
                if (item.State == DownloadState.Downloading)
                    item.State = DownloadState.Paused;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                item.SpeedBytesPerSec = 0;
                Log(item, $"Paused at {item.ProgressPercent:0.0}% — offsets flushed to SQLite");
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
                item.SpeedBytesPerSec = 0;
                Log(item, $"Error: {ex.Message}");
            });
            _db.UpsertDownload(item);
        }
        finally
        {
            if (_activeDownloads.TryRemove(item.Id, out var cts))
            {
                cts.Dispose();
            }
        }
    }

    private async Task DownloadUnknownLengthStreamAsync(DownloadItem item, string partPath, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
        ApplyBrowserHeaders(req, item);
        using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sendCts.CancelAfter(TimeSpan.FromSeconds(30));
        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, sendCts.Token);
        resp.EnsureSuccessStatusCode();
        ThrowIfDisguisedErrorPage(resp, item);

        await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
        await using var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536, useAsync: true);

        byte[] buffer = new byte[65536];
        long totalRead = 0;
        var lastTick = DateTime.UtcNow;
        long bytesSinceTick = 0;

        while (true)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readCts.CancelAfter(TimeSpan.FromSeconds(20));
            int read = await netStream.ReadAsync(buffer, readCts.Token);
            if (read == 0) break;

            await _limiter.ThrottleAsync(read, ct);
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
            totalRead += read;
            bytesSinceTick += read;

            var now = DateTime.UtcNow;
            if ((now - lastTick).TotalMilliseconds >= 450)
            {
                double bps = bytesSinceTick / (now - lastTick).TotalSeconds;
                bytesSinceTick = 0;
                lastTick = now;

                UpdateUi(item, () =>
                {
                    item.DownloadedBytes = totalRead;
                    item.SpeedBytesPerSec = bps;
                    item.TransferRateDisplay = $"{DownloadItem.FormatBytes((long)bps)}/s";
                    item.TimeLeftDisplay = "Streaming";
                });
            }
        }

        UpdateUi(item, () =>
        {
            item.TotalBytes = totalRead;
            item.DownloadedBytes = totalRead;
        });
    }

    private async Task<List<string>> ValidateMirrorsAsync(DownloadItem item, long expectedBytes, CancellationToken ct)
    {
        var benchmarked = new List<(string Url, long ElapsedMs)>();
        if (item.MirrorUrls.Count == 0 || expectedBytes <= 0) return [];

        foreach (var mirror in item.MirrorUrls)
        {
            if (string.IsNullOrWhiteSpace(mirror)) continue;
            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromSeconds(5));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var mProbe = await ProbeUrlAsync(item, probeCts.Token, mirror);
                sw.Stop();
                if (!mProbe.AcceptRanges)
                {
                    Log(item, $"Mirror skipped (no Range support): {mirror}");
                    continue;
                }
                if (mProbe.TotalBytes != expectedBytes)
                {
                    Log(item, $"Mirror skipped (size mismatch: {DownloadItem.FormatBytes(mProbe.TotalBytes)} vs {DownloadItem.FormatBytes(expectedBytes)}): {mirror}");
                    continue;
                }
                benchmarked.Add((mirror, sw.ElapsedMilliseconds));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log(item, $"Mirror skipped ({ex.Message}): {mirror}");
            }
        }

        benchmarked.Sort((a, b) => a.ElapsedMs.CompareTo(b.ElapsedMs));
        for (int i = 0; i < benchmarked.Count; i++)
        {
            Log(item, $"Mirror #{i + 1} verified ({benchmarked[i].ElapsedMs}ms): {benchmarked[i].Url}");
        }
        return benchmarked.Select(x => x.Url).ToList();
    }

    private async Task DownloadSegmentedRandomAccessAsync(DownloadItem item, string partPath, int connCount, bool isResuming, IReadOnlyList<string> validMirrors, CancellationToken ct)
    {
        var workers = new List<SegmentWorkerState>();

        if (isResuming && item.Segments.Count > 0)
        {
            foreach (var seg in item.Segments)
            {
                workers.Add(new SegmentWorkerState
                {
                    Index = seg.Index,
                    StartByte = seg.StartByte,
                    EndByte = seg.EndByte,
                    DownloadedBytes = seg.DownloadedBytes,
                    IsDone = (seg.StartByte + seg.DownloadedBytes) > seg.EndByte,
                    StateText = (seg.StartByte + seg.DownloadedBytes) > seg.EndByte ? "Complete" : "Resuming..."
                });
            }
        }
        else
        {
            long chunkSize = item.TotalBytes / connCount;
            UpdateUi(item, () => item.Segments.Clear());
            for (int i = 0; i < connCount; i++)
            {
                long start = i * chunkSize;
                long end = (i == connCount - 1) ? item.TotalBytes - 1 : (start + chunkSize - 1);
                workers.Add(new SegmentWorkerState
                {
                    Index = i + 1,
                    StartByte = start,
                    EndByte = end,
                    DownloadedBytes = 0,
                    IsDone = false,
                    StateText = "Connecting..."
                });
            }
            SyncSegmentsToUi(item, workers);
        }

        using SafeFileHandle handle = File.OpenHandle(partPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite, FileOptions.Asynchronous);
        if (!isResuming && item.TotalBytes > 0)
        {
            SparseFileHelper.TryMarkSparse(handle);
            RandomAccess.SetLength(handle, item.TotalBytes);
        }

        long globalDownloaded = workers.Sum(w => w.DownloadedBytes);

        // UI & SQLite periodic flush timer loop
        using var uiCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var uiTask = Task.Run(async () =>
        {
            var lastFlush = DateTime.UtcNow;
            while (!uiCts.Token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(400, uiCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    long totalDownloaded = Interlocked.Read(ref globalDownloaded);
                    var snapshots = CaptureSegmentSnapshots(workers);
                    double totalSpeed = 0;
                    foreach (var s in snapshots)
                    {
                        totalSpeed += s.IsDone ? 0 : s.SpeedBps;
                    }

                    long remaining = Math.Max(0, item.TotalBytes - totalDownloaded);
                    string eta = totalSpeed > 100
                        ? FormatEta(remaining / totalSpeed)
                        : "-";

                    UpdateUi(item, () =>
                    {
                        item.DownloadedBytes = totalDownloaded;
                        item.SpeedBytesPerSec = totalSpeed;
                        item.RecordSpeedSample(totalSpeed);
                        item.TransferRateDisplay = totalSpeed > 0 ? $"{DownloadItem.FormatBytes((long)totalSpeed)}/s" : "0 B/s";
                        item.TimeLeftDisplay = eta;
                        ApplySegmentSnapshotsToUi(item, snapshots);
                    });

                    if ((DateTime.UtcNow - lastFlush).TotalSeconds >= 2.5)
                    {
                        lastFlush = DateTime.UtcNow;
                        var dbSegments = snapshots.Select(s => new DownloadSegment
                        {
                            Index = s.Index,
                            StartByte = s.StartByte,
                            EndByte = s.EndByte,
                            DownloadedBytes = s.DownloadedBytes,
                            StateText = s.StateText
                        }).ToList();
                        _db.UpsertDownload(item, dbSegments);
                    }
                }
                catch
                {
                    // Never allow transient UI/DB errors to kill the progress ticker loop
                }
            }
        }, CancellationToken.None);

        try
        {
            // Launch worker task per segment (with Work-Stealing!)
            var tasks = workers.Select(w => RunSegmentWorkerAsync(item, handle, w, workers, validMirrors, bytes => Interlocked.Add(ref globalDownloaded, bytes), ct)).ToArray();
            await Task.WhenAll(tasks);
        }
        finally
        {
            uiCts.Cancel();
            await uiTask;
            SyncSegmentsToUi(item, workers);
            UpdateUi(item, () =>
            {
                item.DownloadedBytes = Interlocked.Read(ref globalDownloaded);
            });
        }
    }

    private async Task RunSegmentWorkerAsync(
        DownloadItem item,
        SafeFileHandle fileHandle,
        SegmentWorkerState worker,
        List<SegmentWorkerState> allWorkers,
        IReadOnlyList<string> validMirrors,
        Action<long> reportBytes,
        CancellationToken ct)
    {
        var sources = new List<string> { item.Url };
        foreach (var m in validMirrors)
        {
            if (!string.IsNullOrWhiteSpace(m) && !sources.Contains(m, StringComparer.OrdinalIgnoreCase))
                sources.Add(m);
        }
        int sourceIdx = worker.Index % sources.Count;
        int retryCount = 0;

        while (!ct.IsCancellationRequested)
        {
            long reqStart;
            long reqEnd;
            lock (worker.Sync)
            {
                reqStart = worker.CurrentOffset;
                reqEnd = worker.EndByte;
                if (reqStart > reqEnd)
                {
                    worker.IsDone = true;
                    worker.CurrentSpeedBps = 0;
                    worker.StateText = "Complete";
                }
            }

            if (worker.IsDone)
            {
                // Work-Stealing: find slowest worker with > 512 KB left
                if (!TryStealWork(worker, allWorkers, item))
                    return;
                continue;
            }

            string activeUrl = sources[sourceIdx % sources.Count];
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, activeUrl)
                {
                    Version = HttpVersion.Version11,
                    VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
                };
                ApplyBrowserHeaders(req, item);
                req.Headers.Range = new RangeHeaderValue(reqStart, reqEnd);

                using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                sendCts.CancelAfter(TimeSpan.FromSeconds(30));
                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, sendCts.Token);
                if (HostPolicyHelper.GetCongestionDelay(resp, retryCount + 1) is TimeSpan congestionDelay)
                {
                    lock (worker.Sync)
                    {
                        worker.StateText = $"HTTP {(int)resp.StatusCode} backoff ({congestionDelay.TotalSeconds:0}s)...";
                    }
                    await Task.Delay(congestionDelay, ct);
                    throw new HttpRequestException($"Server congestion HTTP {(int)resp.StatusCode}");
                }
                if (resp.StatusCode == HttpStatusCode.OK && reqStart > 0)
                {
                    throw new InvalidOperationException("Server ignored Range header and returned 200 OK for a non-zero offset.");
                }
                if (resp.StatusCode != HttpStatusCode.PartialContent && resp.StatusCode != HttpStatusCode.OK)
                {
                    resp.EnsureSuccessStatusCode();
                }
                ThrowIfDisguisedErrorPage(resp, item);

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                byte[] buffer = new byte[262_144]; // 256 KB buffer per segment
                var lastSpeedCheck = DateTime.UtcNow;
                long bytesInWindow = 0;

                while (!ct.IsCancellationRequested)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(TimeSpan.FromSeconds(20));
                    int read = await stream.ReadAsync(buffer, readCts.Token);
                    if (read == 0) break;
                    retryCount = 0;

                    await _limiter.ThrottleAsync(read, ct);

                    long writeOffset;
                    int bytesToWrite;

                    lock (worker.Sync)
                    {
                        long remaining = worker.EndByte - worker.CurrentOffset + 1;
                        if (remaining <= 0)
                        {
                            worker.IsDone = true;
                            break;
                        }
                        bytesToWrite = (int)Math.Min(read, remaining);
                        writeOffset = worker.CurrentOffset;
                        worker.StateText = sources.Count > 1 ? $"Mirror #{(sourceIdx % sources.Count) + 1}" : "Receiving data...";
                    }

                    await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesToWrite), writeOffset, ct);

                    bool stolenEndReached = false;
                    lock (worker.Sync)
                    {
                        worker.DownloadedBytes += bytesToWrite;
                        worker.LastDataUtc = DateTime.UtcNow;
                        if (worker.CurrentOffset > worker.EndByte)
                        {
                            worker.IsDone = true;
                            stolenEndReached = true;
                        }
                    }

                    reportBytes(bytesToWrite);

                    bytesInWindow += bytesToWrite;
                    var now = DateTime.UtcNow;
                    double elapsed = (now - lastSpeedCheck).TotalSeconds;
                    if (elapsed >= 0.4)
                    {
                        lock (worker.Sync)
                        {
                            worker.CurrentSpeedBps = bytesInWindow / elapsed;
                        }
                        bytesInWindow = 0;
                        lastSpeedCheck = now;
                    }

                    if (stolenEndReached)
                        break;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested
                && (sources.Count > 1 || retryCount < 10)
                && !(sources.Count == 1 && IsPermanentFailure(ex)))
            {
                retryCount++;
                lock (worker.Sync)
                {
                    worker.CurrentSpeedBps = 0;
                }
                if (sources.Count > 1)
                {
                    sourceIdx = (sourceIdx + 1) % sources.Count;
                    lock (worker.Sync)
                    {
                        worker.StateText = $"Fallback -> Source #{sourceIdx + 1}";
                    }
                    await Task.Delay(250, ct);
                }
                else
                {
                    int backoffMs = Math.Min(5000, 500 * retryCount);
                    lock (worker.Sync)
                    {
                        worker.StateText = $"Retrying ({retryCount}/10)...";
                    }
                    await Task.Delay(backoffMs, ct);
                }
            }
        }
    }

    private static bool TryStealWork(SegmentWorkerState thief, List<SegmentWorkerState> allWorkers, DownloadItem item)
    {
        const long minStealBytes = 524_288; // 512 KB minimum remaining to split
        List<SegmentWorkerState> snapshot;
        lock (allWorkers)
        {
            snapshot = allWorkers.ToList();
        }

        SegmentWorkerState? victim = null;
        double maxEstimatedSeconds = 0;

        foreach (var candidate in snapshot)
        {
            if (ReferenceEquals(candidate, thief)) continue;
            lock (candidate.Sync)
            {
                if (!candidate.IsDone && candidate.RemainingBytes >= minStealBytes * 2)
                {
                    double speed = Math.Max(candidate.CurrentSpeedBps, 1024.0);
                    double estSeconds = candidate.RemainingBytes / speed;
                    if (estSeconds > maxEstimatedSeconds)
                    {
                        maxEstimatedSeconds = estSeconds;
                        victim = candidate;
                    }
                }
            }
        }

        if (victim is null)
            return false;

        lock (victim.Sync)
        {
            long rem = victim.RemainingBytes;
            if (victim.IsDone || rem < minStealBytes * 2)
                return false;

            long splitPoint = victim.CurrentOffset + (rem / 2);
            long stolenEnd = victim.EndByte;
            victim.EndByte = splitPoint - 1;

            long oldStart, oldEnd, oldDownloaded;
            lock (thief.Sync)
            {
                oldStart = thief.StartByte;
                oldEnd = thief.EndByte;
                oldDownloaded = thief.DownloadedBytes;

                thief.StartByte = splitPoint;
                thief.EndByte = stolenEnd;
                thief.DownloadedBytes = 0;
                thief.IsDone = false;
                thief.LastDataUtc = DateTime.UtcNow;
                thief.StateText = $"Stealing from #{victim.Index}";
            }

            if (oldDownloaded > 0)
            {
                lock (allWorkers)
                {
                    allWorkers.Add(new SegmentWorkerState
                    {
                        Index = allWorkers.Count + 1,
                        StartByte = oldStart,
                        EndByte = oldEnd,
                        DownloadedBytes = oldDownloaded,
                        IsDone = true,
                        StateText = "Complete"
                    });
                }
            }

            return true;
        }
    }

    private void ApplyBrowserHeaders(HttpRequestMessage req, DownloadItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Referrer) && Uri.TryCreate(item.Referrer, UriKind.Absolute, out var refUri))
            req.Headers.Referrer = refUri;

        if (!string.IsNullOrWhiteSpace(item.UserAgent))
            req.Headers.UserAgent.TryParseAdd(item.UserAgent);

        if (!string.IsNullOrWhiteSpace(item.CookiesHeader))
        {
            req.Headers.TryAddWithoutValidation("Cookie", item.CookiesHeader);
        }
        else if (!string.IsNullOrWhiteSpace(_options.CookiesFilePath) &&
                 req.RequestUri is not null &&
                 File.Exists(_options.CookiesFilePath))
        {
            var entries = CookieJarService.LoadFromFile(_options.CookiesFilePath);
            string jarHeader = CookieJarService.BuildCookieHeader(entries, req.RequestUri);
            if (!string.IsNullOrWhiteSpace(jarHeader))
                req.Headers.TryAddWithoutValidation("Cookie", jarHeader);
        }
    }

    /// <summary>
    /// A permanent failure (404/403/401/410/451, or a confirmed disguised error page) should not
    /// be retried with backoff on a single-source download — doing so just wastes 10 attempts for
    /// a result that will never change. Learned from Cyberdrop-DL's retry=True/False error
    /// classification: errors are explicitly tagged retryable or not, instead of retrying everything.
    /// </summary>
    private static bool IsPermanentFailure(Exception ex)
    {
        if (ex is DisguisedErrorPageException) return true;
        if (ex is HttpRequestException hre && hre.StatusCode is HttpStatusCode code)
        {
            return code is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                or HttpStatusCode.Gone or (HttpStatusCode)451;
        }
        return false;
    }

    private sealed class DisguisedErrorPageException(string message) : Exception(message);

    /// <summary>
    /// Some hosts return HTTP 200/206 with an HTML or plain-text "file removed"/maintenance page
    /// instead of a real error status. Without this check the engine would happily save that page
    /// as if it were the requested binary. Mirrors Cyberdrop-DL's Content-Type validation.
    /// </summary>
    private static void ThrowIfDisguisedErrorPage(HttpResponseMessage resp, DownloadItem item)
    {
        string? mediaType = resp.Content.Headers.ContentType?.MediaType;
        if (string.IsNullOrEmpty(mediaType)) return;
        if (!mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) &&
            !mediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase))
            return;

        string ext = Path.GetExtension(item.FileName).TrimStart('.').ToLowerInvariant();
        if (ext is "" or "html" or "htm" or "txt")
            return;

        throw new DisguisedErrorPageException(
            $"Server returned {mediaType} instead of the expected \"{ext}\" file — likely an error/placeholder page, not the real content.");
    }

    private sealed record ProbeResult(
        HttpStatusCode StatusCode,
        long TotalBytes,
        bool AcceptRanges,
        string? ETag,
        string? LastModified,
        string? ContentDisposition,
        string FinalUrl);

    private async Task<ProbeResult> ProbeUrlAsync(DownloadItem item, CancellationToken ct, string? overrideUrl = null)
    {
        string url = overrideUrl ?? item.Url;
        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, url)
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
            };
            ApplyBrowserHeaders(headReq, item);
            using var headResp = await _httpClient.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct);
            if (headResp.IsSuccessStatusCode)
            {
                long len = headResp.Content.Headers.ContentLength ?? -1;
                bool ranges = headResp.Headers.AcceptRanges.Contains("bytes");
                string? etag = headResp.Headers.ETag?.Tag;
                string? lm = headResp.Content.Headers.LastModified?.ToString("R");
                string? cd = headResp.Content.Headers.ContentDisposition?.ToString();
                string finalUrl = headResp.RequestMessage?.RequestUri?.AbsoluteUri ?? url;
                return new ProbeResult(headResp.StatusCode, len, ranges, etag, lm, cd, finalUrl);
            }
        }
        catch
        {
            // Fallback to Range GET 0-0
        }

        using var getReq = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        ApplyBrowserHeaders(getReq, item);
        getReq.Headers.Range = new RangeHeaderValue(0, 0);
        using var getResp = await _httpClient.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, ct);
        getResp.EnsureSuccessStatusCode();

        bool acceptRanges = getResp.StatusCode == HttpStatusCode.PartialContent || getResp.Headers.AcceptRanges.Contains("bytes");
        long total = getResp.Content.Headers.ContentRange?.Length
                     ?? getResp.Content.Headers.ContentLength
                     ?? -1;
        return new ProbeResult(
            getResp.StatusCode,
            total,
            acceptRanges,
            getResp.Headers.ETag?.Tag,
            getResp.Content.Headers.LastModified?.ToString("R"),
            getResp.Content.Headers.ContentDisposition?.ToString(),
            getResp.RequestMessage?.RequestUri?.AbsoluteUri ?? url);
    }

    private static string GetPartPath(DownloadItem item) => item.SavePath + ".shielddm.part";

    private static string GetUniqueFilePath(string desiredPath)
    {
        if (!File.Exists(desiredPath)) return desiredPath;
        string dir = Path.GetDirectoryName(desiredPath) ?? "";
        string name = Path.GetFileNameWithoutExtension(desiredPath);
        string ext = Path.GetExtension(desiredPath);
        for (int i = 1; i < 1000; i++)
        {
            string candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
        return desiredPath;
    }

    private static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void SyncSegmentsToUi(DownloadItem item, List<SegmentWorkerState> workers)
    {
        var snapshots = CaptureSegmentSnapshots(workers);
        UpdateUi(item, () => ApplySegmentSnapshotsToUi(item, snapshots));
    }

    private static void ApplySegmentSnapshotsToUi(DownloadItem item, IReadOnlyList<SegmentSnapshot> snapshots)
    {
        if (item.Segments.Count > snapshots.Count)
        {
            item.Segments.Clear();
        }

        for (int i = 0; i < snapshots.Count; i++)
        {
            var s = snapshots[i];
            string speedDisplay = s.IsDone ? "0 B/s" : $"{DownloadItem.FormatBytes((long)s.SpeedBps)}/s";
            if (i < item.Segments.Count)
            {
                var seg = item.Segments[i];
                seg.StartByte = s.StartByte;
                seg.EndByte = s.EndByte;
                seg.DownloadedBytes = s.DownloadedBytes;
                seg.StateText = s.StateText;
                seg.SpeedDisplay = speedDisplay;
            }
            else
            {
                item.Segments.Add(new DownloadSegment
                {
                    Index = s.Index,
                    StartByte = s.StartByte,
                    EndByte = s.EndByte,
                    DownloadedBytes = s.DownloadedBytes,
                    SpeedDisplay = speedDisplay,
                    StateText = s.StateText
                });
            }
        }
    }

    private static void UpdateUi(DownloadItem item, Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private void Log(DownloadItem item, string message)
    {
        string stamped = $"[{DateTime.Now:HH:mm:ss}] {message}";
        UpdateUi(item, () =>
        {
            item.LatestLog = stamped;
            item.SecurityLogs.Add(stamped);
        });
        _db.AddSecurityLog(item.Id, stamped);
        ProcessLogService.Append(
            ProcessLogService.GetOrCreateLogFile(_paths, "Downloads", item.Id.ToString(),
                () => $"{item.FileName}_{item.Id:N}"),
            message);
    }

    private static string FormatEta(double seconds)
    {
        if (seconds < 0 || double.IsInfinity(seconds) || double.IsNaN(seconds)) return "-";
        if (seconds < 60) return $"{Math.Max(1, (int)seconds)} sec";
        if (seconds < 3600) return $"{(int)(seconds / 60)}m {(int)(seconds % 60)}s";
        return $"{(int)(seconds / 3600)}h {(int)((seconds % 3600) / 60)}m";
    }

    public void Dispose()
    {
        PauseAll();
        _urlReputation.Dispose();
        _dohResolver.Dispose();
        _httpClient.Dispose();
    }
}
