using CommunityToolkit.Mvvm.ComponentModel;

namespace ShieldDM.Models;

public partial class AppOptions : ObservableObject
{
    // General tab
    [ObservableProperty] private bool _isDarkTheme = false;
    [ObservableProperty] private bool _useVietnameseUi = false;
    [ObservableProperty] private bool _launchAtStartup = true;
    [ObservableProperty] private bool _monitorClipboard = true;
    [ObservableProperty] private bool _integrateChromeEdge = true;
    [ObservableProperty] private bool _integrateFirefox = true;
    [ObservableProperty] private bool _portableHiddenFolderMode = false;
    [ObservableProperty] private string _dataDirectory = @"%LOCALAPPDATA%\ShieldDM\.shielddm\";
    [ObservableProperty] private bool _preventSleepWhileDownloading = true;

    // File types tab
    [ObservableProperty] private string _capturedExtensions =
        "3GP 7Z AAC ACE AIF ARJ ASF AVI BIN BZ2 EXE FLV GZ GZIP IMG ISO LZH M4A M4V MKV MOV MP3 MP4 MPA MPE MPEG MPG MSI MSU OGG OGV PDF PLJ PPS PPT QT R0* R1* RA RAR RM RMVB SEA SIT SITX TAR TIF TIFF TORRENT WAV WMA WMV Z ZIP";
    [ObservableProperty] private string _excludedSites = "localhost\n127.0.0.1\nintranet.local";
    [ObservableProperty] private int _minAutoCaptureSizeMb = 1;

    // Save to tab
    [ObservableProperty] private string _defaultSaveFolder = @"D:\Downloads";
    [ObservableProperty] private string _compressedFolder = @"D:\Downloads\Compressed";
    [ObservableProperty] private string _documentsFolder = @"D:\Downloads\Documents";
    [ObservableProperty] private string _musicFolder = @"D:\Downloads\Music";
    [ObservableProperty] private string _programsFolder = @"D:\Downloads\Programs";
    [ObservableProperty] private string _videoFolder = @"D:\Downloads\Video";
    [ObservableProperty] private string _tempDirectory = @"%LOCALAPPDATA%\ShieldDM\.shielddm\Temp";

    // Downloads & Virus checking settings
    [ObservableProperty] private bool _showStartDownloadDialog = true;
    [ObservableProperty] private bool _showDownloadCompleteDialog = true;
    [ObservableProperty] private bool _skipDeleteConfirmation = false;
    [ObservableProperty] private bool _deleteFilesOnSkip = false;
    [ObservableProperty] private bool _autoUnpackWhenClean = true;
    [ObservableProperty] private bool _deleteArchiveAfterUnpack = false;

    // Virus Checking Settings (sub-dialog)
    [ObservableProperty] private bool _enableMotW = true; // IAttachmentExecute ZoneId=3
    [ObservableProperty] private bool _enableAmsiScan = true;
    [ObservableProperty] private bool _enableDefenderCliScan = true;
    [ObservableProperty] private string _defenderCliPath = @"C:\Program Files\Windows Defender\MpCmdRun.exe";
    [ObservableProperty] private string _highRiskExtensions = ".exe .msi .bat .cmd .ps1 .vbs .dll .scr .iso .zip .rar .7z";
    [ObservableProperty] private bool _enableVirusTotalHashCheck = false;
    [ObservableProperty] private string _virusTotalApiKey = string.Empty;
    [ObservableProperty] private bool _quarantineOnThreat = true;

    // Connection tab
    [ObservableProperty] private int _maxConnectionsPerFile = 8;
    [ObservableProperty] private string _connectionType = "LAN / Fiber (100+ Mbps)";
    [ObservableProperty] private int _speedLimitKbPerSec = 0; // 0 = unlimited
    [ObservableProperty] private string _serverExceptions = "rapidshare.com: 2\nmega.nz: 4";
    [ObservableProperty] private bool _enableDnsOverHttps = false;

    // Scheduled Bandwidth Profiles & Auto-Sleep
    [ObservableProperty] private bool _enableScheduledBandwidth = false;
    [ObservableProperty] private int _daytimeStartHour = 8;
    [ObservableProperty] private int _nightStartHour = 23;
    [ObservableProperty] private int _daytimeSpeedLimitKb = 2048;
    [ObservableProperty] private int _nightSpeedLimitKb = 0; // 0 = unlimited
    [ObservableProperty] private bool _sleepWhenAllCompleted = false;

    // Remote WebUI (LAN / Mobile)
    [ObservableProperty] private bool _enableRemoteWebUi = true;
    [ObservableProperty] private int _remoteWebUiPort = 6808;
    [ObservableProperty] private string _remoteWebUiToken = string.Empty;

    // Batch Rename Rules
    [ObservableProperty] private bool _enableBatchRename = false;
    [ObservableProperty] private string _batchRenameTemplate = "{date}_{domain}_{name}.{ext}";

    // Encrypted Archive Password Dictionary (one per line)
    [ObservableProperty] private string _archivePasswordHints = "repack.me\nlrepack.net";

    // Proxy / Socks tab
    [ObservableProperty] private string _proxyMode = "Use system proxy settings";
    [ObservableProperty] private string _proxyHost = string.Empty;
    [ObservableProperty] private int _proxyPort = 8080;
    [ObservableProperty] private bool _useSocks5 = false;
    [ObservableProperty] private string _proxyPacUrl = string.Empty;
    [ObservableProperty] private string _cookiesFilePath = string.Empty;

    // Sites Logins tab
    [ObservableProperty] private string _savedLoginsSummary = "github.com (Token) | archive.org (Basic)";

    // Dial Up / VPN tab
    [ObservableProperty] private bool _autoReconnectOnDrop = true;
    [ObservableProperty] private bool _pauseWhenMetered = false;

    // Sounds tab
    [ObservableProperty] private bool _playSoundOnComplete = true;
    [ObservableProperty] private bool _playSoundOnAvThreat = true;
    [ObservableProperty] private bool _playSoundOnError = true;
}
