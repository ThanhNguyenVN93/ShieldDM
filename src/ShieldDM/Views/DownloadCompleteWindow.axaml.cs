using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ShieldDM.Models;

namespace ShieldDM.Views;

public partial class DownloadCompleteWindow : Window
{
    private readonly DownloadItem _item;

    public DownloadCompleteWindow() : this(new DownloadItem()) { }

    public DownloadCompleteWindow(DownloadItem item, bool useVietnamese = false)
    {
        _item = item;
        InitializeComponent();

        Title = useVietnamese ? $"Tải hoàn tất — {item.FileName}" : $"Download Complete — {item.FileName}";
        UrlText.Text = item.Url;
        FileInfoText.Text = $"{item.FileName}  ({item.SizeDisplay})";
        SavePathText.Text = item.SavePath;

        string shortHash = !string.IsNullOrWhiteSpace(item.Sha256) && item.Sha256.Length > 16
            ? item.Sha256[..16] + "..."
            : (item.Sha256 ?? "-");
        SecurityText.Text = $"{item.AvStatusDisplay}  •  SHA-256: {shortHash}";

        if (useVietnamese)
        {
            OpenFileBtn.Content = "Mở file";
            OpenFolderBtn.Content = "Mở thư mục";
            CloseBtn.Content = "Đóng";
        }

        if (item.IsBlocked)
        {
            BannerBorder.Background = new SolidColorBrush(Color.Parse("#2A1215"));
            BannerBorder.BorderBrush = new SolidColorBrush(Color.Parse("#EF4444"));
            TitleText.Foreground = new SolidColorBrush(Color.Parse("#FCA5A5"));
            TitleText.Text = useVietnamese
                ? $"⚠ Đã chặn mối đe dọa — {item.ThreatName}"
                : $"⚠ Threat Blocked — {item.ThreatName}";
            SubtitleText.Text = useVietnamese
                ? "File đã bị cách ly trong Quarantine bởi AV Shield và không thể mở."
                : "File was isolated in Quarantine by AV Shield and cannot be opened.";
            OpenFileBtn.IsVisible = false;
        }
        else
        {
            TitleText.Text = useVietnamese
                ? $"Tải hoàn tất • {item.AvStatusDisplay}"
                : $"Download Complete • {item.AvStatusDisplay}";
            SubtitleText.Text = item.AvState == AvSecurityState.Clean
                ? (useVietnamese
                    ? "Đã kiểm tra an toàn bởi AV Shield (MotW + AMSI + Defender)."
                    : "Verified safe by AV Shield (MotW + AMSI + Defender).")
                : (useVietnamese
                    ? "Đã tải xong. Kiểm tra trạng thái AV trước khi mở."
                    : "Download finished. Check AV status before opening.");
            OpenFileBtn.IsEnabled = item.CanOpenFile;
        }
    }

    private void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        if (!_item.CanOpenFile || string.IsNullOrWhiteSpace(_item.SavePath) || !File.Exists(_item.SavePath))
            return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _item.SavePath,
                UseShellExecute = true
            });
            Close();
        }
        catch { }
    }

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        string? dir = !string.IsNullOrWhiteSpace(_item.SavePath) ? Path.GetDirectoryName(_item.SavePath) : null;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = File.Exists(_item.SavePath) ? $"/select,\"{_item.SavePath}\"" : $"\"{dir}\"",
                UseShellExecute = true
            });
            Close();
        }
        catch { }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
