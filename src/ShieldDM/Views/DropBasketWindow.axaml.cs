using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ShieldDM.ViewModels;

namespace ShieldDM.Views;

public partial class DropBasketWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly Window _ownerWindow;

    public DropBasketWindow() : this(new MainViewModel(), new Window()) { }

    public DropBasketWindow(MainViewModel vm, Window ownerWindow)
    {
        _vm = vm;
        _ownerWindow = ownerWindow;
        InitializeComponent();

        // Position near bottom-right of primary screen
        var screen = Screens.Primary;
        if (screen is not null)
        {
            Position = new Avalonia.PixelPoint(
                screen.WorkingArea.Right - 110,
                screen.WorkingArea.Bottom - 110);
        }

        PointerPressed += OnPointerPressed;
        DoubleTapped += (_, _) =>
        {
            if (_ownerWindow.WindowState == WindowState.Minimized)
                _ownerWindow.WindowState = WindowState.Normal;
            _ownerWindow.Show();
            _ownerWindow.Activate();
        };

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy | DragDropEffects.Link;
        BasketBorder.BorderBrush = Brushes.LimeGreen;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        BasketBorder.BorderBrush = new SolidColorBrush(Color.Parse("#38BDF8"));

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
                if (!string.IsNullOrWhiteSpace(local) && local.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                    args.Add(local);
            }
        }

        if (args.Count > 0)
        {
            _vm.HandleExternalArguments(args.ToArray());
        }
    }
}
