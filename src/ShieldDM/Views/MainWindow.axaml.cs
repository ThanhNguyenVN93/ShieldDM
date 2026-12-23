using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ShieldDM.Models;
using ShieldDM.ViewModels;

namespace ShieldDM.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _clipboardTimer;
    private string? _lastClipboardText;
    private bool _clipboardDialogOpen;
    private readonly Dictionary<Guid, DesktopToastWindow> _scanningToasts = new();
    private DropBasketWindow? _dropBasket;

    public MainWindow()
    {
        InitializeComponent();
        _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        _clipboardTimer.Tick += OnClipboardTick;
        _clipboardTimer.Start();
        Closed += (_, _) =>
        {
            _clipboardTimer.Stop();
            _dropBasket?.Close();
        };
        AddHandler(DragDrop.DragOverEvent, OnMainWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnMainWindowDrop);
    }

    private static void OnMainWindowDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy | DragDropEffects.Link;
    }

    private void OnMainWindowDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var args = new List<string>();
#pragma warning disable CS0618
        string? text = e.Data.GetText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                args.Add(line.Trim());
        }

        var files = e.Data.GetFiles();
#pragma warning restore CS0618
        if (files is not null)
        {
            foreach (var f in files)
            {
                string? local = f.Path.LocalPath;
                if (!string.IsNullOrWhiteSpace(local) &&
                    (local.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) ||
                     local.EndsWith(".meta4", StringComparison.OrdinalIgnoreCase) ||
                     local.EndsWith(".metalink", StringComparison.OrdinalIgnoreCase)))
                {
                    args.Add(local);
                }
            }
        }

        if (args.Count > 0)
            vm.HandleExternalArguments(args.ToArray());
    }

    private async void OnClipboardTick(object? sender, EventArgs e)
    {
        if (_clipboardDialogOpen || DataContext is not MainViewModel vm || !vm.Options.MonitorClipboard)
            return;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
#pragma warning disable CS0618 // Avalonia 11.2 GetTextAsync
            var text = await clipboard.GetTextAsync();
#pragma warning restore CS0618
            if (string.IsNullOrWhiteSpace(text) || text == _lastClipboardText)
                return;

            _lastClipboardText = text;
            vm.TryProcessClipboardText(text);
        }
        catch
        {
            // Ignore transient clipboard lock by another app
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel vm)
        {
            vm.RequestOpenAddUrl += async () =>
            {
                _clipboardDialogOpen = true;
                try
                {
                    var dlg = new AddUrlWindow(vm);
                    await dlg.ShowDialog(this);
                }
                finally
                {
                    _clipboardDialogOpen = false;
                }
            };
            vm.RequestOpenAddUrlWithUrl += async url =>
            {
                _clipboardDialogOpen = true;
                try
                {
                    var dlg = new AddUrlWindow(vm, url);
                    await dlg.ShowDialog(this);
                }
                finally
                {
                    _clipboardDialogOpen = false;
                }
            };
            vm.RequestOpenAddUrlWithRequest += async req =>
            {
                _clipboardDialogOpen = true;
                try
                {
                    var dlg = new AddUrlWindow(vm, req);
                    await dlg.ShowDialog(this);
                }
                finally
                {
                    _clipboardDialogOpen = false;
                }
            };
            vm.RequestOpenOptions += async () =>
            {
                var dlg = new OptionsWindow(vm.Options, initialTabIndex: 4); // General tab
                var saved = await dlg.ShowDialog<bool?>(this);
                if (saved == true) vm.SaveOptions();
            };
            vm.RequestOpenVirusSettings += async () =>
            {
                var dlg = new VirusSettingsWindow(vm.Options);
                await dlg.ShowDialog(this);
                vm.SaveOptions();
            };
            vm.RequestOpenScheduler += async () =>
            {
                var dlg = new SchedulerWindow(vm.Options);
                await dlg.ShowDialog(this);
                vm.SaveOptions();
                vm.ApplyScheduledBandwidthProfile();
            };
            vm.RequestOpenAbout += async () =>
            {
                var dlg = new AboutWindow();
                await dlg.ShowDialog(this);
            };
            vm.RequestOpenSiteGrabber += async () =>
            {
                var dlg = new SiteGrabberWindow(vm);
                await dlg.ShowDialog(this);
            };
            vm.RequestOpenPlaylist += async url =>
            {
                var dlg = new PlaylistWindow(vm, url);
                await dlg.ShowDialog(this);
            };
            vm.RequestOpenQuarantine += async dataDir =>
            {
                var dlg = new QuarantineWindow(dataDir);
                await dlg.ShowDialog(this);
            };
            vm.RequestToggleDropBasket += show =>
            {
                if (show)
                {
                    _dropBasket ??= new DropBasketWindow(vm, this);
                    _dropBasket.Show();
                }
                else
                {
                    _dropBasket?.Hide();
                }
            };
            vm.RequestShowScanningToast += item =>
            {
                if (_scanningToasts.Remove(item.Id, out var oldToast))
                {
                    try { oldToast.Close(); } catch { }
                }
                var scanToast = new DesktopToastWindow(item, isScanning: true, useVietnamese: vm.Options.UseVietnameseUi);
                _scanningToasts[item.Id] = scanToast;
                scanToast.Closed += (_, _) => _scanningToasts.Remove(item.Id);
                scanToast.Show();
            };
            vm.RequestShowCompletionToast += item =>
            {
                if (_scanningToasts.Remove(item.Id, out var scanToast))
                {
                    try { scanToast.Close(); } catch { }
                }
                var completeDlg = new DownloadCompleteWindow(item, useVietnamese: vm.Options.UseVietnameseUi);
                completeDlg.Show();
                var toast = new DesktopToastWindow(item, isScanning: false, useVietnamese: vm.Options.UseVietnameseUi);
                toast.Show();
            };
            vm.RequestOpenProgressDialog += item =>
            {
                var dlg = new DownloadProgressWindow(item, vm);
                dlg.Show();
            };
            vm.RequestConfirmDelete = async count =>
            {
                var dlg = new ConfirmDeleteWindow(count);
                var res = await dlg.ShowDialog<DeleteConfirmationResult?>(this);
                return res is null ? (false, false, false) : (res.Confirmed, res.DeleteFromDisk, res.DontShowAgain);
            };
            vm.RequestRefreshAddress = async item =>
            {
                var dlg = new RefreshAddressWindow(item);
                return await dlg.ShowDialog<string?>(this);
            };
            vm.RequestUnlockArchivePassword = async item =>
            {
                var dlg = new UnlockArchiveWindow(item.FileName);
                return await dlg.ShowDialog<string?>(this);
            };
        }
    }

    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.SelectedDownload is not null)
        {
            var dlg = new DownloadProgressWindow(vm.SelectedDownload, vm);
            dlg.Show();
        }
    }

    private void OnOpenSelectedFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.SelectedDownload is { } item)
        {
            if (item.IsBlocked || !item.CanOpenFile || string.IsNullOrWhiteSpace(item.SavePath) || !File.Exists(item.SavePath))
                return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = item.SavePath,
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private void OnOpenContainingFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.SelectedDownload is { } item)
        {
            string? dir = !string.IsNullOrWhiteSpace(item.SavePath) ? Path.GetDirectoryName(item.SavePath) : null;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = File.Exists(item.SavePath) ? $"/select,\"{item.SavePath}\"" : $"\"{dir}\"",
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private void OnDownloadsGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            DownloadsGrid.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            vm.DeleteSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDownloadsGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.SelectedDownloads.Clear();
        if (DownloadsGrid.SelectedItems is not null)
        {
            foreach (var obj in DownloadsGrid.SelectedItems)
            {
                if (obj is DownloadItem item)
                    vm.SelectedDownloads.Add(item);
            }
        }
    }

    private async void OnCopyRemoteWebUiUrlClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        string? url = vm.GetRemoteWebUiUrl();
        if (string.IsNullOrEmpty(url))
        {
            vm.SetToast("Remote WebUI is disabled in Options.");
            return;
        }
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(url);
            vm.SetToast($"Copied Remote WebUI: {url}");
        }
        catch
        {
            vm.SetToast($"Remote WebUI: {url}");
        }
    }

    private async void OnExportBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export ShieldDM Backup",
            SuggestedFileName = $"ShieldDM_Backup_{DateTime.Now:yyyyMMdd}.json",
            DefaultExtension = "json"
        });
        var path = file?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try { vm.ExportBackupTo(path); } catch (Exception ex) { vm.SetToast($"Export failed: {ex.Message}"); }
    }

    private async void OnImportBackupClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import ShieldDM Backup",
            AllowMultiple = false
        });
        var path = files.FirstOrDefault()?.Path.LocalPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        try { vm.ImportBackupFrom(path); } catch (Exception ex) { vm.SetToast($"Import failed: {ex.Message}"); }
    }

    private async void OnSpeedBadgeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var dlg = new OptionsWindow(vm.Options, initialTabIndex: 8); // Connection tab
        var saved = await dlg.ShowDialog<bool?>(this);
        if (saved == true) vm.SaveOptions();
    }

    private async void OnBatchFromClipboardClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            string? text = clipboard is not null ? await clipboard.GetTextAsync() : null;
            var urls = Services.BatchLinkExtractor.ExtractUrls(text);
            if (urls.Count == 0)
            {
                vm.SetToast("No HTTP/HTTPS/Magnet URLs found in clipboard.");
                return;
            }
            int added = 0;
            foreach (var u in urls)
            {
                string name = Services.FileNameSanitizer.ExtractFromContentDisposition(null, u);
                vm.AddNewDownload(u, name, Path.Combine(vm.Options.DefaultSaveFolder, name), "Programs", "Main", string.Empty, startImmediately: true);
                added++;
            }
            vm.SetToast($"Queued {added} batch download(s) from clipboard.");
        }
        catch (Exception ex)
        {
            vm.SetToast($"Clipboard batch failed: {ex.Message}");
        }
    }

    private void OnFindClick(object? sender, RoutedEventArgs e)
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSetSpeedLimitClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (sender is MenuItem mi && int.TryParse(mi.Tag?.ToString(), out int kb))
        {
            vm.SetSpeedLimitKb(kb);
        }
    }

    private void OnSortByNameClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.SortDownloads("name");
    private void OnSortBySizeClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.SortDownloads("size");
    private void OnSortByStatusClick(object? sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.SortDownloads("status");

    private void OnOpenHomePageClick(object? sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://github.com/ThanhNguyenVN93/ShieldDM");

    private void OnOpenSupportClick(object? sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://github.com/ThanhNguyenVN93/ShieldDM/issues");

    private static void OpenExternalUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void OnExitClick(object? sender, RoutedEventArgs e)
    {
        if (Avalonia.Application.Current is App app)
            app.RequestShutdown();
        else
            Close();
    }
}
