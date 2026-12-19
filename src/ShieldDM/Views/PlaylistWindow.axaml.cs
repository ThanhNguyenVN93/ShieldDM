using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using ShieldDM.Services;
using ShieldDM.ViewModels;

namespace ShieldDM.Views;

public partial class SelectablePlaylistEntry : ObservableObject
{
    [ObservableProperty] private bool _isSelected = true;
    public int Index { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string DurationDisplay { get; init; } = "-";
}

public partial class PlaylistWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ObservableCollection<SelectablePlaylistEntry> _entries = new();

    public PlaylistWindow() : this(new MainViewModel(), null) { }

    public PlaylistWindow(MainViewModel vm, string? initialUrl = null)
    {
        _vm = vm;
        InitializeComponent();
        EntriesGrid.ItemsSource = _entries;
        SaveFolderBox.Text = _vm.Options.VideoFolder;

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            PlaylistUrlBox.Text = initialUrl;
            Opened += async (_, _) => await LoadPlaylistAsync();
        }
    }

    private async void OnFetchClick(object? sender, RoutedEventArgs e) => await LoadPlaylistAsync();

    private async Task LoadPlaylistAsync()
    {
        string url = PlaylistUrlBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            StatusText.Text = "Enter a playlist URL";
            return;
        }

        FetchBtn.IsEnabled = false;
        StatusText.Text = "Loading playlist...";
        _entries.Clear();

        try
        {
            var info = await YtDlpEngine.FetchPlaylistEntriesAsync(url);
            if (info is null || info.Entries.Count == 0)
            {
                StatusText.Text = "No videos found in playlist";
                return;
            }

            string safePlaylist = FileNameSanitizer.Sanitize(info.Title, "Playlist");
            SaveFolderBox.Text = Path.Combine(_vm.Options.VideoFolder, safePlaylist);

            foreach (var entry in info.Entries)
            {
                _entries.Add(new SelectablePlaylistEntry
                {
                    IsSelected = true,
                    Index = entry.Index,
                    Title = entry.Title,
                    Url = entry.Url,
                    DurationDisplay = entry.DurationDisplay
                });
            }

            StatusText.Text = $"{info.Entries.Count} video(s) loaded";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error: {ex.Message}";
        }
        finally
        {
            FetchBtn.IsEnabled = true;
        }
    }

    private async void OnBrowseFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose Playlist Save Folder",
            AllowMultiple = false
        });
        var chosen = folders.FirstOrDefault()?.Path.LocalPath;
        if (!string.IsNullOrWhiteSpace(chosen))
            SaveFolderBox.Text = chosen;
    }

    private void OnSelectAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _entries) item.IsSelected = true;
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _entries) item.IsSelected = false;
    }

    private void OnQueueLaterClick(object? sender, RoutedEventArgs e) => EnqueueSelected(startNow: false);
    private void OnStartQueueNowClick(object? sender, RoutedEventArgs e) => EnqueueSelected(startNow: true);

    private void EnqueueSelected(bool startNow)
    {
        var selected = _entries.Where(e => e.IsSelected).ToList();
        if (selected.Count == 0) return;

        string quality = QualityCombo.SelectedItem as string ?? "Best MP4 (1080p/4K)";
        string formatId = quality switch
        {
            "720p HD (MP4)" => "max720",
            "480p (MP4)" => "max480",
            "MP3 Audio" => "audio",
            _ => string.Empty
        };
        string ext = formatId == "audio" ? "mp3" : "mp4";
        string cat = formatId == "audio" ? "Music" : "Video";
        string folder = SaveFolderBox.Text?.Trim() ?? _vm.Options.VideoFolder;

        foreach (var item in selected)
        {
            string fileName = FileNameSanitizer.Sanitize($"{item.Index:00} - {item.Title}.{ext}", $"video_{item.Index}.{ext}");
            string savePath = Path.Combine(folder, fileName);
            _vm.AddNewDownload(
                item.Url,
                fileName,
                cat,
                "Main",
                savePath,
                string.Empty,
                startImmediately: false,
                preferredFormatId: formatId);
        }

        if (startNow)
        {
            _vm.StartQueueCommand.Execute(null);
        }

        Close(true);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close(false);
}
