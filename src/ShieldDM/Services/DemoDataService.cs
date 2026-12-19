using ShieldDM.Models;

namespace ShieldDM.Services;

public static class DemoDataService
{
    public static List<DownloadItem> CreateInitialDownloads()
    {
        var items = new List<DownloadItem>();

        // 1. Active 8-segment download with Work Stealing
        var ubuntu = new DownloadItem
        {
            FileName = "ubuntu-24.04.2-desktop-amd64.iso",
            Url = "https://releases.ubuntu.com/24.04.2/ubuntu-24.04.2-desktop-amd64.iso",
            SavePath = @"D:\Downloads\Programs\ubuntu-24.04.2-desktop-amd64.iso",
            Category = "Programs",
            FileTypeCode = "ISO",
            QueueName = "Main",
            TotalBytes = 6_144_000_000L, // ~5.72 GB
            DownloadedBytes = 3_944_448_000L,
            State = DownloadState.Downloading,
            TimeLeftDisplay = "57 sec",
            TransferRateDisplay = "38.4 MB/s",
            SpeedBytesPerSec = 38.4 * 1024 * 1024,
            AvState = AvSecurityState.Pending,
            MotWApplied = false,
            Sha256 = "Pending completion...",
            VirusTotalSummary = "Will check on completion",
            ResumeSupported = true,
            LatestLog = "[21:40:18] Segment #2 finished early -> Work-stealing split Segment #7 remaining range"
        };
        PopulateSegments(ubuntu, 8, active: true);
        ubuntu.SecurityLogs.Add("[21:39:40] HEAD 200 OK | Accept-Ranges: bytes | ETag: \"6628a1-16e360000\"");
        ubuntu.SecurityLogs.Add("[21:39:41] Pre-allocated 5.72 GB via RandomAccess");
        ubuntu.SecurityLogs.Add("[21:40:18] Segment #2 finished early -> Work-stealing split Segment #7 remaining range");
        items.Add(ubuntu);

        // 2. Clean completed executable
        var dotnet = new DownloadItem
        {
            FileName = "dotnet-sdk-8.0.404-win-x64.exe",
            Url = "https://download.visualstudio.microsoft.com/download/pr/dotnet-sdk-8.0.404-win-x64.exe",
            SavePath = @"D:\Downloads\Programs\dotnet-sdk-8.0.404-win-x64.exe",
            Category = "Programs",
            FileTypeCode = "EXE",
            QueueName = "-",
            TotalBytes = 214_958_080L,
            DownloadedBytes = 214_958_080L,
            State = DownloadState.Complete,
            TimeLeftDisplay = "-",
            TransferRateDisplay = "-",
            AvState = AvSecurityState.Clean,
            MotWApplied = true,
            Sha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
            VirusTotalSummary = "0/72 engines detected (Verified)",
            ResumeSupported = true,
            LatestLog = "[21:15:04] MpCmdRun.exe ExitCode=0 | AMSI: Clean | ZoneId=3 applied"
        };
        PopulateSegments(dotnet, 8, active: false, complete: true);
        dotnet.SecurityLogs.Add("[21:15:02] IAttachmentExecute::Save() -> ZoneId=3 (MotW) applied");
        dotnet.SecurityLogs.Add("[21:15:03] AmsiScanBuffer -> RESULT_CLEAN");
        dotnet.SecurityLogs.Add("[21:15:04] MpCmdRun.exe -ScanType 3 -> ExitCode=0 (No threats)");
        items.Add(dotnet);

        // 3. Blocked Threat (Simulated Demo)
        var threat = new DownloadItem
        {
            FileName = "Suspicious_Demo_Sample.exe",
            Url = "https://mirror-files.example.net/dl/Suspicious_Demo_Sample.exe",
            SavePath = @"D:\Downloads\Programs\Suspicious_Demo_Sample.exe",
            Category = "Programs",
            FileTypeCode = "EXE",
            QueueName = "-",
            TotalBytes = 4_823_040L,
            DownloadedBytes = 4_823_040L,
            State = DownloadState.Blocked,
            TimeLeftDisplay = "-",
            TransferRateDisplay = "-",
            AvState = AvSecurityState.Blocked,
            MotWApplied = true,
            Sha256 = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
            VirusTotalSummary = "48/72 engines flagged (Simulated Demo)",
            ThreatName = "Demo.PUA.TestSample (Simulated)",
            ResumeSupported = false,
            LatestLog = "[21:22:11] ALERT: Simulated AV detected Demo.PUA.TestSample — File execution locked!"
        };
        PopulateSegments(threat, 4, active: false, complete: true);
        threat.SecurityLogs.Add("[21:22:10] IAttachmentExecute::Save() -> ZoneId=3 (MotW) applied");
        threat.SecurityLogs.Add("[21:22:11] Post-Download Scan -> DETECTED: Demo.PUA.TestSample (Simulated)");
        threat.SecurityLogs.Add("[21:22:11] Execution blocked on UI. Ready for Quarantine/Delete.");
        items.Add(threat);

        // 4. Torrent download
        var archTorrent = new DownloadItem
        {
            FileName = "archlinux-2026.12.01-x86_64.iso",
            Url = "magnet:?xt=urn:btih:8a7f9c1234567890abcdef1234567890abcdef12&dn=archlinux-2026.12.01",
            SavePath = @"D:\Downloads\Torrents\archlinux-2026.12.01-x86_64.iso",
            Category = "Torrents",
            FileTypeCode = "TOR",
            QueueName = "Main",
            TotalBytes = 1_180_696_576L,
            DownloadedBytes = 489_989_079L,
            State = DownloadState.Downloading,
            TimeLeftDisplay = "54 sec",
            TransferRateDisplay = "12.8 MB/s",
            SpeedBytesPerSec = 12.8 * 1024 * 1024,
            AvState = AvSecurityState.Pending,
            IsTorrent = true,
            Seeds = 48,
            Peers = 19,
            ResumeSupported = true,
            LatestLog = "[21:40:15] MonoTorrent DHT: 48 Seeds / 19 Peers connected (12.8 MB/s)"
        };
        PopulateSegments(archTorrent, 8, active: true);
        archTorrent.SecurityLogs.Add("[21:38:00] Magnet resolved via DHT (238 pieces)");
        archTorrent.SecurityLogs.Add("[21:40:15] MonoTorrent DHT: 48 Seeds / 19 Peers connected");
        items.Add(archTorrent);

        // 5. Compressed clean archive
        var ffmpeg = new DownloadItem
        {
            FileName = "ffmpeg-7.1-full_build.7z",
            Url = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-full.7z",
            SavePath = @"D:\Downloads\Compressed\ffmpeg-7.1-full_build.7z",
            Category = "Compressed",
            FileTypeCode = "7Z",
            QueueName = "-",
            TotalBytes = 148_897_792L,
            DownloadedBytes = 148_897_792L,
            State = DownloadState.Complete,
            AvState = AvSecurityState.Clean,
            MotWApplied = true,
            Sha256 = "4a7d1ed414474e4033ac29ccb8653d9b4a7d1ed414474e4033ac29ccb8653d9b",
            VirusTotalSummary = "0/70 engines detected",
            LatestLog = "[20:55:19] AV Clean -> Auto-Unpack skipped (disabled for .7z)"
        };
        PopulateSegments(ffmpeg, 8, active: false, complete: true);
        ffmpeg.SecurityLogs.Add("[20:55:18] ZoneId=3 applied | MpCmdRun.exe ExitCode=0");
        items.Add(ffmpeg);

        // 6. Password-protected archive
        var encryptedZip = new DownloadItem
        {
            FileName = "Project_Assets_Protected.zip",
            Url = "https://cdn.example.org/releases/Project_Assets_Protected.zip",
            SavePath = @"D:\Downloads\Compressed\Project_Assets_Protected.zip",
            Category = "Compressed",
            FileTypeCode = "ZIP",
            QueueName = "-",
            TotalBytes = 64_225_280L,
            DownloadedBytes = 64_225_280L,
            State = DownloadState.Complete,
            AvState = AvSecurityState.PasswordProtected,
            MotWApplied = true,
            Sha256 = "7c4a8d09ca3762af61e59520943dc26494f8941b7c4a8d09ca3762af61e59520",
            VirusTotalSummary = "Archive encrypted (AES-256)",
            LatestLog = "[20:42:05] Password-protected archive detected — re-scan recommended after extraction"
        };
        PopulateSegments(encryptedZip, 8, active: false, complete: true);
        encryptedZip.SecurityLogs.Add("[20:42:04] ZoneId=3 applied");
        encryptedZip.SecurityLogs.Add("[20:42:05] Archive requires password: AV cannot inspect inner entries");
        items.Add(encryptedZip);

        // 7. Paused Video (yt-dlp / MSE)
        var video = new DownloadItem
        {
            FileName = "4K_Nature_Documentary_ytdlp.mp4",
            Url = "https://video-stream.example.com/watch?v=dQw4w9WgXcQ",
            SavePath = @"D:\Downloads\Video\4K_Nature_Documentary_ytdlp.mp4",
            Category = "Video",
            FileTypeCode = "MP4",
            QueueName = "Main",
            TotalBytes = 892_338_176L,
            DownloadedBytes = 696_023_777L,
            State = DownloadState.Paused,
            TimeLeftDisplay = "-",
            TransferRateDisplay = "-",
            AvState = AvSecurityState.Pending,
            ResumeSupported = true,
            LatestLog = "[21:10:00] Paused by user at 78.0% — offset metadata flushed to SQLite"
        };
        PopulateSegments(video, 8, active: false, complete: false, ratio: 0.78);
        video.SecurityLogs.Add("[21:08:12] yt-dlp muxing 2160p VP9 + Opus -> MP4");
        video.SecurityLogs.Add("[21:10:00] Paused by user at 78.0%");
        items.Add(video);

        // 8. Document with MotW Only fallback
        var doc = new DownloadItem
        {
            FileName = "ShieldDM_Architecture_Spec.pdf",
            Url = "https://docs.shielddm.dev/specs/ShieldDM_Architecture_Spec.pdf",
            SavePath = @"D:\Downloads\Documents\ShieldDM_Architecture_Spec.pdf",
            Category = "Documents",
            FileTypeCode = "PDF",
            QueueName = "-",
            TotalBytes = 12_845_056L,
            DownloadedBytes = 12_845_056L,
            State = DownloadState.Complete,
            AvState = AvSecurityState.MotWOnly,
            MotWApplied = true,
            Sha256 = "b10a8db164e0754105b7a99be72e3fe5b10a8db164e0754105b7a99be72e3fe5",
            VirusTotalSummary = "Skipped (Offline / No API Key)",
            LatestLog = "[19:30:11] Fallback: ZoneId=3 (MotW) applied via NTFS ADS — awaiting Real-time AV"
        };
        PopulateSegments(doc, 4, active: false, complete: true);
        doc.SecurityLogs.Add("[19:30:11] Fallback: ZoneId=3 (MotW) applied via NTFS ADS");
        items.Add(doc);

        // 9. Queued Music
        var music = new DownloadItem
        {
            FileName = "Lossless_Synthwave_OST.flac",
            Url = "https://bandcamp.example.com/download/Lossless_Synthwave_OST.flac",
            SavePath = @"D:\Downloads\Music\Lossless_Synthwave_OST.flac",
            Category = "Music",
            FileTypeCode = "FLAC",
            QueueName = "Night",
            TotalBytes = 420_478_976L,
            DownloadedBytes = 0,
            State = DownloadState.Queued,
            AvState = AvSecurityState.Pending,
            LatestLog = "[21:35:00] Queued in 'Night Queue' (Starts at 23:00)"
        };
        PopulateSegments(music, 8, active: false, complete: false, ratio: 0);
        items.Add(music);

        return items;
    }

    public static void PopulateSegments(DownloadItem item, int count, bool active, bool complete = false, double ratio = 0.64)
    {
        item.Segments.Clear();
        long chunkSize = Math.Max(1, item.TotalBytes / count);
        for (int i = 0; i < count; i++)
        {
            long start = i * chunkSize;
            long end = (i == count - 1) ? item.TotalBytes - 1 : (start + chunkSize - 1);
            long total = Math.Max(1, end - start + 1);

            double segRatio = complete ? 1.0 : (active ? Math.Min(1.0, ratio + (i % 3) * 0.12 - 0.05) : ratio);
            if (i == 1 && active) segRatio = 1.0; // finished early
            long downloaded = (long)(total * Math.Clamp(segRatio, 0, 1));

            bool finished = downloaded >= total;
            string stateText = complete ? "Complete"
                : finished ? "Complete (Stealing)"
                : active ? "Receiving data..."
                : ratio > 0 ? "Paused"
                : "Queued";

            string speed = active && !finished ? $"{4.1 + (i % 4) * 1.1:0.0} MB/s" : "0 KB/s";

            item.Segments.Add(new DownloadSegment
            {
                Index = i + 1,
                StartByte = start,
                EndByte = end,
                DownloadedBytes = downloaded,
                SpeedDisplay = speed,
                StateText = stateText,
                IsWorkStealing = (i == 1 && active) || (i == 6 && active)
            });
        }
    }
}
