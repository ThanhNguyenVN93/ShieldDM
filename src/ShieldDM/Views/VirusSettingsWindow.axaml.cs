using Avalonia.Controls;
using Avalonia.Interactivity;
using ShieldDM.Models;

namespace ShieldDM.Views;

public partial class VirusSettingsWindow : Window
{
    public VirusSettingsWindow() : this(new AppOptions()) { }

    public VirusSettingsWindow(AppOptions options)
    {
        DataContext = options;
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
