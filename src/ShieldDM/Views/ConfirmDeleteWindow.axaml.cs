using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ShieldDM.Views;

public sealed record DeleteConfirmationResult(bool Confirmed, bool DeleteFromDisk, bool DontShowAgain);

public partial class ConfirmDeleteWindow : Window
{
    public ConfirmDeleteWindow() : this(1) { }

    public ConfirmDeleteWindow(int count)
    {
        InitializeComponent();
        PromptText.Text = count == 1
            ? "Are you sure you want to delete the selected download from ShieldDM?"
            : $"Are you sure you want to delete {count} selected downloads from ShieldDM?";
    }

    private void OnYesClick(object? sender, RoutedEventArgs e)
    {
        Close(new DeleteConfirmationResult(
            Confirmed: true,
            DeleteFromDisk: DeleteFilesCheck.IsChecked == true,
            DontShowAgain: DontShowAgainCheck.IsChecked == true));
    }

    private void OnNoClick(object? sender, RoutedEventArgs e)
    {
        Close(new DeleteConfirmationResult(false, false, false));
    }
}
