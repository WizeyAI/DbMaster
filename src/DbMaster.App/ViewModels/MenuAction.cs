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
