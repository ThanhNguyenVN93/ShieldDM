using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ShieldDM.Models;
using ShieldDM.Services;

namespace ShieldDM.Views;

public partial class OptionsWindow : Window
{
    private readonly AppOptions _options;

    public OptionsWindow() : this(new AppOptions()) { }

    public OptionsWindow(AppOptions options, int initialTabIndex = 4)
    {
        _options = options;
        DataContext = options;
        InitializeComponent();
        SelectTabByIndex(initialTabIndex);
    }

    private void SelectTabByIndex(int index)
    {
        var radio = index switch
        {
            0 => TabProxy,
            1 => TabLogins,
            2 => TabDialUp,
            3 => TabSounds,
            4 => TabGeneral,
            5 => TabFileTypes,
            6 => TabSaveTo,
            7 => TabDownloads,
            8 => TabConnection,
            _ => TabGeneral
        };
        radio.IsChecked = true;
        ShowPanelForRadio(radio);
    }

    private void OnTabSelected(object? sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb)
            ShowPanelForRadio(rb);
    }

    private void ShowPanelForRadio(RadioButton rb)
    {
        PanelProxy.IsVisible = rb == TabProxy;
        PanelLogins.IsVisible = rb == TabLogins;
        PanelDialUp.IsVisible = rb == TabDialUp;
        PanelSounds.IsVisible = rb == TabSounds;
        PanelGeneral.IsVisible = rb == TabGeneral;
        PanelFileTypes.IsVisible = rb == TabFileTypes;
        PanelSaveTo.IsVisible = rb == TabSaveTo;
        PanelDownloads.IsVisible = rb == TabDownloads;
        PanelConnection.IsVisible = rb == TabConnection;
    }

    private async void OnEditVirusSettingsClick(object? sender, RoutedEventArgs e)
    {
        var dlg = new VirusSettingsWindow(_options);
        await dlg.ShowDialog(this);
    }

    private async void OnExportPortableClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export ShieldDM Portable Package",
            SuggestedFileName = "ShieldDM-Portable-1.0.0.zip",
            DefaultExtension = "zip",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("ZIP Archive") { Patterns = new[] { "*.zip" } }
            }
        });

        string? destPath = file?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(destPath))
            return;

        BtnExportPortable.IsEnabled = false;
        TxtPortableExportStatus.Foreground = Brushes.Gray;
        TxtPortableExportStatus.Text = "Packaging portable ZIP...";
        TxtPortableExportStatus.IsVisible = true;

        try
        {
            string sourceDir = AppContext.BaseDirectory;
            string? dataDir = _options.DataDirectory;
            var result = await Task.Run(() => PortablePackageService.ExportPortableZip(sourceDir, destPath, dataDir));
            double mb = result.ArchiveBytes / (1024.0 * 1024.0);
            TxtPortableExportStatus.Foreground = Brush.Parse("#16A34A");
            TxtPortableExportStatus.Text = $"Exported {result.FileCount} files ({mb:F1} MB) -> {Path.GetFileName(result.OutputPath)}";
        }
        catch (Exception ex)
        {
            TxtPortableExportStatus.Foreground = Brush.Parse("#DC2626");
            TxtPortableExportStatus.Text = $"Export failed: {ex.Message}";
        }
        finally
        {
            BtnExportPortable.IsEnabled = true;
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
