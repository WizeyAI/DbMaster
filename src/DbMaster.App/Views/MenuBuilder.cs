using DbMaster.App.Controls;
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

    /// <summary>Menu headers treat '_' as an access-key marker; double it so names like customer_id show as written.</summary>
    public static string Esc(string s) => s.Replace("_", "__");

    public static Control Item(MenuAction a)
    {
        if (a.IsSeparator) return new Separator();
        var mi = new MenuItem { Header = Esc(a.Header), IsEnabled = a.IsEnabled };
        if (a.Icon is { } k)
        {
            var icon = new AppIcon { Kind = k, Width = 15, Height = 15 };
            if (a.Danger) icon.Foreground = Icons.Brush("#F26B6B");
            mi.Icon = icon;
        }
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
