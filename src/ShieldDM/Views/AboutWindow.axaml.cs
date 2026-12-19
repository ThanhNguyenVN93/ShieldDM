using Avalonia.Controls;
using Avalonia.Interactivity;
using ShieldDM.Services;

namespace ShieldDM.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "Checking...";
        try
        {
            var updater = new AppUpdaterService();
            var res = await updater.CheckForUpdateAsync();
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
                UpdateStatusText.Text = $"New version {res.LatestVersion} available!";
            }
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
