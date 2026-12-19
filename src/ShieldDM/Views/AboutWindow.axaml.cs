using Avalonia.Controls;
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
        if (AppUpdaterService.IsUpdateStagedReady())
        {
            CheckUpdateBtn.Content = "Install Ready Update";
            UpdateStatusText.Text = "A verified update is staged and ready to install.";
        }
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        try
        {
            if (AppUpdaterService.IsUpdateStagedReady() && _pendingUpdate is null)
            {
                UpdateStatusText.Text = "Applying staged update & restarting...";
                AppUpdaterService.LaunchSwapScriptAndExit(
                    Path.Combine(AppUpdaterService.StagingRootDir, "extracted"),
                    AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
                Environment.Exit(0);
                return;
            }

            if (_pendingUpdate is not null && _pendingUpdate.UpdateAvailable)
            {
                UpdateStatusText.Text = $"Downloading {_pendingUpdate.LatestVersion}...";
                bool staged = await _updater.DownloadAndStageUpdateAsync(_pendingUpdate, AppUpdaterService.StagingRootDir);
                if (staged)
                {
                    UpdateStatusText.Text = "Applying update & restarting...";
                    AppUpdaterService.LaunchSwapScriptAndExit(
                        Path.Combine(AppUpdaterService.StagingRootDir, "extracted"),
                        AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
                    Environment.Exit(0);
                    return;
                }

                UpdateStatusText.Text = "Auto-update verification failed; open Releases page.";
                _pendingUpdate = null;
                CheckUpdateBtn.Content = "Check for Updates";
                return;
            }

            UpdateStatusText.Text = "Checking...";
            var res = await _updater.CheckForUpdateAsync();
            if (res is null)
            {
                UpdateStatusText.Text = "Offline or GitHub unreachable.";
            }
            else if (!res.UpdateAvailable)
            {
                UpdateStatusText.Text = $"Up to date ({AppUpdaterService.CurrentVersion.ToString(3)}).";
            }
            else
            {
                _pendingUpdate = res;
                CheckUpdateBtn.Content = $"Install {res.LatestVersion}";
                UpdateStatusText.Text = $"New version {res.LatestVersion} ready!";
            }
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
