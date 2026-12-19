using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using ShieldDM.Services;
using ShieldDM.ViewModels;

namespace ShieldDM.Views;

public partial class GrabbedLinkItem : ObservableObject
{
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _sizeDisplay = "-";
    [ObservableProperty] private string _availabilityStatus = "Unchecked";
    public string FileName { get; init; } = string.Empty;
    public string Extension { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
}

public partial class SiteGrabberWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ObservableCollection<GrabbedLinkItem> _items = new();

    public SiteGrabberWindow() : this(new MainViewModel()) { }

    public SiteGrabberWindow(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        LinksGrid.ItemsSource = _items;
    }

    private async void OnScanClick(object? sender, RoutedEventArgs e)
    {
        string rawUrl = PageUrlBox.Text?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            StatusText.Text = "Enter a valid HTTP/HTTPS URL";
            return;
        }

        var allowedExts = (ExtFilterBox.Text ?? string.Empty)
            .Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().TrimStart('.').ToUpperInvariant())
            .ToHashSet();

        ScanBtn.IsEnabled = false;
        StatusText.Text = "Scanning...";
        _items.Clear();

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");
            string html = await http.GetStringAsync(baseUri);

            var matches = Regex.Matches(html, @"(?:href|src)\s*=\s*[""']([^""'#]+)[""']", RegexOptions.IgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match m in matches)
            {
                string rawLink = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
                if (!Uri.TryCreate(baseUri, rawLink, out var absUri)) continue;
                if (absUri.Scheme != Uri.UriSchemeHttp && absUri.Scheme != Uri.UriSchemeHttps) continue;

                string cleanUrl = absUri.AbsoluteUri;
                if (!seen.Add(cleanUrl)) continue;

                string fileName = FileNameSanitizer.Sanitize(Path.GetFileName(absUri.AbsolutePath), "");
                string ext = Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
                if (string.IsNullOrEmpty(ext)) continue;
                if (allowedExts.Count > 0 && !allowedExts.Contains(ext)) continue;

                _items.Add(new GrabbedLinkItem
                {
                    IsSelected = true,
                    FileName = fileName,
                    Extension = ext,
                    Url = cleanUrl
                });
            }

            StatusText.Text = $"Found {_items.Count} matching link(s)";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Scan error: {ex.Message}";
        }
        finally
        {
            ScanBtn.IsEnabled = true;
        }
    }

    private async void OnCheckLinksClick(object? sender, RoutedEventArgs e)
    {
        if (_items.Count == 0) return;
        CheckLinksBtn.IsEnabled = false;
        StatusText.Text = "Checking link availability...";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShieldDM/1.0");
            using var sem = new SemaphoreSlim(6, 6);

            int onlineCount = 0;
            var tasks = _items.Select(async item =>
            {
                await sem.WaitAsync();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Head, item.Url);
                    using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                    if (resp.IsSuccessStatusCode)
                    {
                        long len = resp.Content.Headers.ContentLength ?? 0;
                        item.SizeDisplay = len > 0 ? Models.DownloadItem.FormatBytes(len) : "Unknown";
                        item.AvailabilityStatus = "✓ Online";
                        Interlocked.Increment(ref onlineCount);
                    }
                    else
                    {
                        item.AvailabilityStatus = $"✕ {(int)resp.StatusCode}";
                        item.IsSelected = false;
                    }
                }
                catch
                {
                    item.AvailabilityStatus = "✕ Offline";
                    item.IsSelected = false;
                }
                finally
                {
                    sem.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks);
            StatusText.Text = $"{onlineCount}/{_items.Count} online";
        }
        finally
        {
            CheckLinksBtn.IsEnabled = true;
        }
    }

    private void OnSelectAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsSelected = true;
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsSelected = false;
    }

    private void OnQueueSelectedClick(object? sender, RoutedEventArgs e)
    {
        var chosen = _items.Where(i => i.IsSelected).ToList();
        if (chosen.Count == 0) return;

        foreach (var item in chosen)
        {
            string savePath = Path.Combine(_vm.Options.DefaultSaveFolder, item.FileName);
            _vm.AddNewDownload(item.Url, item.FileName, "Grabber projects", "Main", savePath, string.Empty, startImmediately: false);
        }

        StatusText.Text = $"Queued {chosen.Count} item(s)!";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
