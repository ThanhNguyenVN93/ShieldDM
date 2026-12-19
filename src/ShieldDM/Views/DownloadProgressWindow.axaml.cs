using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ShieldDM.Models;
using ShieldDM.ViewModels;
using Path = System.IO.Path;

namespace ShieldDM.Views;

public partial class DownloadProgressWindow : Window
{
    private readonly DownloadItem _item;
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _graphTimer;
    private readonly Queue<double> _speedHistory = new();
    private double _peakBps;

    public DownloadProgressWindow() : this(new DownloadItem(), new MainViewModel()) { }

    public DownloadProgressWindow(DownloadItem item, MainViewModel vm)
    {
        _item = item;
        _vm = vm;
        DataContext = item;
        InitializeComponent();

        for (int i = 0; i < 40; i++) _speedHistory.Enqueue(0);

        _graphTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _graphTimer.Tick += (_, _) => UpdateSpeedGraph();
        _graphTimer.Start();
        Closed += (_, _) => _graphTimer.Stop();
    }

    private void UpdateSpeedGraph()
    {
        double bps = _item.State == DownloadState.Downloading ? _item.SpeedBytesPerSec : 0;
        if (bps > _peakBps) _peakBps = bps;
        PeakSpeedText.Text = $"Peak: {DownloadItem.FormatBytes((long)_peakBps)}/s";

        _speedHistory.Dequeue();
        _speedHistory.Enqueue(bps);

        double w = SpeedGraphCanvas.Bounds.Width;
        double h = SpeedGraphCanvas.Bounds.Height;
        if (w <= 10 || h <= 10) return;

        double maxVal = Math.Max(1024, _speedHistory.Max());
        var pts = new Points();
        int idx = 0;
        int count = _speedHistory.Count;
        foreach (double val in _speedHistory)
        {
            double x = idx * (w / Math.Max(1, count - 1));
            double y = h - Math.Clamp(val / maxVal, 0, 1) * (h - 4) - 2;
            pts.Add(new Point(x, y));
            idx++;
        }

        SpeedGraphCanvas.Children.Clear();
        SpeedGraphCanvas.Children.Add(new Polyline
        {
            Points = pts,
            Stroke = new SolidColorBrush(Color.Parse("#0EA5E9")),
            StrokeThickness = 2
        });
    }

    private void OnResumeClick(object? sender, RoutedEventArgs e)
    {
        _vm.SelectedDownload = _item;
        _vm.ResumeSelectedCommand.Execute(null);
    }

    private void OnPauseClick(object? sender, RoutedEventArgs e)
    {
        _vm.SelectedDownload = _item;
        _vm.StopSelectedCommand.Execute(null);
    }

    private void OnMinimizeToTrayClick(object? sender, RoutedEventArgs e)
    {
        if (Avalonia.Application.Current is App app)
            app.HideToTray(this);
        else
            Hide();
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
        }
        catch { }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
