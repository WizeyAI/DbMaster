using Avalonia.Controls;
using Avalonia.Input;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using Material.Icons.Avalonia;

namespace DbMaster.App.Views;

public static class MenuBuilder
{
    public static ContextMenu Build(IEnumerable<MenuAction> actions)
    {
        var menu = new ContextMenu();
        foreach (var a in actions) menu.Items.Add(Item(a));
        return menu;
    }

    public static Control Item(MenuAction a)
    {
        if (a.IsSeparator) return new Separator();
        var mi = new MenuItem { Header = a.Header, IsEnabled = a.IsEnabled };
        if (a.Icon is { } k) mi.Icon = new MaterialIcon { Kind = k, Width = 15, Height = 15, Foreground = a.Danger ? Icons.Brush("#F26B6B") : null };
        if (a.Danger) mi.Foreground = Icons.Brush("#F26B6B");
        if (a.Gesture != null) { try { mi.InputGesture = KeyGesture.Parse(a.Gesture); } catch { /* display only */ } }
        if (a.Children != null) foreach (var c in a.Children) mi.Items.Add(Item(c));
        else if (a.Run != null)
            mi.Click += async (_, _) =>
            {
                try { await a.Run(); }
                catch (Exception ex) { await Dialogs.ErrorAsync(a.Header, ex.Message); }
            };
        return mi;
    }
}
