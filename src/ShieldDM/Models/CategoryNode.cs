using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ShieldDM.Models;

public partial class CategoryNode : ObservableObject
{
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Icon { get; init; } = "📁";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLabel))]
    private int _count;

    [ObservableProperty]
    private bool _isExpanded = true;

    public ObservableCollection<CategoryNode> Children { get; } = new();

    public string DisplayLabel => Count > 0 ? $"{Name} ({Count})" : Name;
}
