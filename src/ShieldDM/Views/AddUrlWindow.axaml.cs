using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ShieldDM.Models;
using ShieldDM.ViewModels;

namespace ShieldDM.Views;

public partial class AddUrlWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly PendingDownloadRequest? _prefill;
    private CancellationTokenSource? _titleResolveCts;

    public AddUrlWindow() : this(new MainViewModel()) { }

    public AddUrlWindow(MainViewModel vm, PendingDownloadRequest prefill)
    {
        _vm = vm;
        _prefill = prefill;
        InitializeComponent();
        Closed += (_, _) =>
        {
            _titleResolveCts?.Cancel();
            _titleResolveCts?.Dispose();
        };

        UrlBox.Text = prefill.Url;
        FileNameBox.Text = prefill.FileName;
        CategoryCombo.SelectedItem = prefill.Category;
        SavePathBox.Text = prefill.SavePath;
        if (prefill.InitialTotalBytes > 0)
        {
            SizeBadgeText.Text = $"Size: {DownloadItem.FormatBytes(prefill.InitialTotalBytes)}";
        }
    }

    public AddUrlWindow(MainViewModel vm, string? initialUrl = null)
    {
        _vm = vm;
        InitializeComponent();
        Closed += (_, _) =>
        {
            _titleResolveCts?.Cancel();
            _titleResolveCts?.Dispose();
        };

        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            UrlBox.Text = initialUrl;
        }
        else
        {
            UrlBox.Text = "https://github.com/notepad-plus-plus/notepad-plus-plus/releases/download/v8.7/npp.8.7.Installer.x64.exe";
            Opened += async (_, _) => await TryPrefillFromClipboardAsync();
        }
    }

    private async void OnBrowseFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose Download Folder",
            AllowMultiple = false
        });

        var chosen = folders.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(chosen)) return;

        string currentName = !string.IsNullOrWhiteSpace(FileNameBox.Text)
            ? FileNameBox.Text.Trim()
            : Path.GetFileName(SavePathBox.Text ?? "download.bin");
        SavePathBox.Text = Path.Combine(chosen, currentName);

        // Remember chosen folder for this category
        string cat = CategoryCombo.SelectedItem as string ?? "Programs";
        switch (cat)
        {
            case "Compressed": _vm.Options.CompressedFolder = chosen; break;
            case "Documents": _vm.Options.DocumentsFolder = chosen; break;
            case "Music": _vm.Options.MusicFolder = chosen; break;
            case "Video": _vm.Options.VideoFolder = chosen; break;
            case "Programs": _vm.Options.ProgramsFolder = chosen; break;
            default: _vm.Options.DefaultSaveFolder = chosen; break;
        }
        _vm.SaveOptions();
    }

    private async Task TryPrefillFromClipboardAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
#pragma warning disable CS0618
            var text = (await clipboard.GetTextAsync())?.Trim();
#pragma warning restore CS0618
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\n')) return;

            if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                UrlBox.Text = text;
                UrlBox.SelectAll();
            }
        }
        catch
        {
            // Ignore clipboard access errors
        }
    }

    private void OnUrlTextChanged(object? sender, TextChangedEventArgs e)
    {
        var url = UrlBox.Text?.Trim() ?? "";
        if (_prefill is not null && string.Equals(url, _prefill.Url, StringComparison.Ordinal))
        {
            // Keep prefilled filename, category, and save path from Extension quality picker
            return;
        }

        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            FileNameBox.Text = "magnet_download.torrent";
            CategoryCombo.SelectedItem = "Torrents";
            return;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var existing = _vm.FindCompletedByUrl(url);
            if (existing is not null)
            {
                DuplicateHintText.Text = $"Note: Already downloaded as '{existing.Value.FileName}' ({existing.Value.SavePath}). Starting will save a numbered copy.";
                DuplicateHintText.IsVisible = true;
            }
            else
            {
                DuplicateHintText.IsVisible = false;
            }

            var batchPreview = ExpandBatchPattern(url);
            if (batchPreview.Count > 1)
            {
                SizeBadgeText.Text = $"Batch: {batchPreview.Count} files";
            }
            else if (_prefill is null)
            {
                SizeBadgeText.Text = string.Empty;
            }

            if (Services.YtDlpEngine.IsPlaylistUrl(url))
            {
                SizeBadgeText.Text = "Playlist URL detected";
            }

            if (Services.YtDlpEngine.IsVideoSiteUrl(url))
            {
                CategoryCombo.SelectedItem = "Video";
                string videoName = Services.YtDlpEngine.GuessSuggestedFileName(uri);
                SetFileNameAndSavePath(videoName, _vm.Options.VideoFolder);
                _ = ResolveVideoTitleInBackgroundAsync(url);
                return;
            }

            _titleResolveCts?.Cancel();
            var seg = Path.GetFileName(uri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(seg))
            {
                SetFileNameAndSavePath(seg, _vm.Options.ProgramsFolder);
            }
        }
    }

    private void SetFileNameAndSavePath(string fileName, string folder)
    {
        FileNameBox.Text = fileName;
        SavePathBox.Text = Path.Combine(folder, fileName);
    }

    private static List<string> ExpandBatchPattern(string url)
    {
        var extracted = Services.BatchLinkExtractor.ExtractUrls(url);
        if (extracted.Count > 1)
            return extracted;

        var m = Regex.Match(url, @"\[(\d+)-(\d+)\]");
        if (!m.Success) return [url];

        if (!int.TryParse(m.Groups[1].Value, out int start) || !int.TryParse(m.Groups[2].Value, out int end) || end < start)
            return [url];

        int width = m.Groups[1].Value.Length;
        int count = Math.Min(200, end - start + 1);
        var list = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            string num = (start + i).ToString().PadLeft(width, '0');
            list.Add(url[..m.Index] + num + url[(m.Index + m.Length)..]);
        }
        return list;
    }

    private async Task ResolveVideoTitleInBackgroundAsync(string url)
    {
        _titleResolveCts?.Cancel();
        _titleResolveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _titleResolveCts = cts;

        try
        {
            string? title = await Services.YtDlpEngine.ResolveVideoTitleAsync(url, cts.Token);
            if (cts.IsCancellationRequested || string.IsNullOrWhiteSpace(title))
                return;

            string resolvedFileName = title.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                ? title
                : $"{title}.mp4";

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested) return;
                if (!string.Equals(UrlBox.Text?.Trim(), url, StringComparison.Ordinal)) return;
                SetFileNameAndSavePath(resolvedFileName, _vm.Options.VideoFolder);
            });
        }
        catch (OperationCanceledException)
        {
            // Ignore cancelled lookup
        }
        catch
        {
            // Keep fallback name
        }
    }

    private void OnStartDownloadClick(object? sender, RoutedEventArgs e) => Submit(startImmediately: true);
    private void OnDownloadLaterClick(object? sender, RoutedEventArgs e) => Submit(startImmediately: false);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void Submit(bool startImmediately)
    {
        var url = UrlBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url)) return;

        if (Services.YtDlpEngine.IsPlaylistUrl(url) && url.Contains("/playlist", StringComparison.OrdinalIgnoreCase))
        {
            _vm.OpenPlaylistForUrl(url);
            Close(true);
            return;
        }

        var fileName = FileNameBox.Text?.Trim() ?? "download.bin";
        var category = CategoryCombo.SelectedItem as string ?? "Programs";
        var queue = QueueCombo.SelectedItem as string ?? "Main";
        var savePath = SavePathBox.Text?.Trim() ?? Path.Combine(_vm.Options.DefaultSaveFolder, fileName);
        var checksum = ChecksumBox.Text?.Trim() ?? "";

        var batchUrls = ExpandBatchPattern(url);
        if (batchUrls.Count > 1)
        {
            string dir = Path.GetDirectoryName(savePath) ?? _vm.Options.DefaultSaveFolder;
            foreach (var bUrl in batchUrls)
            {
                string bName = Uri.TryCreate(bUrl, UriKind.Absolute, out var bUri)
                    ? Services.FileNameSanitizer.Sanitize(Path.GetFileName(bUri.AbsolutePath), "batch_file.bin")
                    : "batch_file.bin";
                _vm.AddNewDownload(bUrl, bName, category, queue, Path.Combine(dir, bName), string.Empty, startImmediately);
            }
            Close(true);
            return;
        }

        var mirrors = (MirrorsBox.Text ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _vm.AddNewDownload(
            url,
            fileName,
            category,
            queue,
            savePath,
            checksum,
            startImmediately,
            _prefill?.Referrer,
            _prefill?.UserAgent,
            _prefill?.CookiesHeader,
            _prefill?.PreferredFormatId,
            _prefill?.InitialTotalBytes ?? 0,
            _prefill?.IsSubtitle ?? false,
            _prefill?.SubLang,
            mirrors,
            _prefill?.PasswordHints);
        Close(true);
    }
}
