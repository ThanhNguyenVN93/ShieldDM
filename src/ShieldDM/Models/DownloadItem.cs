using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ShieldDM.Models;

public enum DownloadState
{
    Downloading,
    Paused,
    Complete,
    Queued,
    Error,
    Scanning,
    Blocked
}

public enum AvSecurityState
{
    Pending,
    Scanning,
    Clean,
    Blocked,
    MotWOnly,
    PasswordProtected
}

public partial class DownloadSegment : ObservableObject
{
    public int Index { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalBytes))]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private long _startByte;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalBytes))]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private long _endByte;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private long _downloadedBytes;

    [ObservableProperty]
    private string _speedDisplay = "0 KB/s";

    [ObservableProperty]
    private string _stateText = "Idle";

    [ObservableProperty]
    private bool _isWorkStealing;

    public long TotalBytes => Math.Max(1, EndByte - StartByte + 1);

    public double ProgressPercent => Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0, 100);
}

public partial class DownloadItem : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string _url = string.Empty;

    [ObservableProperty]
    private string _savePath = string.Empty;

    [ObservableProperty]
    private string _category = "Programs";

    [ObservableProperty]
    private string _fileTypeCode = "EXE";

    [ObservableProperty]
    private string _queueName = "Main";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeDisplay))]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(StatusDisplay))]
    private long _totalBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    [NotifyPropertyChangedFor(nameof(DownloadedDisplay))]
    [NotifyPropertyChangedFor(nameof(StatusDisplay))]
    private long _downloadedBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDisplay))]
    [NotifyPropertyChangedFor(nameof(CanOpenFile))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(IsBlocked))]
    private DownloadState _state;

    [ObservableProperty]
    private string _timeLeftDisplay = "-";

    [ObservableProperty]
    private string _transferRateDisplay = "-";

    [ObservableProperty]
    private double _speedBytesPerSec;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvStatusDisplay))]
    [NotifyPropertyChangedFor(nameof(CanOpenFile))]
    [NotifyPropertyChangedFor(nameof(IsBlocked))]
    private AvSecurityState _avState = AvSecurityState.Pending;

    [ObservableProperty]
    private bool _motWApplied;

    [ObservableProperty]
    private string _sha256 = "Pending calculation...";

    [ObservableProperty]
    private string _virusTotalSummary = "Not checked";

    [ObservableProperty]
    private string _threatName = string.Empty;

    [ObservableProperty]
    private bool _isTorrent;

    [ObservableProperty]
    private int _seeds;

    [ObservableProperty]
    private int _peers;

    [ObservableProperty]
    private bool _resumeSupported = true;

    [ObservableProperty]
    private string _eTag = string.Empty;

    [ObservableProperty]
    private string _lastModified = string.Empty;

    [ObservableProperty]
    private string _expectedChecksum = string.Empty;

    [ObservableProperty]
    private string _referrer = string.Empty;

    [ObservableProperty]
    private string _userAgent = string.Empty;

    [ObservableProperty]
    private string _cookiesHeader = string.Empty;

    [ObservableProperty]
    private string _preferredFormatId = string.Empty;

    [ObservableProperty]
    private bool _isSubtitleDownload;

    [ObservableProperty]
    private string _subtitleLang = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusDisplay))]
    private bool _isFileMissing;

    [ObservableProperty]
    private string _latestLog = string.Empty;

    public List<double> SpeedHistory { get; } = new(60);

    public void RecordSpeedSample(double bytesPerSec)
    {
        lock (SpeedHistory)
        {
            SpeedHistory.Add(Math.Round(bytesPerSec, 0));
            if (SpeedHistory.Count > 60)
                SpeedHistory.RemoveAt(0);
        }
    }

    public ObservableCollection<DownloadSegment> Segments { get; } = new();
    public ObservableCollection<string> SecurityLogs { get; } = new();
    public List<string> MirrorUrls { get; } = new();
    public List<string> PasswordHints { get; } = new();
    public string? MatchedArchivePassword { get; set; }

    public double ProgressPercent =>
        TotalBytes > 0 ? Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0, 100) : 0;

    public string SizeDisplay => FormatBytes(TotalBytes);

    public string DownloadedDisplay => FormatBytes(DownloadedBytes);

    public string StatusDisplay => State switch
    {
        DownloadState.Complete => IsFileMissing ? "Complete (Missing)" : "Complete",
        DownloadState.Downloading => $"Downloading ({ProgressPercent:0.0}%)",
        DownloadState.Paused => $"Paused ({ProgressPercent:0.0}%)",
        DownloadState.Queued => "Queued",
        DownloadState.Scanning => "AV Scanning...",
        DownloadState.Blocked => "Blocked (Threat)",
        DownloadState.Error => "Error",
        _ => "Unknown"
    };

    public string AvStatusDisplay => AvState switch
    {
        AvSecurityState.Clean => "✓ Clean",
        AvSecurityState.Scanning => "⟳ Scanning...",
        AvSecurityState.Blocked => "⚠ Blocked",
        AvSecurityState.MotWOnly => "🛡 MotW Only",
        AvSecurityState.PasswordProtected => "🔒 Encrypted",
        _ => "• Pending"
    };

    public bool IsBlocked => AvState == AvSecurityState.Blocked || State == DownloadState.Blocked;
    public bool CanOpenFile => State == DownloadState.Complete && !IsBlocked;
    public bool CanResume => State is DownloadState.Paused or DownloadState.Queued or DownloadState.Error;
    public bool CanStop => State is DownloadState.Downloading or DownloadState.Scanning;

    public string MotWDisplay => MotWApplied ? "ZoneId=3 (Applied)" : "Pending";

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.##} {units[unit]}";
    }

    public static string FormatEta(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "-";
        if (seconds >= 99 * 86400) return "> 99d";
        if (seconds >= 86400) return $"{(int)(seconds / 86400)}d {(int)(seconds % 86400 / 3600)}h";
        if (seconds >= 3600) return $"{(int)(seconds / 3600)}h {(int)(seconds % 3600 / 60)}m";
        if (seconds >= 60) return $"{(int)(seconds / 60)}m {(int)(seconds % 60)}s";
        return $"{Math.Max(1, (int)seconds)}s";
    }
}
