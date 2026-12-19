using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using ShieldDM.Services;
using ShieldDM.ViewModels;
using ShieldDM.Views;

namespace ShieldDM;

public partial class App : Application
{
    public static SingleInstanceService? SingleInstance { get; set; }
    public static string[] InitialArgs { get; set; } = Array.Empty<string>();
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _trayStatusItem;
    private DispatcherTimer? _trayTimer;
    private readonly List<Window> _hiddenProgressWindows = new();
    private bool _allowExit;

    public void RequestShutdown()
    {
        _allowExit = true;
        _trayTimer?.Stop();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    public void HideToTray(Window? progressWindow = null)
    {
        if (progressWindow is not null)
        {
            if (!_hiddenProgressWindows.Contains(progressWindow))
                _hiddenProgressWindows.Add(progressWindow);
            progressWindow.Hide();
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow is not null)
            desktop.MainWindow.Hide();
    }

    public void RestoreFromTray(Window? mainWindow)
    {
        if (mainWindow is not null)
        {
            if (mainWindow.WindowState == WindowState.Minimized)
                mainWindow.WindowState = WindowState.Normal;
            mainWindow.Show();
            mainWindow.Activate();
        }

        foreach (var w in _hiddenProgressWindows.ToList())
        {
            if (w.IsVisible) continue;
            if (w.WindowState == WindowState.Minimized)
                w.WindowState = WindowState.Normal;
            w.Show();
            w.Activate();
        }
        _hiddenProgressWindows.Clear();
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            var mainWindow = new MainWindow
            {
                DataContext = vm
            };
            bool startMinimized = InitialArgs.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
            if (startMinimized)
            {
                mainWindow.WindowState = WindowState.Minimized;
                EventHandler? hideOnce = null;
                hideOnce = (_, _) =>
                {
                    mainWindow.Opened -= hideOnce;
                    mainWindow.Hide();
                };
                mainWindow.Opened += hideOnce;
            }
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = mainWindow;

            mainWindow.Closing += (_, e) =>
            {
                if (!_allowExit && e.CloseReason == WindowCloseReason.WindowClosing)
                {
                    e.Cancel = true;
                    mainWindow.Hide();
                }
            };

            SetupTrayIcon(desktop, mainWindow, vm);

            if (InitialArgs.Length > 0)
            {
                Dispatcher.UIThread.Post(() => vm.HandleExternalArguments(InitialArgs));
            }

            if (SingleInstance is not null)
            {
                SingleInstance.SetHandler(args =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (mainWindow.WindowState == WindowState.Minimized)
                            mainWindow.WindowState = WindowState.Normal;
                        mainWindow.Show();
                        mainWindow.Activate();
                        vm.HandleExternalArguments(args);
                    });
                });
            }

            desktop.Exit += (_, _) =>
            {
                _trayIcon?.Dispose();
                vm.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, MainWindow mainWindow, MainViewModel vm)
    {
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://ShieldDM/Assets/shielddm.ico"));
            var menu = new NativeMenu();

            var showItem = new NativeMenuItem("Show ShieldDM");
            showItem.Click += (_, _) => RestoreFromTray(mainWindow);

            _trayStatusItem = new NativeMenuItem("No active downloads");
            _trayStatusItem.Click += (_, _) => RestoreFromTray(mainWindow);

            var addUrlItem = new NativeMenuItem("Add URL...");
            addUrlItem.Click += (_, _) =>
            {
                mainWindow.Show();
                mainWindow.Activate();
                vm.OpenAddUrlCommand.Execute(null);
            };

            var dropTargetItem = new NativeMenuItem("Show / Hide Drop Target");
            dropTargetItem.Click += (_, _) => vm.ToggleDropBasketCommand.Execute(null);

            var speedMenu = new NativeMenu();
            foreach (var (label, kbps) in new (string, int)[]
            {
                ("Unlimited (Full Speed)", 0),
                ("5 MB/s (5120 KB/s)", 5120),
                ("2 MB/s (2048 KB/s)", 2048),
                ("1 MB/s (1024 KB/s)", 1024),
                ("512 KB/s (Snail Mode)", 512)
            })
            {
                var preset = new NativeMenuItem(label);
                int captured = kbps;
                preset.Click += (_, _) => vm.SetQuickSpeedLimit(captured);
                speedMenu.Items.Add(preset);
            }
            var speedLimiterItem = new NativeMenuItem("Speed Limiter") { Menu = speedMenu };

            var startQueueItem = new NativeMenuItem("Start Queue");
            startQueueItem.Click += (_, _) => vm.StartQueueCommand.Execute(null);

            var stopAllItem = new NativeMenuItem("Pause All");
            stopAllItem.Click += (_, _) => vm.StopAllCommand.Execute(null);

            var quarantineItem = new NativeMenuItem("Manage Quarantine...");
            quarantineItem.Click += (_, _) =>
            {
                mainWindow.Show();
                mainWindow.Activate();
                vm.OpenQuarantineCommand.Execute(null);
            };

            var aboutItem = new NativeMenuItem("About ShieldDM");
            aboutItem.Click += (_, _) =>
            {
                mainWindow.Show();
                mainWindow.Activate();
                vm.OpenAboutCommand.Execute(null);
            };

            var exitItem = new NativeMenuItem("Exit");
            exitItem.Click += (_, _) => RequestShutdown();

            menu.Items.Add(_trayStatusItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(showItem);
            menu.Items.Add(addUrlItem);
            menu.Items.Add(dropTargetItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(speedLimiterItem);
            menu.Items.Add(startQueueItem);
            menu.Items.Add(stopAllItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(quarantineItem);
            menu.Items.Add(aboutItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "ShieldDM — High-Speed Download Manager & AV Shield",
                Menu = menu,
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => RestoreFromTray(mainWindow);

            _trayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _trayTimer.Tick += (_, _) => UpdateTrayProgressInfo(vm);
            _trayTimer.Start();
        }
        catch
        {
            // Non-fatal if tray icon unavailable
        }
    }

    private void UpdateTrayProgressInfo(MainViewModel vm)
    {
        if (_trayIcon is null) return;
        var active = vm.FilteredDownloads
            .Where(d => d.State is Models.DownloadState.Downloading or Models.DownloadState.Scanning)
            .ToList();

        if (active.Count == 0)
        {
            _trayIcon.ToolTipText = "ShieldDM — High-Speed Download Manager & AV Shield";
            if (_trayStatusItem is not null)
                _trayStatusItem.Header = "No active downloads";
            return;
        }

        var first = active[0];
        string shortName = first.FileName.Length > 28 ? first.FileName[..25] + "..." : first.FileName;
        string summary = active.Count == 1
            ? $"{shortName} ({first.ProgressPercent:0.0}% · {first.TransferRateDisplay} · ETA {first.TimeLeftDisplay})"
            : $"{active.Count} active · {shortName} ({first.ProgressPercent:0.0}%) + {active.Count - 1} more";

        string tooltip = $"ShieldDM — {summary}";
        if (tooltip.Length > 127)
            tooltip = tooltip[..124] + "...";

        _trayIcon.ToolTipText = tooltip;
        if (_trayStatusItem is not null)
            _trayStatusItem.Header = $"Downloading: {summary}";
    }
}
