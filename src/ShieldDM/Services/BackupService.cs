using System.Text.Json;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Exports and imports ShieldDM configuration (AppOptions) and download list/history
/// as a portable JSON backup file.
/// </summary>
public static class BackupService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private sealed class BackupBundle
    {
        public string Version { get; set; } = "1.0.0";
        public DateTime ExportedAtUtc { get; set; } = DateTime.UtcNow;
        public AppOptions? Options { get; set; }
        public List<BackupDownloadRecord> Downloads { get; set; } = new();
    }

    private sealed class BackupDownloadRecord
    {
        public string FileName { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string SavePath { get; set; } = string.Empty;
        public string Category { get; set; } = "Programs";
        public string FileTypeCode { get; set; } = "BIN";
        public string QueueName { get; set; } = "Main";
        public long TotalBytes { get; set; }
        public long DownloadedBytes { get; set; }
        public DownloadState State { get; set; }
        public AvSecurityState AvState { get; set; }
        public bool MotWApplied { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string ExpectedChecksum { get; set; } = string.Empty;
        public string PreferredFormatId { get; set; } = string.Empty;
        public bool IsTorrent { get; set; }
        public List<string> MirrorUrls { get; set; } = new();
    }

    public static void ExportBackup(string filePath, AppOptions options, IReadOnlyList<DownloadItem> downloads)
    {
        var bundle = new BackupBundle
        {
            Options = options,
            Downloads = downloads.Select(d => new BackupDownloadRecord
            {
                FileName = d.FileName,
                Url = d.Url,
                SavePath = d.SavePath,
                Category = d.Category,
                FileTypeCode = d.FileTypeCode,
                QueueName = d.QueueName,
                TotalBytes = d.TotalBytes,
                DownloadedBytes = d.DownloadedBytes,
                State = d.State,
                AvState = d.AvState,
                MotWApplied = d.MotWApplied,
                Sha256 = d.Sha256,
                ExpectedChecksum = d.ExpectedChecksum,
                PreferredFormatId = d.PreferredFormatId,
                IsTorrent = d.IsTorrent,
                MirrorUrls = d.MirrorUrls.ToList()
            }).ToList()
        };

        File.WriteAllText(filePath, JsonSerializer.Serialize(bundle, JsonOpts));
    }

    public static (AppOptions? Options, List<DownloadItem> Downloads) ImportBackup(string filePath)
    {
        string json = File.ReadAllText(filePath);
        var bundle = JsonSerializer.Deserialize<BackupBundle>(json, JsonOpts)
                     ?? throw new InvalidDataException("Invalid ShieldDM backup file.");

        var items = new List<DownloadItem>();
        foreach (var r in bundle.Downloads)
        {
            if (string.IsNullOrWhiteSpace(r.Url)) continue;
            string safeName = FileNameSanitizer.Sanitize(r.FileName, "restored.bin");
            var item = new DownloadItem
            {
                FileName = safeName,
                Url = r.Url,
                SavePath = r.SavePath,
                Category = r.Category,
                FileTypeCode = r.FileTypeCode,
                QueueName = r.QueueName,
                TotalBytes = r.TotalBytes,
                DownloadedBytes = r.DownloadedBytes,
                State = r.State == DownloadState.Downloading ? DownloadState.Paused : r.State,
                AvState = r.AvState,
                MotWApplied = r.MotWApplied,
                Sha256 = r.Sha256,
                ExpectedChecksum = r.ExpectedChecksum,
                PreferredFormatId = r.PreferredFormatId,
                IsTorrent = r.IsTorrent,
                LatestLog = $"[{DateTime.Now:HH:mm:ss}] Restored from backup"
            };
            foreach (var m in r.MirrorUrls) item.MirrorUrls.Add(m);
            items.Add(item);
        }

        return (bundle.Options, items);
    }
}
