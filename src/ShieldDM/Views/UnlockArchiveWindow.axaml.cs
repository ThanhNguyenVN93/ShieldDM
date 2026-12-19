using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ShieldDM.Views;

public partial class UnlockArchiveWindow : Window
{
    public UnlockArchiveWindow() : this("archive.zip") { }

    public UnlockArchiveWindow(string fileName)
    {
        InitializeComponent();
        InfoText.Text = $"Enter password for '{fileName}' to extract into an isolated sandbox and scan inner files (AMSI + Authenticode):";
    }

    private void OnUnlockClick(object? sender, RoutedEventArgs e)
    {
        string pwd = PasswordBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(pwd)) return;
        Close(pwd);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
