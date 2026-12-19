using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ShieldDM.Models;

namespace ShieldDM.Views;

public partial class DesktopToastWindow : Window
{
    private readonly DownloadItem _item;
    private readonly DispatcherTimer _autoCloseTimer;

    public DesktopToastWindow() : this(new DownloadItem()) { }

    public DesktopToastWindow(DownloadItem item)
    {
        _item = item;
        InitializeComponent();

        FileNameText.Text = item.FileName;
        if (item.IsBlocked)
        {
            ToastCard.BorderBrush = new SolidColorBrush(Color.Parse("#EF4444"));
            HeaderText.Foreground = new SolidColorBrush(Color.Parse("#FCA5A5"));
            HeaderText.Text = $"⚠ Threat Blocked ({item.ThreatName})";
            OpenFileBtn.IsVisible = false;
        }
        else
        {
            HeaderText.Text = $"Download Complete • {item.AvStatusDisplay}";
            OpenFileBtn.IsEnabled = item.CanOpenFile;
        }

        var screen = Screens.Primary;
        if (screen is not null)
        {
            Position = new PixelPoint(
                screen.WorkingArea.Right - 376,
                screen.WorkingArea.Bottom - 132);
        }

        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _autoCloseTimer.Tick += (_, _) =>
        {
            _autoCloseTimer.Stop();
            Close();
        };
        _autoCloseTimer.Start();

        PointerEntered += (_, _) => _autoCloseTimer.Stop();
        PointerExited += (_, _) => _autoCloseTimer.Start();
        Closed += (_, _) => _autoCloseTimer.Stop();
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
