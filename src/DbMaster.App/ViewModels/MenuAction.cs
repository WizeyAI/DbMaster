using Material.Icons;

namespace DbMaster.App.ViewModels;

public sealed record MenuAction(string Header, Func<Task>? Run = null, MaterialIconKind? Icon = null, string? Gesture = null, bool Danger = false)
{
    public List<MenuAction>? Children { get; init; }
    public bool IsSeparator { get; init; }
    public bool IsEnabled { get; init; } = true;
    public static MenuAction Separator => new("-") { IsSeparator = true };
    public static MenuAction Sub(string header, MaterialIconKind? icon, params MenuAction[] children) => new(header, null, icon) { Children = children.ToList() };
}


/// <summary>A main-toolbar button contributed by a feature module; Badge shows a small count.</summary>
public sealed partial class ToolbarItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public MaterialIconKind Icon { get; init; }
    public string Tip { get; init; } = "";
    public Action<MainViewModel>? Click { get; init; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _badge;
    public bool HasBadge => Badge != null;
    partial void OnBadgeChanged(string? value) => OnPropertyChanged(nameof(HasBadge));
}
