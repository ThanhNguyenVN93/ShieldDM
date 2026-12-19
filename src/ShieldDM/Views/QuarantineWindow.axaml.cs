using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ShieldDM.Models;
using ShieldDM.Services;

namespace ShieldDM.Views;

public sealed class QuarantineEntry
{
    public string OriginalName { get; init; } = string.Empty;
    public string SizeDisplay { get; init; } = string.Empty;
    public string QuarantinedAt { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
}

public partial class QuarantineWindow : Window
{
    private readonly string _quarantineDir;
    private readonly ObservableCollection<QuarantineEntry> _entries = new();

    public QuarantineWindow() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShieldDM", ".shielddm"))
    {
    }

    public QuarantineWindow(string dataDirectory)
    {
        _quarantineDir = Path.Combine(dataDirectory, "Quarantine");
        InitializeComponent();
        QuarantineGrid.ItemsSource = _entries;
        LoadEntries();
    }

    private void LoadEntries()
    {
        _entries.Clear();
        if (Directory.Exists(_quarantineDir))
        {
            foreach (var file in Directory.GetFiles(_quarantineDir).OrderByDescending(File.GetLastWriteTime))
            {
                var info = new FileInfo(file);
                string name = info.Name;
                if (name.EndsWith(".quarantined", StringComparison.OrdinalIgnoreCase))
                    name = name[..^".quarantined".Length];
                int underscore = name.IndexOf('_');
                if (underscore == 32) // 32-char Guid prefix
                    name = name[(underscore + 1)..];

                _entries.Add(new QuarantineEntry
                {
                    OriginalName = FileNameSanitizer.Sanitize(name, "restored_file.bin"),
                    SizeDisplay = DownloadItem.FormatBytes(info.Length),
                    QuarantinedAt = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    FullPath = info.FullName
                });
            }
        }
        SummaryText.Text = $"{_entries.Count} file(s)";
    }

    private async void OnRestoreClick(object? sender, RoutedEventArgs e)
    {
        if (QuarantineGrid.SelectedItem is not QuarantineEntry entry || !File.Exists(entry.FullPath))
            return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = $"Restore '{entry.OriginalName}' to Folder",
            AllowMultiple = false
        });
        var destDir = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(destDir)) return;

        try
        {
            string destPath = Path.Combine(destDir, entry.OriginalName);
            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(entry.FullPath, destPath);
            LoadEntries();
        }
        catch (Exception ex)
        {
            SummaryText.Text = $"Restore error: {ex.Message}";
        }
    }

    private void OnDeleteOneClick(object? sender, RoutedEventArgs e)
    {
        if (QuarantineGrid.SelectedItem is not QuarantineEntry entry) return;
        try
        {
            if (File.Exists(entry.FullPath))
                File.Delete(entry.FullPath);
            LoadEntries();
        }
        catch (Exception ex)
        {
            SummaryText.Text = $"Delete error: {ex.Message}";
        }
    }

    private void OnPurgeAllClick(object? sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(_quarantineDir)) return;
        foreach (var file in Directory.GetFiles(_quarantineDir))
        {
            try { File.Delete(file); } catch { }
        }
        LoadEntries();
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => LoadEntries();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
