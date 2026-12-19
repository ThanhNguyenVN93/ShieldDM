using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using ShieldDM.Services;

namespace ShieldDM.Views;

public partial class AboutWindow : Window
{
    private readonly AppUpdaterService _updater = new();
    private AppUpdaterService.UpdateCheckResult? _pendingUpdate;

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version: {AppUpdaterService.CurrentVersion.ToString(3)} Full (Open Source)";
        LicenseUserText.Text = $"Licensed to: {Environment.UserName} (Lifetime Free)";

        if (AppUpdaterService.IsUpdateStagedReady())
        {
            CheckUpdateBtn.Content = "Install Ready Update";
            SetStatus("A verified update is staged and ready to install.");
        }
    }

    private void SetStatus(string text)
    {
        UpdateStatusText.Text = text;
        UpdateStatusText.IsVisible = !string.IsNullOrWhiteSpace(text);
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        try
        {
            if (AppUpdaterService.IsUpdateStagedReady() && _pendingUpdate is null)
            {
                ApplyStagedUpdateAndRestart();
                return;
            }

            if (_pendingUpdate is not null && _pendingUpdate.UpdateAvailable)
            {
                SetStatus($"Downloading {_pendingUpdate.LatestVersion}...");
                bool staged = await _updater.DownloadAndStageUpdateAsync(_pendingUpdate, AppUpdaterService.StagingRootDir);
                if (staged)
                {
                    ApplyStagedUpdateAndRestart();
                    return;
                }

                SetStatus("Auto-update verification failed; click Support or Home Site to download.");
                _pendingUpdate = null;
                CheckUpdateBtn.Content = "Check for Update";
                return;
            }

            SetStatus("Checking GitHub Releases...");
            var res = await _updater.CheckForUpdateAsync();
            if (res is null)
            {
                SetStatus("Offline or GitHub unreachable.");
            }
            else if (!res.UpdateAvailable)
            {
                SetStatus($"You are using the latest version (v{AppUpdaterService.CurrentVersion.ToString(3)}).");
            }
            else
            {
                _pendingUpdate = res;
                CheckUpdateBtn.Content = $"Install {res.LatestVersion}";
                SetStatus($"New version {res.LatestVersion} is available!");
            }
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void ApplyStagedUpdateAndRestart()
    {
        SetStatus("Applying update & restarting...");
        AppUpdaterService.LaunchSwapScriptAndExit(
            Path.Combine(AppUpdaterService.StagingRootDir, "extracted"),
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
        else
            Environment.Exit(0);
    }

    private void OnOpenHomeClick(object? sender, RoutedEventArgs e) =>
        OpenUrl("https://github.com/ThanhNguyenVN93/ShieldDM");

    private void OnOpenSupportClick(object? sender, RoutedEventArgs e) =>
        OpenUrl("https://github.com/ThanhNguyenVN93/ShieldDM/issues");

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
