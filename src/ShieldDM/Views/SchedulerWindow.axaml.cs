using Avalonia.Controls;
using Avalonia.Interactivity;
using ShieldDM.Models;

namespace ShieldDM.Views;

public partial class SchedulerWindow : Window
{
    public SchedulerWindow() : this(new AppOptions()) { }

    public SchedulerWindow(AppOptions options)
    {
        DataContext = options;
        InitializeComponent();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
