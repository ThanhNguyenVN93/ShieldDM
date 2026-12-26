using System.Collections.Concurrent;
using Avalonia.Threading;
using MonoTorrent;
using MonoTorrent.Client;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Real BitTorrent / Magnet download engine powered by MonoTorrent 3.x.
/// Supports magnet links, .torrent files, live Seeds/Peers/Speed telemetry,
/// bandwidth limiting, and post-download AV scanning of downloaded files.
/// </summary>
public sealed class TorrentDownloadEngine : IDisposable
{
    private readonly AppPathsService _paths;
    private readonly DatabaseService _db;
    private readonly AppOptions _options;
    private readonly ConcurrentDictionary<Guid, TorrentManager> _managers = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _monitors = new();
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private ClientEngine? _engine;

    public event Action<DownloadItem, IReadOnlyList<string>>? TorrentCompleted;

    public TorrentDownloadEngine(AppPathsService paths, DatabaseService db, AppOptions options)
    {
        _paths = paths;
        _db = db;
        _options = options;
    }

    public bool IsRunning(Guid id) =>
        _managers.TryGetValue(id, out var m) &&
        m.State is TorrentState.Downloading or TorrentState.Metadata or TorrentState.Hashing;

    private async Task<ClientEngine> GetEngineAsync()
    {
        if (_engine is not null) return _engine;

        await _initLock.WaitAsync();
        try
        {
            if (_engine is not null) return _engine;

            string cacheDir = Path.Combine(_paths.DataDirectory, "TorrentCache");
            Directory.CreateDirectory(cacheDir);

            var builder = new EngineSettingsBuilder
            {
                CacheDirectory = cacheDir,
                AllowPortForwarding = true,
                AutoSaveLoadFastResume = true,
                MaximumDownloadRate = _options.SpeedLimitKbPerSec > 0 ? _options.SpeedLimitKbPerSec * 1024 : 0
            };

            _engine = new ClientEngine(builder.ToSettings());
            return _engine;
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task StartOrResumeAsync(DownloadItem item)
    {
        if (IsRunning(item.Id)) return;

        try
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Downloading;
                item.TimeLeftDisplay = "Connecting peers...";
                item.TransferRateDisplay = "-";
            });

            var engine = await GetEngineAsync();
            string saveDir = Path.GetDirectoryName(item.SavePath) is { Length: > 0 } dir
                ? dir
                : _options.DefaultSaveFolder;
            Directory.CreateDirectory(saveDir);

            if (!_managers.TryGetValue(item.Id, out var manager))
            {
                if (item.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
                {
                    var magnet = MagnetLink.Parse(item.Url);
                    manager = await engine.AddAsync(magnet, saveDir);
                }
                else if (File.Exists(item.Url))
                {
                    var torrent = await Torrent.LoadAsync(item.Url);
                    manager = await engine.AddAsync(torrent, saveDir);
                }
                else if (item.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         item.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");
                    byte[] torrentBytes = await http.GetByteArrayAsync(item.Url);
                    var torrent = Torrent.Load(torrentBytes);
                    manager = await engine.AddAsync(torrent, saveDir);
                }
                else
                {
                    throw new InvalidOperationException("Unsupported torrent source (expected magnet:? link or local .torrent file).");
                }

                _managers[item.Id] = manager;
            }

            await manager.StartAsync();
            Log(item, $"MonoTorrent started ({(item.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? "Magnet/DHT" : ".torrent")})");
            StartMonitorLoop(item, manager);
        }
        catch (Exception ex)
        {
            UpdateUi(item, () =>
            {
                item.State = DownloadState.Error;
                item.TransferRateDisplay = "-";
                item.TimeLeftDisplay = "-";
                Log(item, $"Torrent error: {ex.Message}");
            });
            _db.UpsertDownload(item);
        }
    }

    private void StartMonitorLoop(DownloadItem item, TorrentManager manager)
    {
        if (_monitors.TryRemove(item.Id, out var oldCts))
        {
            oldCts.Cancel();
            oldCts.Dispose();
        }

        var cts = new CancellationTokenSource();
        _monitors[item.Id] = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(800, ct);

                    if (_engine is not null)
                    {
                        int desiredLimit = _options.SpeedLimitKbPerSec > 0 ? _options.SpeedLimitKbPerSec * 1024 : 0;
                        if (_engine.Settings.MaximumDownloadRate != desiredLimit)
                        {
                            var updated = new EngineSettingsBuilder(_engine.Settings) { MaximumDownloadRate = desiredLimit }.ToSettings();
                            await _engine.UpdateSettingsAsync(updated);
                        }
                    }

                    long totalBytes = manager.Torrent?.Size ?? item.TotalBytes;
                    long downloaded = totalBytes > 0 ? (long)(totalBytes * (manager.Progress / 100.0)) : 0;
                    double speedBps = manager.Monitor.DownloadRate;
                    int seeds = manager.Peers.Seeds;
                    int peers = manager.Peers.Leechs;
                    string? torrentName = manager.Torrent?.Name;

                    string eta = "-";
                    if (speedBps > 0 && totalBytes > downloaded)
                    {
                        double secs = (totalBytes - downloaded) / speedBps;
                        eta = DownloadItem.FormatEta(secs);
                    }
                    else if (manager.State == TorrentState.Metadata)
                    {
                        eta = "Fetching metadata...";
                    }

                    UpdateUi(item, () =>
                    {
                        if (!string.IsNullOrWhiteSpace(torrentName) && item.FileName != torrentName)
                            item.FileName = FileNameSanitizer.Sanitize(torrentName, item.FileName);

                        item.TotalBytes = totalBytes;
                        item.DownloadedBytes = downloaded;
                        item.SpeedBytesPerSec = speedBps;
                        string rateText = speedBps > 0 ? $"{DownloadItem.FormatBytes((long)speedBps)}/s" : "0 KB/s";
                        item.TransferRateDisplay = $"{rateText} · {seeds}S/{peers}P";
                        item.TimeLeftDisplay = eta;
                        item.Seeds = seeds;
                        item.Peers = peers;
                    });

                    if (manager.Complete || manager.State == TorrentState.Seeding)
                    {
                        await manager.StopAsync();

                        var files = manager.Files.Select(f => f.FullPath).Where(File.Exists).ToList();
                        string primaryPath = files.FirstOrDefault() ?? item.SavePath;

                        UpdateUi(item, () =>
                        {
                            item.SavePath = primaryPath;
                            item.DownloadedBytes = item.TotalBytes;
                            item.SpeedBytesPerSec = 0;
                            item.TransferRateDisplay = "-";
                            item.TimeLeftDisplay = "-";
                            item.State = DownloadState.Complete;
                            Log(item, $"Torrent complete ({files.Count} file(s)) -> queuing AV scan...");
                        });

                        _db.UpsertDownload(item);
                        TorrentCompleted?.Invoke(item, files);
                        break;
                    }

                    if (manager.State is TorrentState.Error or TorrentState.Stopped or TorrentState.Paused)
                    {
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Normal pause/cancel
            }
            catch (Exception ex)
            {
                Log(item, $"Torrent monitor error: {ex.Message}");
            }
        }, ct);
    }

    public async void Pause(Guid id)
    {
        if (_monitors.TryRemove(id, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }

        if (_managers.TryGetValue(id, out var manager))
        {
            try { await manager.PauseAsync(); } catch { }
        }
    }

    public void PauseAll()
    {
        foreach (var id in _managers.Keys.ToList())
            Pause(id);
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
            ProcessLogService.GetOrCreateLogFile(_paths, "Torrent", item.Id.ToString(),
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
        foreach (var cts in _monitors.Values)
        {
            try { cts.Cancel(); cts.Dispose(); } catch { }
        }
        _monitors.Clear();
        _engine?.Dispose();
        _initLock.Dispose();
    }
}
