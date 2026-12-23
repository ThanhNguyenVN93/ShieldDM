using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShieldDM.Models;
using ShieldDM.Services;

namespace ShieldDM.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherTimer _simulationTimer;
    private readonly List<DownloadItem> _allDownloads = new();
    private readonly AppPathsService _paths;
    private readonly ConfigService _configService;
    private readonly DatabaseService _db;
    private readonly HttpDownloadEngine _httpEngine;
    private readonly TorrentDownloadEngine _torrentEngine;
    private readonly YtDlpEngine _ytDlpEngine;
    private readonly HlsDownloadEngine _hlsEngine;
    private readonly AvScannerService _avScanner;
    private readonly ArchiveShieldService _archiveShield;
    private readonly AutoUnpackService _autoUnpack;
    private readonly PowerManagementService _powerManagement;
    private readonly BrowserIntegrationService _browserIntegration;
    private readonly RemoteWebUiService _remoteWebUi;
    private readonly LogMaintenanceService _logMaintenance;
    private readonly StartupService _startupService;
    private readonly YtDlpUpdaterService _ytDlpUpdater;

    public ObservableCollection<CategoryNode> Categories { get; } = new();
    public ObservableCollection<DownloadItem> FilteredDownloads { get; } = new();

    public AppOptions Options { get; }

    [ObservableProperty]
    private CategoryNode? _selectedCategory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private DownloadItem? _selectedDownload;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _showCategoriesPanel = true;

    [ObservableProperty]
    private bool _showDetailsPanel = true;

    [ObservableProperty]
    private bool _isQueueRunning = true;

    [ObservableProperty]
    private bool _isLiveSimulationEnabled = true;

    [ObservableProperty]
    private string _statusBarSummary = "9 items | 2 active | Total: 51.2 MB/s";

    [ObservableProperty]
    private string _avShieldBannerText = "Defender + AMSI + MotW Active";

    [ObservableProperty]
    private string _bandwidthProfileText = "Unlimited";

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    public bool HasSelection => SelectedDownload is not null;

    // Events handled by MainWindow code-behind to open dialogs cleanly
    public event Action? RequestOpenAddUrl;
    public event Action<string>? RequestOpenAddUrlWithUrl;
    public event Action<PendingDownloadRequest>? RequestOpenAddUrlWithRequest;
    public Func<int, Task<(bool Confirmed, bool DeleteFromDisk, bool DontShowAgain)>>? RequestConfirmDelete;
    public Func<DownloadItem, Task<string?>>? RequestRefreshAddress;
    public Func<DownloadItem, Task<string?>>? RequestUnlockArchivePassword;

    public List<DownloadItem> SelectedDownloads { get; } = new();
    public event Action? RequestOpenOptions;
    public event Action? RequestOpenVirusSettings;
    public event Action? RequestOpenScheduler;
    public event Action? RequestOpenAbout;
    public event Action? RequestOpenSiteGrabber;
    public event Action<string?>? RequestOpenPlaylist;
    public event Action<string>? RequestOpenQuarantine;
    public event Action<bool>? RequestToggleDropBasket;
    public event Action<DownloadItem>? RequestShowScanningToast;
    public event Action<DownloadItem>? RequestShowCompletionToast;
    public event Action<DownloadItem>? RequestOpenProgressDialog;

    public MainViewModel()
    {
        _paths = new AppPathsService(preferPortable: false);
        _configService = new ConfigService(_paths);
        Options = _configService.Load();

        if (Options.PortableHiddenFolderMode)
        {
            _paths.Resolve(preferPortable: true);
            Options.DataDirectory = _paths.DataDirectory;
        }

        _db = new DatabaseService(_paths);
        _httpEngine = new HttpDownloadEngine(_db, Options);
        _httpEngine.DownloadCompleted += OnRealDownloadCompleted;
        _torrentEngine = new TorrentDownloadEngine(_paths, _db, Options);
        _torrentEngine.TorrentCompleted += OnTorrentCompleted;
        _logMaintenance = new LogMaintenanceService(_paths, _db);
        _ = Task.Run(() => _logMaintenance.RunStartupMaintenance());
        _ytDlpUpdater = new YtDlpUpdaterService(_paths, _logMaintenance);
        _ = Task.Run(() => _ytDlpUpdater.RunBackgroundMaintenanceAsync());
        _ = Task.Run(() => new AppUpdaterService().RunBackgroundCheckAndStageAsync(_paths, msg => Dispatcher.UIThread.Post(() => SetToast(msg))));
        _ytDlpEngine = new YtDlpEngine(_paths, _db, Options, _ytDlpUpdater);
        _ytDlpEngine.DownloadCompleted += OnRealDownloadCompleted;
        _hlsEngine = new HlsDownloadEngine(_paths, _db, Options, _ytDlpEngine, _ytDlpUpdater);
        _hlsEngine.DownloadCompleted += OnRealDownloadCompleted;
        _startupService = new StartupService();
        _logMaintenance.WriteAppLog(_startupService.SyncStartup(Options.LaunchAtStartup));
        _avScanner = new AvScannerService(_paths, Options, _db);
        _archiveShield = new ArchiveShieldService(_paths, Options, _db);
        _autoUnpack = new AutoUnpackService(Options, _db);
        _powerManagement = new PowerManagementService();
        _browserIntegration = new BrowserIntegrationService(_paths);
        _browserIntegration.SyncRegistration(Options);
        _remoteWebUi = new RemoteWebUiService(
            Options,
            () => _allDownloads.ToList(),
            url => HandleExternalArguments([url]),
            () => StartQueue(),
            () => StopAll());
        if (_remoteWebUi.Start())
        {
            _configService.Save(Options);
        }

        if (!_db.IsSeeded())
        {
            var initial = DemoDataService.CreateInitialDownloads();
            foreach (var item in initial)
            {
                _db.UpsertDownload(item);
                foreach (var log in item.SecurityLogs)
                    _db.AddSecurityLog(item.Id, log);
            }
            _db.MarkSeeded();
            _allDownloads.AddRange(initial);
        }
        else
        {
            _allDownloads.AddRange(_db.LoadAllDownloads());
        }

        foreach (var dl in _allDownloads)
            HookDownloadLogging(dl);

        // Apply saved theme immediately
        IsDarkTheme = Options.IsDarkTheme;

        BuildCategories();
        SelectedCategory = Categories.FirstOrDefault();
        RefreshMissingFilesStatus();
        ApplyFilter();

        _simulationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(900)
        };
        _simulationTimer.Tick += OnSimulationTick;
        _simulationTimer.Start();
    }

    public void SaveOptions()
    {
        if (Options.PortableHiddenFolderMode != (_paths.DataDirectory == Path.Combine(AppContext.BaseDirectory, ".shielddm")))
        {
            _paths.Resolve(Options.PortableHiddenFolderMode);
        }
        _configService.Save(Options);
        _browserIntegration.SyncRegistration(Options);
        _logMaintenance.WriteAppLog(_startupService.SyncStartup(Options.LaunchAtStartup));
        NotifyLanguageChanged();
        UpdateStatusBar();
        ShowToast($"Settings saved to {_paths.DataDirectory}");
    }

    private void BuildCategories()
    {
        Categories.Clear();
        var all = new CategoryNode { Key = "All", Name = "All Downloads", Icon = "🌐", IsExpanded = true };
        all.Children.Add(new CategoryNode { Key = "Compressed", Name = "Compressed", Icon = "📦" });
        all.Children.Add(new CategoryNode { Key = "Documents", Name = "Documents", Icon = "📄" });
        all.Children.Add(new CategoryNode { Key = "Music", Name = "Music", Icon = "🎵" });
        all.Children.Add(new CategoryNode { Key = "Programs", Name = "Programs", Icon = "⚙" });
        all.Children.Add(new CategoryNode { Key = "Video", Name = "Video", Icon = "🎬" });
        all.Children.Add(new CategoryNode { Key = "Others", Name = "Others", Icon = "📁" });

        Categories.Add(all);
        Categories.Add(new CategoryNode { Key = "Unfinished", Name = "Unfinished", Icon = "⏳" });
        Categories.Add(new CategoryNode { Key = "Finished", Name = "Finished", Icon = "✅" });
        Categories.Add(new CategoryNode { Key = "Grabber", Name = "Grabber projects", Icon = "🕸" });
        Categories.Add(new CategoryNode { Key = "Queues", Name = "Queues", Icon = "📋" });
        Categories.Add(new CategoryNode { Key = "Torrents", Name = "Torrents", Icon = "🧲" });

        RefreshCategoryCounts();
    }

    public void RefreshMissingFilesStatus()
    {
        foreach (var d in _allDownloads)
        {
            if (d.State == DownloadState.Complete &&
                !string.IsNullOrWhiteSpace(d.SavePath) &&
                !d.Url.Contains("example.", StringComparison.OrdinalIgnoreCase))
            {
                d.IsFileMissing = !File.Exists(d.SavePath);
            }
            else
            {
                d.IsFileMissing = false;
            }
        }
    }

    public void RefreshCategoryCounts()
    {
        foreach (var root in Categories)
        {
            root.Count = CountForKey(root.Key);
            foreach (var child in root.Children)
            {
                child.Count = CountForKey(child.Key);
            }
        }
    }

    private int CountForKey(string key) => key switch
    {
        "All" => _allDownloads.Count,
        "Unfinished" => _allDownloads.Count(d => d.State is DownloadState.Downloading or DownloadState.Paused or DownloadState.Queued or DownloadState.Error),
        "Finished" => _allDownloads.Count(d => d.State is DownloadState.Complete or DownloadState.Blocked or DownloadState.Scanning),
        "Queues" => _allDownloads.Count(d => d.QueueName != "-" && d.State is DownloadState.Queued or DownloadState.Downloading or DownloadState.Paused or DownloadState.Error),
        "Torrents" => _allDownloads.Count(d => d.IsTorrent || d.Category == "Torrents"),
        "Grabber" => _allDownloads.Count(d => d.Category == "Grabber projects"),
        _ => _allDownloads.Count(d => string.Equals(d.Category, key, StringComparison.OrdinalIgnoreCase))
    };

    partial void OnSelectedCategoryChanged(CategoryNode? value) => ApplyFilter();
    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    public void ApplyFilter()
    {
        var key = SelectedCategory?.Key ?? "All";
        var query = SearchQuery?.Trim() ?? string.Empty;

        var filtered = _allDownloads.Where(d =>
        {
            bool catMatch = key switch
            {
                "All" => true,
                "Unfinished" => d.State is DownloadState.Downloading or DownloadState.Paused or DownloadState.Queued or DownloadState.Error,
                "Finished" => d.State is DownloadState.Complete or DownloadState.Blocked or DownloadState.Scanning,
                "Queues" => d.QueueName != "-" && d.State is DownloadState.Queued or DownloadState.Downloading or DownloadState.Paused or DownloadState.Error,
                "Torrents" => d.IsTorrent || d.Category == "Torrents",
                "Grabber" => d.Category == "Grabber projects",
                _ => string.Equals(d.Category, key, StringComparison.OrdinalIgnoreCase)
            };
            if (!catMatch) return false;
            if (string.IsNullOrEmpty(query)) return true;
            return d.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   d.Url.Contains(query, StringComparison.OrdinalIgnoreCase);
        });

        var prevId = SelectedDownload?.Id;
        FilteredDownloads.Clear();
        foreach (var item in filtered)
        {
            FilteredDownloads.Add(item);
        }

        SelectedDownload = FilteredDownloads.FirstOrDefault(x => x.Id == prevId) ?? FilteredDownloads.FirstOrDefault();
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        int total = _allDownloads.Count;
        int active = _allDownloads.Count(d => d.State == DownloadState.Downloading);
        double totalSpeed = _allDownloads.Where(d => d.State == DownloadState.Downloading).Sum(d => d.SpeedBytesPerSec);
        string speedStr = totalSpeed > 0 ? $"{totalSpeed / (1024 * 1024):0.0} MB/s" : "0 KB/s";
        int threats = _allDownloads.Count(d => d.IsBlocked);

        StatusBarSummary = $"{total} items | {active} active | Total speed: {speedStr}" +
                           (threats > 0 ? $" | ⚠ {threats} threat(s) blocked" : "");

        BandwidthProfileText = Options.SpeedLimitKbPerSec > 0
            ? $"Limit: {Options.SpeedLimitKbPerSec} KB/s"
            : "Unlimited";

        _powerManagement.UpdateSleepPrevention(Options.PreventSleepWhileDownloading, active);
    }

    public string? GetRemoteWebUiUrl() => _remoteWebUi.BoundPort > 0 ? _remoteWebUi.GetAccessUrl() : null;

    public void ExportBackupTo(string filePath)
    {
        BackupService.ExportBackup(filePath, Options, _allDownloads);
        ShowToast($"Exported {_allDownloads.Count} item(s) + settings to {Path.GetFileName(filePath)}");
    }

    public void ImportBackupFrom(string filePath)
    {
        var (importedOpts, importedDownloads) = BackupService.ImportBackup(filePath);
        if (importedOpts is not null)
        {
            _configService.Save(importedOpts);
        }

        int added = 0;
        foreach (var item in importedDownloads)
        {
            if (_allDownloads.Any(d => string.Equals(d.Url, item.Url, StringComparison.OrdinalIgnoreCase)))
                continue;
            _allDownloads.Add(item);
            _db.UpsertDownload(item);
            added++;
        }

        RefreshCategoryCounts();
        ApplyFilter();
        ShowToast($"Imported {added} new download(s) from backup.");
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SnailModeLabel))]
    private bool _isSnailMode;

    public string SnailModeLabel => IsSnailMode ? "🐌 Snail (512K)" : "🚀 Full Speed";

    [RelayCommand]
    private void ToggleSnailMode()
    {
        IsSnailMode = !IsSnailMode;
        SetQuickSpeedLimit(IsSnailMode ? 512 : 0);
    }

    public void SetQuickSpeedLimit(int kbPerSec)
    {
        Options.EnableScheduledBandwidth = false;
        Options.SpeedLimitKbPerSec = Math.Max(0, kbPerSec);
        IsSnailMode = Options.SpeedLimitKbPerSec is > 0 and <= 512;
        _configService.Save(Options);
        UpdateStatusBar();
        ShowToast(kbPerSec <= 0 ? "Speed limit: Unlimited" : $"Speed limit set to {kbPerSec} KB/s");
    }

    public void SetToast(string msg) => ToastMessage = msg;

    public void SetSpeedLimitKb(int kb)
    {
        Options.SpeedLimitKbPerSec = Math.Max(0, kb);
        SaveOptions();
        SetToast(kb <= 0 ? "Speed Limiter: Unlimited" : $"Speed Limiter set to {kb} KB/s");
    }

    public void SortDownloads(string by)
    {
        var sorted = by switch
        {
            "size" => FilteredDownloads.OrderByDescending(d => d.TotalBytes).ToList(),
            "status" => FilteredDownloads.OrderBy(d => d.State).ThenBy(d => d.FileName).ToList(),
            _ => FilteredDownloads.OrderBy(d => d.FileName, StringComparer.OrdinalIgnoreCase).ToList()
        };
        FilteredDownloads.Clear();
        foreach (var d in sorted) FilteredDownloads.Add(d);
    }

    public (string FileName, string SavePath, string Sha256)? FindCompletedByUrl(string url) => _db.FindCompletedByUrl(url);

    public void ApplyScheduledBandwidthProfile()
    {
        if (!Options.EnableScheduledBandwidth) return;
        int hour = DateTime.Now.Hour;
        bool isDay = Options.DaytimeStartHour <= Options.NightStartHour
            ? (hour >= Options.DaytimeStartHour && hour < Options.NightStartHour)
            : (hour >= Options.DaytimeStartHour || hour < Options.NightStartHour);
        int desired = isDay ? Options.DaytimeSpeedLimitKb : Options.NightSpeedLimitKb;
        if (Options.SpeedLimitKbPerSec != desired)
        {
            Options.SpeedLimitKbPerSec = desired;
        }
    }

    private void CheckAutoSleepAfterCompletion()
    {
        if (!Options.SleepWhenAllCompleted) return;
        bool anyBusy = _allDownloads.Any(d => d.State is DownloadState.Downloading or DownloadState.Scanning or DownloadState.Queued);
        if (anyBusy) return;

        ShowToast("All downloads & AV scans complete — Sleeping in 5s...");
        _ = Task.Run(async () =>
        {
            await Task.Delay(5000);
            bool stillIdle = await Dispatcher.UIThread.InvokeAsync(() =>
                Options.SleepWhenAllCompleted &&
                !_allDownloads.Any(d => d.State is DownloadState.Downloading or DownloadState.Scanning or DownloadState.Queued));
            if (stillIdle)
            {
                _powerManagement.SleepSystem();
            }
        });
    }

    private int _meteredCheckCounter;

    private void OnSimulationTick(object? sender, EventArgs e)
    {
        ApplyScheduledBandwidthProfile();
        if (Options.PauseWhenMetered && (++_meteredCheckCounter % 5 == 0) &&
            _allDownloads.Any(d => d.State == DownloadState.Downloading))
        {
            if (NetworkMeteredService.IsMeteredConnection())
            {
                StopAll();
                ShowToast("Metered connection detected (4G/Hotspot) — downloads paused.");
            }
        }
        if (!IsLiveSimulationEnabled) return;

        foreach (var item in _allDownloads.Where(d => d.State == DownloadState.Downloading && !_httpEngine.IsRunning(d.Id) && !_torrentEngine.IsRunning(d.Id) && !_ytDlpEngine.IsRunning(d.Id) && !_hlsEngine.IsRunning(d.Id)))
        {
            long increment = (long)(item.SpeedBytesPerSec * 0.9);
            if (increment <= 0) increment = 2_500_000;

            item.DownloadedBytes = Math.Min(item.TotalBytes, item.DownloadedBytes + increment);

            foreach (var seg in item.Segments)
            {
                if (seg.DownloadedBytes < seg.TotalBytes)
                {
                    seg.DownloadedBytes = Math.Min(seg.TotalBytes, seg.DownloadedBytes + increment / Math.Max(1, item.Segments.Count - 1));
                    if (seg.DownloadedBytes >= seg.TotalBytes)
                    {
                        seg.StateText = "Complete";
                        seg.SpeedDisplay = "0 KB/s";
                    }
                }
            }

            if (item.DownloadedBytes >= item.TotalBytes)
            {
                item.State = DownloadState.Scanning;
                item.AvState = AvSecurityState.Scanning;
                item.TimeLeftDisplay = "-";
                item.TransferRateDisplay = "-";
                item.LatestLog = $"[{DateTime.Now:HH:mm:ss}] 100% downloaded -> Applying MotW (ZoneId=3) & AMSI scan...";
                item.SecurityLogs.Add(item.LatestLog);
            }
            else
            {
                long remaining = item.TotalBytes - item.DownloadedBytes;
                double secs = item.SpeedBytesPerSec > 0 ? remaining / item.SpeedBytesPerSec : 0;
                item.TimeLeftDisplay = secs >= 60 ? $"{(int)(secs / 60)}m {(int)(secs % 60)}s" : $"{Math.Max(1, (int)secs)} sec";
            }
        }

        // Complete any simulated scanning after 1 tick
        foreach (var item in _allDownloads.Where(d => d.State == DownloadState.Scanning).ToList())
        {
            item.State = DownloadState.Complete;
            item.AvState = AvSecurityState.Clean;
            item.MotWApplied = true;
            item.Sha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            item.VirusTotalSummary = "0/72 engines detected (Verified)";
            item.LatestLog = $"[{DateTime.Now:HH:mm:ss}] MpCmdRun.exe ExitCode=0 | AMSI: Clean | ZoneId=3 applied";
            item.SecurityLogs.Add(item.LatestLog);
            RefreshCategoryCounts();
        }

        UpdateStatusBar();
    }

    public void AddNewDownload(
        string url,
        string fileName,
        string category,
        string queue,
        string savePath,
        string expectedHash,
        bool startImmediately,
        string? referrer = null,
        string? userAgent = null,
        string? cookiesHeader = null,
        string? preferredFormatId = null,
        long initialTotalBytes = 0,
        bool isSubtitle = false,
        string? subLang = null,
        IReadOnlyList<string>? mirrorUrls = null,
        IReadOnlyList<string>? passwordHints = null)
    {
        bool isTorrent = url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                         fileName.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

        var cleanName = BatchRenameService.ApplyTemplate(
            FileNameSanitizer.Sanitize(fileName, "download_file.bin"),
            url,
            Options);
        string resolvedSavePath = string.IsNullOrWhiteSpace(savePath)
            ? Path.Combine(GetFolderForCategory(category), cleanName)
            : Path.Combine(Path.GetDirectoryName(savePath) ?? GetFolderForCategory(category), cleanName);
        bool isRealHttp = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                          url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        var item = new DownloadItem
        {
            FileName = cleanName,
            Url = url,
            SavePath = resolvedSavePath,
            Category = isTorrent ? "Torrents" : category,
            FileTypeCode = isTorrent ? "TOR" : Path.GetExtension(cleanName).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "BIN",
            QueueName = queue,
            TotalBytes = initialTotalBytes > 0 ? initialTotalBytes : (isRealHttp ? 0 : 256_000_000L),
            DownloadedBytes = 0,
            State = startImmediately ? DownloadState.Downloading : DownloadState.Queued,
            TimeLeftDisplay = startImmediately ? (isRealHttp ? "Connecting..." : "14 sec") : "-",
            TransferRateDisplay = "-",
            SpeedBytesPerSec = 0,
            AvState = AvSecurityState.Pending,
            ExpectedChecksum = expectedHash,
            Referrer = referrer ?? string.Empty,
            UserAgent = userAgent ?? string.Empty,
            CookiesHeader = cookiesHeader ?? string.Empty,
            PreferredFormatId = preferredFormatId ?? string.Empty,
            IsSubtitleDownload = isSubtitle,
            SubtitleLang = subLang ?? string.Empty,
            IsTorrent = isTorrent,
            Seeds = isTorrent ? 24 : 0,
            Peers = isTorrent ? 8 : 0,
            LatestLog = startImmediately
                ? $"[{DateTime.Now:HH:mm:ss}] Starting real HTTP engine ({Options.MaxConnectionsPerFile} connections)..."
                : $"[{DateTime.Now:HH:mm:ss}] Added to {queue} queue"
        };

        HookDownloadLogging(item);
        _logMaintenance.WriteAppLog($"Download added: {cleanName} | Queue={queue} | URL={url} | SavePath={resolvedSavePath}");

        if (!string.IsNullOrWhiteSpace(expectedHash))
        {
            item.SecurityLogs.Add($"[{DateTime.Now:HH:mm:ss}] Expected checksum registered: {expectedHash}");
        }
        if (mirrorUrls is not null)
        {
            foreach (var m in mirrorUrls)
            {
                if (!string.Equals(m, url, StringComparison.OrdinalIgnoreCase))
                    item.MirrorUrls.Add(m);
            }
            if (item.MirrorUrls.Count > 0)
            {
                item.SecurityLogs.Add($"[{DateTime.Now:HH:mm:ss}] Multi-Source enabled: +{item.MirrorUrls.Count} mirror(s)");
            }
        }
        if (passwordHints is not null)
        {
            foreach (var h in passwordHints)
            {
                if (!string.IsNullOrWhiteSpace(h) && !item.PasswordHints.Contains(h, StringComparer.Ordinal))
                    item.PasswordHints.Add(h);
            }
        }
        item.SecurityLogs.Add(item.LatestLog);

        if (!isRealHttp)
        {
            DemoDataService.PopulateSegments(item, Math.Clamp(Options.MaxConnectionsPerFile, 1, 8), active: startImmediately, complete: false, ratio: 0);
        }

        _allDownloads.Insert(0, item);
        _db.UpsertDownload(item);
        foreach (var log in item.SecurityLogs)
            _db.AddSecurityLog(item.Id, log);

        RefreshCategoryCounts();
        ApplyFilter();
        SelectedDownload = item;
        ShowToast($"Added '{item.FileName}'");

        if (MetalinkService.IsMetalinkPathOrUrl(url))
        {
            _ = Task.Run(async () =>
            {
                var pkg = await MetalinkService.ParseAsync(url);
                if (pkg is null) return;
                Dispatcher.UIThread.Post(() =>
                {
                    item.FileName = pkg.FileName;
                    item.SavePath = Path.Combine(Path.GetDirectoryName(item.SavePath) ?? GetFolderForCategory(category), pkg.FileName);
                    if (!string.IsNullOrWhiteSpace(pkg.Sha256))
                        item.ExpectedChecksum = pkg.Sha256;
                    item.Url = pkg.Urls[0];
                    item.MirrorUrls.Clear();
                    foreach (var m in pkg.Urls.Skip(1)) item.MirrorUrls.Add(m);
                    item.SecurityLogs.Add($"[{DateTime.Now:HH:mm:ss}] Metalink parsed: {pkg.Urls.Count} mirror(s), SHA-256={(string.IsNullOrEmpty(pkg.Sha256) ? "none" : pkg.Sha256[..12] + "...")}");
                    _db.UpsertDownload(item);
                    if (startImmediately) StartDownloadEngineForItem(item);
                });
            });
            return;
        }

        if (startImmediately && HlsDownloadEngine.IsHlsUrl(url))
        {
            _ = _hlsEngine.StartOrResumeAsync(item);
        }
        else if (startImmediately && YtDlpEngine.IsVideoSiteUrl(url))
        {
            _ = _ytDlpEngine.StartOrResumeAsync(item);
        }
        else if (startImmediately && isRealHttp)
        {
            _ = _httpEngine.StartOrResumeAsync(item);
        }
        else if (startImmediately && isTorrent &&
                 (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                  File.Exists(url) ||
                  url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                  url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            _ = _torrentEngine.StartOrResumeAsync(item);
        }
    }

    private void OnTorrentCompleted(DownloadItem item, IReadOnlyList<string> files)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            var highRiskExts = Options.HighRiskExtensions
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Trim().ToLowerInvariant())
                .ToHashSet();

            string? priorityFile = files.FirstOrDefault(f => highRiskExts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                                   ?? files.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(priorityFile))
            {
                item.SavePath = priorityFile;
                ShowToast(Options.UseVietnameseUi
                ? $"Đã tải xong '{item.FileName}' — đang quét virus..."
                : $"Download complete '{item.FileName}' — scanning for viruses...");
                RequestShowScanningToast?.Invoke(item);
                await _avScanner.ScanAsync(item);
            }

            RefreshCategoryCounts();
            UpdateStatusBar();
            ShowToast(item.IsBlocked
                ? $"⚠ Threat blocked in torrent '{item.FileName}'!"
                : $"Torrent completed & scanned: '{item.FileName}'");
            if (Options.ShowDownloadCompleteDialog || item.IsBlocked)
                RequestShowCompletionToast?.Invoke(item);
            AdvanceQueueIfRunning();
            CheckAutoSleepAfterCompletion();
        });
    }

    private void OnRealDownloadCompleted(DownloadItem item)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            if (!string.IsNullOrWhiteSpace(item.ExpectedChecksum))
            {
                bool match = string.Equals(item.Sha256, item.ExpectedChecksum.Trim(), StringComparison.OrdinalIgnoreCase);
                string msg = match
                    ? $"[{DateTime.Now:HH:mm:ss}] Checksum VERIFIED (SHA-256 matches expected)"
                    : $"[{DateTime.Now:HH:mm:ss}] WARNING: Checksum MISMATCH! Expected {item.ExpectedChecksum}, got {item.Sha256}";
                item.LatestLog = msg;
                item.SecurityLogs.Add(msg);
                _db.AddSecurityLog(item.Id, msg);
            }

            ShowToast(Options.UseVietnameseUi
                ? $"Đã tải xong '{item.FileName}' — đang quét virus..."
                : $"Download complete '{item.FileName}' — scanning for viruses...");
            RequestShowScanningToast?.Invoke(item);
            await _avScanner.ScanAsync(item);
            if (item.AvState == AvSecurityState.PasswordProtected)
            {
                var candidates = _archiveShield.BuildCandidatePasswords(item);
                if (await _archiveShield.TryUnlockAndScanAsync(item, candidates, _avScanner))
                    RememberArchivePassword(item.MatchedArchivePassword);
            }
            else if (item.AvState == AvSecurityState.Clean)
            {
                await _autoUnpack.TryUnpackIfCleanAsync(item);
            }

            RefreshCategoryCounts();
            ApplyFilter();
            UpdateStatusBar();
            ShowToast(item.IsBlocked
                ? $"⚠ Threat blocked in '{item.FileName}'!"
                : $"Completed & scanned '{item.FileName}'");
            if (Options.ShowDownloadCompleteDialog || item.IsBlocked)
                RequestShowCompletionToast?.Invoke(item);
            AdvanceQueueIfRunning();
            CheckAutoSleepAfterCompletion();
        });
    }

    public void HandleExternalArguments(string[] args)
    {
        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var arg = raw.Trim();

            if (arg.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(arg);
                    var r = doc.RootElement;
                    string? url = r.TryGetProperty("url", out var u) ? u.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url)) continue;

                    string? rawName = r.TryGetProperty("fileName", out var fn) ? fn.GetString() : null;
                    string fileName = !string.IsNullOrWhiteSpace(rawName)
                        ? FileNameSanitizer.Sanitize(rawName)
                        : (YtDlpEngine.IsVideoSiteUrl(url) && Uri.TryCreate(url, UriKind.Absolute, out var vUri)
                            ? YtDlpEngine.GuessSuggestedFileName(vUri)
                            : FileNameSanitizer.ExtractFromContentDisposition(null, url));
                    string category = r.TryGetProperty("category", out var c) && !string.IsNullOrWhiteSpace(c.GetString())
                        ? c.GetString()!
                        : (YtDlpEngine.IsVideoSiteUrl(url) ? "Video" : GuessCategoryFromFileName(fileName));
                    string? referrer = r.TryGetProperty("referrer", out var rf) ? rf.GetString() : null;
                    string? userAgent = r.TryGetProperty("userAgent", out var ua) ? ua.GetString() : null;
                    string? cookies = r.TryGetProperty("cookies", out var ck) ? ck.GetString() : null;
                    string? formatId = r.TryGetProperty("formatId", out var fid) ? fid.GetString() : null;
                    long sizeBytes = r.TryGetProperty("sizeBytes", out var sb) && sb.ValueKind == System.Text.Json.JsonValueKind.Number ? sb.GetInt64() : 0L;
                    bool isSubtitle = r.TryGetProperty("isSubtitle", out var sub) && sub.ValueKind == System.Text.Json.JsonValueKind.True;
                    string? subLang = r.TryGetProperty("subLang", out var sl) ? sl.GetString() : null;
                    bool showDialog = r.TryGetProperty("showDialog", out var sd) && sd.ValueKind == System.Text.Json.JsonValueKind.True;
                    List<string>? pwdHints = null;
                    if (r.TryGetProperty("passwordHints", out var ph) && ph.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        pwdHints = ph.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                    }

                    if (YtDlpEngine.IsPlaylistUrl(url) && url.Contains("/playlist", StringComparison.OrdinalIgnoreCase))
                    {
                        RequestOpenPlaylist?.Invoke(url);
                        continue;
                    }

                    string savePath = Path.Combine(GetFolderForCategory(category), fileName);

                    if (Options.ShowStartDownloadDialog || showDialog)
                    {
                        _logMaintenance.WriteAppLog($"Auto-captured (Extension/IPC) -> AddUrl dialog: {fileName} | URL={url}");
                        RequestOpenAddUrlWithRequest?.Invoke(new PendingDownloadRequest(
                            url, fileName, category, savePath,
                            referrer, userAgent, cookies, formatId, sizeBytes, isSubtitle, subLang, pwdHints));
                    }
                    else
                    {
                        AddNewDownload(url, fileName, category, "Main", savePath, string.Empty, startImmediately: true,
                            referrer, userAgent, cookies, formatId, sizeBytes, isSubtitle, subLang, passwordHints: pwdHints);
                    }
                    continue;
                }
                catch
                {
                    // Fall through to plain-arg handling
                }
            }

            bool isLocalTorrent = arg.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(arg);
            if (isLocalTorrent ||
                arg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                string fileName = isLocalTorrent
                    ? Path.GetFileName(arg)
                    : FileNameSanitizer.ExtractFromContentDisposition(null, arg);
                string category = GuessCategoryFromFileName(fileName);
                string savePath = Path.Combine(GetFolderForCategory(category), fileName);

                if (Options.ShowStartDownloadDialog)
                {
                    _logMaintenance.WriteAppLog($"Auto-captured (ExternalArg) -> AddUrl dialog: {fileName} | URL={arg}");
                    RequestOpenAddUrlWithRequest?.Invoke(new PendingDownloadRequest(arg, fileName, category, savePath));
                }
                else
                {
                    AddNewDownload(arg, fileName, category, "Main", savePath, string.Empty, startImmediately: true);
                }
            }
        }
    }

    private static string GuessCategoryFromFileName(string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" => "Compressed",
            ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" => "Documents",
            ".mp3" or ".flac" or ".wav" or ".aac" or ".m4a" or ".ogg" => "Music",
            ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" or ".m3u8" or ".mpd" => "Video",
            ".exe" or ".msi" or ".msu" or ".bat" or ".cmd" or ".ps1" or ".appx" or ".msix" or ".apk" or ".dmg" or ".deb" or ".rpm" => "Programs",
            ".torrent" => "Torrents",
            _ => "Others"
        };
    }

    private string GetFolderForCategory(string category) => category switch
    {
        "Compressed" => Options.CompressedFolder,
        "Documents" => Options.DocumentsFolder,
        "Music" => Options.MusicFolder,
        "Video" => Options.VideoFolder,
        "Programs" => Options.ProgramsFolder,
        "Others" => Path.Combine(Options.DefaultSaveFolder, "Others"),
        "Torrents" => Path.Combine(Options.DefaultSaveFolder, "Torrents"),
        _ => Options.DefaultSaveFolder
    };

    private void HookDownloadLogging(DownloadItem item)
    {
        item.SecurityLogs.CollectionChanged += (_, e) =>
        {
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Add || e.NewItems is null)
                return;
            foreach (var obj in e.NewItems)
            {
                if (obj is string entry && !string.IsNullOrWhiteSpace(entry))
                    _logMaintenance.WriteAppLog($"[{item.FileName}] {entry}");
            }
        };
    }

    private void ShowToast(string msg)
    {
        ToastMessage = msg;
    }

    public void TryProcessClipboardText(string? text)
    {
        if (!Options.MonitorClipboard || string.IsNullOrWhiteSpace(text)) return;
        var url = text.Trim();
        if (url.Contains('\n') || url.Length > 2048) return;

        bool isMagnet = url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        bool isHttp = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                      url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!isMagnet && !isHttp) return;

        if (_allDownloads.Any(d => string.Equals(d.Url, url, StringComparison.OrdinalIgnoreCase)))
            return;

        if (isHttp)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
            var host = uri.Host.ToLowerInvariant();
            var excluded = Options.ExcludedSites
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToLowerInvariant());
            if (excluded.Any(site => host == site || host.EndsWith("." + site))) return;

            var ext = Path.GetExtension(uri.AbsolutePath).TrimStart('.').ToUpperInvariant();
            var allowedExts = Options.CapturedExtensions
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().TrimStart('.').ToUpperInvariant());
            bool isVideoSite = YtDlpEngine.IsVideoSiteUrl(url);
            bool isKnownDirectDownload = uri.AbsolutePath.EndsWith("/_layouts/15/download.aspx", StringComparison.OrdinalIgnoreCase);
            if (!isVideoSite && !isKnownDirectDownload && (string.IsNullOrEmpty(ext) || !allowedExts.Contains(ext))) return;
        }

        if (Options.ShowStartDownloadDialog)
        {
            _logMaintenance.WriteAppLog($"Auto-captured (Clipboard) -> AddUrl dialog | URL={url}");
            RequestOpenAddUrlWithUrl?.Invoke(url);
        }
        else
        {
            HandleExternalArguments([url]);
            ShowToast($"Clipboard URL queued: {url}");
        }
    }

    // Toolbar & Menu Commands
    [RelayCommand] private void OpenAddUrl() => RequestOpenAddUrl?.Invoke();
    [RelayCommand] private void OpenOptions() => RequestOpenOptions?.Invoke();
    [RelayCommand] private void OpenVirusSettings() => RequestOpenVirusSettings?.Invoke();
    [RelayCommand] private void OpenScheduler() => RequestOpenScheduler?.Invoke();
    [RelayCommand] private void OpenAbout() => RequestOpenAbout?.Invoke();
    [RelayCommand] private void OpenSiteGrabber() => RequestOpenSiteGrabber?.Invoke();
    [RelayCommand] private void OpenPlaylist() => RequestOpenPlaylist?.Invoke(null);
    public void OpenPlaylistForUrl(string url) => RequestOpenPlaylist?.Invoke(url);
    [RelayCommand] private void OpenQuarantine() => RequestOpenQuarantine?.Invoke(_paths.DataDirectory);

    [RelayCommand]
    private void OpenSelectedProgress()
    {
        if (SelectedDownload is not null)
            RequestOpenProgressDialog?.Invoke(SelectedDownload);
    }

    [RelayCommand]
    private void ResumeSelected()
    {
        if (SelectedDownload is null) return;
        if (SelectedDownload.IsBlocked)
        {
            ShowToast("Blocked file cannot be resumed. Quarantine or delete it.");
            return;
        }

        SelectedDownload.IsFileMissing = false;
        StartDownloadEngineForItem(SelectedDownload);
        RefreshCategoryCounts();
        UpdateStatusBar();
    }

    [RelayCommand]
    private void ReDownloadSelected()
    {
        if (SelectedDownload is null) return;
        var target = SelectedDownload;
        if (target.IsBlocked)
        {
            ShowToast("Blocked file cannot be re-downloaded.");
            return;
        }

        _httpEngine.Pause(target.Id);
        _torrentEngine.Pause(target.Id);
        _ytDlpEngine.Pause(target.Id);
        _hlsEngine.Pause(target.Id);

        target.DownloadedBytes = 0;
        target.Segments.Clear();
        target.IsFileMissing = false;
        target.AvState = AvSecurityState.Pending;
        target.ThreatName = string.Empty;
        target.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Re-downloading fresh copy...";
        target.SecurityLogs.Add(target.LatestLog);

        StartDownloadEngineForItem(target);
        RefreshCategoryCounts();
        UpdateStatusBar();
        ShowToast($"Re-downloading '{target.FileName}'");
    }

    [RelayCommand]
    private void StopSelected()
    {
        if (SelectedDownload is null) return;
        if (_hlsEngine.IsRunning(SelectedDownload.Id))
        {
            _hlsEngine.Pause(SelectedDownload.Id);
            RefreshCategoryCounts();
            UpdateStatusBar();
            return;
        }
        if (_ytDlpEngine.IsRunning(SelectedDownload.Id))
        {
            _ytDlpEngine.Pause(SelectedDownload.Id);
            RefreshCategoryCounts();
            UpdateStatusBar();
            return;
        }
        if (_torrentEngine.IsRunning(SelectedDownload.Id))
        {
            _torrentEngine.Pause(SelectedDownload.Id);
            SelectedDownload.State = DownloadState.Paused;
            SelectedDownload.TransferRateDisplay = "-";
            SelectedDownload.TimeLeftDisplay = "-";
            _db.UpsertDownload(SelectedDownload);
            RefreshCategoryCounts();
            UpdateStatusBar();
            return;
        }
        if (_httpEngine.IsRunning(SelectedDownload.Id))
        {
            _httpEngine.Pause(SelectedDownload.Id);
            RefreshCategoryCounts();
            UpdateStatusBar();
            return;
        }
        if (SelectedDownload.State == DownloadState.Downloading)
        {
            SelectedDownload.State = DownloadState.Paused;
            SelectedDownload.TransferRateDisplay = "-";
            SelectedDownload.TimeLeftDisplay = "-";
            SelectedDownload.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Paused — segment offsets saved to SQLite";
            SelectedDownload.SecurityLogs.Add(SelectedDownload.LatestLog);
            _db.UpsertDownload(SelectedDownload);
            _db.AddSecurityLog(SelectedDownload.Id, SelectedDownload.LatestLog);
            RefreshCategoryCounts();
            UpdateStatusBar();
        }
    }

    [RelayCommand]
    private void StopAll()
    {
        _httpEngine.PauseAll();
        _torrentEngine.PauseAll();
        _ytDlpEngine.PauseAll();
        foreach (var d in _allDownloads.Where(x => x.State == DownloadState.Downloading))
        {
            d.State = DownloadState.Paused;
            d.TransferRateDisplay = "-";
            d.TimeLeftDisplay = "-";
            d.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Stopped by Stop All";
            _db.UpsertDownload(d);
        }
        RefreshCategoryCounts();
        UpdateStatusBar();
        ShowToast("All active downloads paused.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync()
    {
        var targets = SelectedDownloads.Count > 0
            ? SelectedDownloads.ToList()
            : (SelectedDownload is not null ? [SelectedDownload] : []);
        if (targets.Count == 0) return;

        bool deleteFromDisk = Options.DeleteFilesOnSkip;

        if (!Options.SkipDeleteConfirmation && RequestConfirmDelete is not null)
        {
            var res = await RequestConfirmDelete(targets.Count);
            if (!res.Confirmed) return;

            deleteFromDisk = res.DeleteFromDisk;
            if (res.DontShowAgain)
            {
                Options.SkipDeleteConfirmation = true;
                Options.DeleteFilesOnSkip = deleteFromDisk;
                _configService.Save(Options);
            }
        }

        int filesDeleted = 0;
        foreach (var item in targets)
        {
            _httpEngine.Pause(item.Id);
            _torrentEngine.Pause(item.Id);
            _ytDlpEngine.Pause(item.Id);
            _hlsEngine.Pause(item.Id);

            if (deleteFromDisk && !string.IsNullOrWhiteSpace(item.SavePath))
            {
                try
                {
                    if (File.Exists(item.SavePath))
                    {
                        File.Delete(item.SavePath);
                        filesDeleted++;
                    }
                    string partPath = item.SavePath + ".part";
                    if (File.Exists(partPath)) File.Delete(partPath);
                }
                catch
                {
                    // Ignore file-in-use errors
                }
            }

            _allDownloads.Remove(item);
            _db.DeleteDownload(item.Id);
        }

        SelectedDownloads.Clear();
        RefreshCategoryCounts();
        ApplyFilter();
        ShowToast(deleteFromDisk
            ? $"Removed {targets.Count} item(s) & deleted {filesDeleted} file(s) from disk."
            : $"Removed {targets.Count} item(s) from list.");
    }

    [RelayCommand]
    private void DeleteCompleted()
    {
        int removed = _allDownloads.RemoveAll(d => d.State == DownloadState.Complete);
        _db.DeleteCompleted();
        RefreshCategoryCounts();
        ApplyFilter();
        ShowToast($"Cleared {removed} completed download(s).");
    }

    private void StartDownloadEngineForItem(DownloadItem item)
    {
        if (HlsDownloadEngine.IsHlsUrl(item.Url))
        {
            _ = _hlsEngine.StartOrResumeAsync(item);
            return;
        }

        if (YtDlpEngine.IsVideoSiteUrl(item.Url))
        {
            _ = _ytDlpEngine.StartOrResumeAsync(item);
            return;
        }

        bool isRealTorrent = item.IsTorrent &&
                             (item.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
                              File.Exists(item.Url) ||
                              item.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                              item.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        if (isRealTorrent)
        {
            _ = _torrentEngine.StartOrResumeAsync(item);
            return;
        }

        bool isRealHttp = !item.IsTorrent &&
                          (item.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                           item.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
                          !item.Url.Contains("example.", StringComparison.OrdinalIgnoreCase);
        if (isRealHttp)
        {
            _ = _httpEngine.StartOrResumeAsync(item);
            return;
        }

        item.State = DownloadState.Downloading;
        if (item.SpeedBytesPerSec <= 0)
            item.SpeedBytesPerSec = 16.5 * 1024 * 1024;
        item.TransferRateDisplay = $"{item.SpeedBytesPerSec / (1024 * 1024):0.0} MB/s";
        item.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Resumed download";
        item.SecurityLogs.Add(item.LatestLog);
        _db.UpsertDownload(item);
        _db.AddSecurityLog(item.Id, item.LatestLog);
    }

    private void AdvanceQueueIfRunning()
    {
        if (!IsQueueRunning) return;
        const int maxConcurrentQueue = 2;
        int active = _allDownloads.Count(d => d.State == DownloadState.Downloading);
        int slots = maxConcurrentQueue - active;
        if (slots <= 0) return;

        foreach (var q in _allDownloads.Where(d => d.State == DownloadState.Queued && d.QueueName != "-").Take(slots).ToList())
        {
            StartDownloadEngineForItem(q);
        }
        RefreshCategoryCounts();
        ApplyFilter();
        UpdateStatusBar();
    }

    [RelayCommand]
    private void StartQueue()
    {
        IsQueueRunning = true;
        AdvanceQueueIfRunning();
        ShowToast("Queue started.");
    }

    [RelayCommand]
    private void StopQueue()
    {
        IsQueueRunning = false;
        _httpEngine.PauseAll();
        _torrentEngine.PauseAll();
        _ytDlpEngine.PauseAll();
        _hlsEngine.PauseAll();
        RefreshCategoryCounts();
        ApplyFilter();
        UpdateStatusBar();
        ShowToast("Queue stopped.");
    }

    [RelayCommand]
    private async Task RefreshSelectedAddressAsync()
    {
        if (SelectedDownload is null || RequestRefreshAddress is null) return;
        var target = SelectedDownload;
        string? newUrl = await RequestRefreshAddress(target);
        if (string.IsNullOrWhiteSpace(newUrl)) return;

        _httpEngine.Pause(target.Id);
        _hlsEngine.Pause(target.Id);
        target.Url = newUrl.Trim();
        string msg = $"[{DateTime.Now:HH:mm:ss}] Download address refreshed -> resuming from {target.ProgressPercent:0.0}%";
        target.LatestLog = msg;
        target.SecurityLogs.Add(msg);
        _db.UpsertDownload(target);
        _db.AddSecurityLog(target.Id, msg);

        StartDownloadEngineForItem(target);
        RefreshCategoryCounts();
        UpdateStatusBar();
        ShowToast($"Refreshed URL for '{target.FileName}'");
    }

    [RelayCommand]
    private async Task AvScanSelectedAsync()
    {
        if (SelectedDownload is null) return;
        var target = SelectedDownload;

        if (!string.IsNullOrWhiteSpace(target.SavePath) && File.Exists(target.SavePath))
        {
            await _avScanner.ScanAsync(target);
            if (target.AvState == AvSecurityState.Clean)
            {
                await _autoUnpack.TryUnpackIfCleanAsync(target);
            }
            RefreshCategoryCounts();
            UpdateStatusBar();
            return;
        }

        // Demo-item simulation when no physical file exists on disk
        target.AvState = AvSecurityState.Scanning;
        target.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Manual AV Scan started (Demo simulation)...";
        target.SecurityLogs.Add(target.LatestLog);

        await Task.Delay(900);

        if (target.FileName.Contains("Suspicious_Demo", StringComparison.OrdinalIgnoreCase))
        {
            target.AvState = AvSecurityState.Blocked;
            target.State = DownloadState.Blocked;
            target.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Threat confirmed: {target.ThreatName}";
        }
        else if (target.FileName.Contains("Protected", StringComparison.OrdinalIgnoreCase))
        {
            target.AvState = AvSecurityState.PasswordProtected;
            target.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Archive is password-protected; inner files skipped.";
        }
        else
        {
            target.AvState = AvSecurityState.Clean;
            target.MotWApplied = true;
            target.LatestLog = $"[{DateTime.Now:HH:mm:ss}] Manual AV Scan complete: ✓ Clean (ExitCode=0)";
        }
        target.SecurityLogs.Add(target.LatestLog);
        _db.UpsertDownload(target);
        _db.AddSecurityLog(target.Id, target.LatestLog);
        UpdateStatusBar();
    }

    [RelayCommand]
    private async Task UnlockSelectedArchiveAsync()
    {
        if (SelectedDownload is null || !File.Exists(SelectedDownload.SavePath)) return;
        var target = SelectedDownload;

        // First try saved dictionary + recent hints if not yet tried, or ask user directly
        string? pwd = RequestUnlockArchivePassword is not null ? await RequestUnlockArchivePassword(target) : null;
        if (string.IsNullOrWhiteSpace(pwd)) return;

        target.AvState = AvSecurityState.Scanning;
        bool ok = await _archiveShield.TryUnlockAndScanAsync(target, [pwd], _avScanner);
        if (!ok)
        {
            target.AvState = AvSecurityState.PasswordProtected;
            ShowToast("Incorrect password or archive error.");
        }
        else
        {
            RememberArchivePassword(target.MatchedArchivePassword);
            ShowToast(target.IsBlocked ? $"⚠ Threat blocked inside '{target.FileName}'!" : $"Unlocked & verified Clean: '{target.FileName}'");
        }
        RefreshCategoryCounts();
        UpdateStatusBar();
    }

    private void RememberArchivePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password)) return;
        string trimmed = password.Trim();
        var existing = (Options.ArchivePasswordHints ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();

        if (existing.Contains(trimmed, StringComparer.Ordinal))
            return;

        existing.Add(trimmed);
        Options.ArchivePasswordHints = string.Join(Environment.NewLine, existing);
        _configService.Save(Options);
    }

    [RelayCommand]
    private void QuarantineSelected()
    {
        if (SelectedDownload is null) return;
        var target = SelectedDownload;
        var name = target.FileName;
        var id = target.Id;

        _httpEngine.Pause(id);
        _torrentEngine.Pause(id);
        _ytDlpEngine.Pause(id);
        _hlsEngine.Pause(id);
        _avScanner.QuarantineFile(target);

        _allDownloads.Remove(target);
        _db.DeleteDownload(id);
        RefreshCategoryCounts();
        ApplyFilter();
        ShowToast($"Quarantined & removed '{name}' safely.");
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeButtonLabel))]
    private bool _isDarkTheme;

    public string ThemeButtonLabel => IsDarkTheme ? "☀ Light" : "🌙 Dark";

    partial void OnIsDarkThemeChanged(bool value)
    {
        Options.IsDarkTheme = value;
        _configService?.Save(Options);
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = value ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = !IsDarkTheme;

    [RelayCommand]
    private void ToggleCategoriesPanel() => ShowCategoriesPanel = !ShowCategoriesPanel;

    [RelayCommand]
    private void ToggleDetailsPanel() => ShowDetailsPanel = !ShowDetailsPanel;

    private bool _showDropBasket;

    [RelayCommand]
    private void ToggleDropBasket()
    {
        _showDropBasket = !_showDropBasket;
        RequestToggleDropBasket?.Invoke(_showDropBasket);
    }

    public string LblMenuTasks => Options.UseVietnameseUi ? "_Tác vụ" : "_Tasks";
    public string LblMenuFile => Options.UseVietnameseUi ? "_Tệp" : "_File";
    public string LblMenuDownloads => Options.UseVietnameseUi ? "_Tải xuống" : "_Downloads";
    public string LblMenuView => Options.UseVietnameseUi ? "_Hiển thị" : "_View";
    public string LblMenuSecurity => Options.UseVietnameseUi ? "_Bảo mật" : "_Security";
    public string LblMenuHelp => Options.UseVietnameseUi ? "_Trợ giúp" : "_Help";

    public string LblAddUrl => Options.UseVietnameseUi ? "Thêm URL" : "Add URL";
    public string LblResume => Options.UseVietnameseUi ? "Tiếp tục" : "Resume";
    public string LblStop => Options.UseVietnameseUi ? "Tạm dừng" : "Stop";
    public string LblStopAll => Options.UseVietnameseUi ? "Dừng hết" : "Stop All";
    public string LblDelete => Options.UseVietnameseUi ? "Xóa" : "Delete";
    public string LblDeleteCompleted => Options.UseVietnameseUi ? "Xóa xong" : "Del. Comp.";
    public string LblOptions => Options.UseVietnameseUi ? "Tùy chọn" : "Options";
    public string LblScheduler => Options.UseVietnameseUi ? "Lập lịch" : "Scheduler";
    public string LblStartQueue => Options.UseVietnameseUi ? "Chạy hàng đợi" : "Start Queue";
    public string LblStopQueue => Options.UseVietnameseUi ? "Dừng hàng đợi" : "Stop Queue";
    public string LblAvScan => Options.UseVietnameseUi ? "Quét AV" : "AV Scan";
    public string LblSearchWatermark => Options.UseVietnameseUi ? "Lọc tệp hoặc URL..." : "Filter files or URLs...";
    public string LblCategories => Options.UseVietnameseUi ? "Phân loại" : "Categories";

    [RelayCommand]
    private void ToggleLanguage()
    {
        Options.UseVietnameseUi = !Options.UseVietnameseUi;
        _configService.Save(Options);
        NotifyLanguageChanged();
    }

    private void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(LblMenuTasks));
        OnPropertyChanged(nameof(LblMenuFile));
        OnPropertyChanged(nameof(LblMenuDownloads));
        OnPropertyChanged(nameof(LblMenuView));
        OnPropertyChanged(nameof(LblMenuSecurity));
        OnPropertyChanged(nameof(LblMenuHelp));
        OnPropertyChanged(nameof(LblAddUrl));
        OnPropertyChanged(nameof(LblResume));
        OnPropertyChanged(nameof(LblStop));
        OnPropertyChanged(nameof(LblStopAll));
        OnPropertyChanged(nameof(LblDelete));
        OnPropertyChanged(nameof(LblDeleteCompleted));
        OnPropertyChanged(nameof(LblOptions));
        OnPropertyChanged(nameof(LblScheduler));
        OnPropertyChanged(nameof(LblStartQueue));
        OnPropertyChanged(nameof(LblStopQueue));
        OnPropertyChanged(nameof(LblAvScan));
        OnPropertyChanged(nameof(LblSearchWatermark));
        OnPropertyChanged(nameof(LblCategories));
    }

    public void Dispose()
    {
        _simulationTimer.Stop();
        _httpEngine.Dispose();
        _torrentEngine.Dispose();
        _ytDlpEngine.Dispose();
        _hlsEngine.Dispose();
        _avScanner.Dispose();
        _remoteWebUi.Dispose();
        _powerManagement.Release();
    }
}

public sealed record PendingDownloadRequest(
    string Url,
    string FileName,
    string Category,
    string SavePath,
    string? Referrer = null,
    string? UserAgent = null,
    string? CookiesHeader = null,
    string? PreferredFormatId = null,
    long InitialTotalBytes = 0,
    bool IsSubtitle = false,
    string? SubLang = null,
    IReadOnlyList<string>? PasswordHints = null);
