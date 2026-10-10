using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Styling;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Settings;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class WindowsLookUiTests
{
    private static MenuItem Top(Window w, string header) =>
        w.FindControl<Menu>("MainMenu")!.Items.OfType<MenuItem>().Single(m => (m.Header as string)?.Replace("_", "") == header);

    private static MenuItem Open(MenuItem top)
    {
        top.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, top));
        return top;
    }

    private static MenuItem Sub(MenuItem top, string header) =>
        top.Items.OfType<MenuItem>().Single(m => (m.Header as string)?.Replace("_", "") == header);

    private static void Click(MenuItem m) => m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, m));

    [AvaloniaFact]
    public async Task Menu_Bar_Drives_The_App()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Light);
        var theme = AppServices.Settings.Theme;
        try
        {
            Assert.Equal(new[] { "File", "Edit", "View", "Query", "Tools", "Help" },
                w.FindControl<Menu>("MainMenu")!.Items.OfType<MenuItem>().Select(m => ((string)m.Header!).Replace("_", "")));

            // Query and Edit commands only apply to a query tab
            Assert.False(Sub(Open(Top(w, "Query")), "Run all").IsEnabled);
            Assert.False(Sub(Open(Top(w, "Edit")), "Format SQL").IsEnabled);

            // the shortcut hints follow the keymap
            Assert.Equal("Ctrl+T", Sub(Top(w, "File"), "New query").InputGesture?.ToString());

            // Tools lists what the feature modules registered
            var tools = Open(Top(w, "Tools")).Items.OfType<MenuItem>().Select(m => (string)m.Header!).ToList();
            Assert.Contains("Server monitor", tools);
            Assert.Contains("Schema compare", tools);
            Assert.Contains("Import data…", tools);

            // File › New query, then Edit › Format SQL works on it
            vm.Explorer.Selected = vm.Explorer.Roots.Single(r => r.Profile.Id == profile!.Id);
            var q = vm.OpenQuery(profile!, profile!.Database, "select 1 as a,2 as b from shop.orders where id=1", "Menu");
            await WaitFor(() => q.Host != null && q.HasConnection);
            Assert.True(Sub(Open(Top(w, "Edit")), "Format SQL").IsEnabled);
            Click(Sub(Top(w, "Edit"), "Format SQL"));
            Assert.True(q.Host!.Text.Contains("\nFROM", StringComparison.OrdinalIgnoreCase) && q.Host.Text.Contains("\nWHERE", StringComparison.OrdinalIgnoreCase), q.Host.Text);
            Assert.True(Sub(Open(Top(w, "Query")), "Run all").IsEnabled);
            Click(Sub(Top(w, "Query"), "Run all"));
            await WaitFor(() => q.Results.Count > 0 && !q.IsRunning);

            // View › Theme › Dark
            var themeMenu = Sub(Top(w, "View"), "Theme");
            Click(themeMenu.Items.OfType<MenuItem>().Single(m => (string)m.Header! == "Dark"));
            Assert.Equal(ThemeMode.Dark, AppServices.Settings.Theme);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.ActualThemeVariant);
            await WaitFor(() => true);
            Shots.Save(w, "windows11-dark.png");

            // no Mica outside Windows 11: the chrome stays solid
            Assert.Equal(WindowTransparencyLevel.None, w.ActualTransparencyLevel);
            Assert.False(w.Resources.ContainsKey("Chrome"));
        }
        finally
        {
            AppServices.Settings.Theme = theme;
            AppServices.ApplySettings(save: false);
            await vm.ShutdownAsync();
            w.Close();
        }
    }
}
