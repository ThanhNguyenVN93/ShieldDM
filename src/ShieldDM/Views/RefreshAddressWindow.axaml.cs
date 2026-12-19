using Avalonia.Controls;
using Avalonia.Interactivity;
using ShieldDM.Models;

namespace ShieldDM.Views;

public partial class RefreshAddressWindow : Window
{
    private readonly DownloadItem _item;

    public RefreshAddressWindow() : this(new DownloadItem()) { }

    public RefreshAddressWindow(DownloadItem item)
    {
        _item = item;
        InitializeComponent();
        InfoText.Text = $"Paste the new URL for '{item.FileName}' (existing .part progress {item.ProgressPercent:0.0}% will be preserved):";
        NewUrlBox.Text = item.Url;
        ReferrerBox.Text = item.Referrer;
        CookiesBox.Text = item.CookiesHeader;
        Opened += (_, _) => NewUrlBox.SelectAll();
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        string url = NewUrlBox.Text?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }
        _item.Referrer = ReferrerBox.Text?.Trim() ?? string.Empty;
        _item.CookiesHeader = CookiesBox.Text?.Trim() ?? string.Empty;
        Close(url);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
