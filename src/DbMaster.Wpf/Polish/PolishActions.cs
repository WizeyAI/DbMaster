using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Polish;

/// <summary>Phase 6 registration: settings, keymap and crash resilience.</summary>
public static class PolishActions
{
    public static void Register()
    {
        ViewLocator.Register<SettingsViewModel>(() => new SettingsView());
        MainViewModel.SettingsHandler = m => OpenSettingsAsync(m);

        CommandPaletteViewModel.CommandProviders.Add(main => new[]
        {
            new PaletteItem("Settings", "Theme, accent, editor, grid, keyboard", IconKind.Cog, () => OpenSettingsAsync(main), "Ctrl+,"),
            new PaletteItem("Split editor right", "Show two tabs side by side", IconKind.ViewSplitVertical, () => { main.SplitRightCommand.Execute(null); return Task.CompletedTask; }, "Ctrl+\\"),
            new PaletteItem("Split editor down", "Show two tabs one above the other", IconKind.ViewSplitHorizontal, () => { main.SplitDownwardCommand.Execute(null); return Task.CompletedTask; }),
            new PaletteItem("Move tab to other pane", null, IconKind.ArrowLeftRight, () => { main.MoveToOtherPaneCommand.Execute(null); return Task.CompletedTask; }),
            new PaletteItem("Focus other pane", null, IconKind.FocusFieldHorizontal, () => { main.FocusOtherPaneCommand.Execute(null); return Task.CompletedTask; }, "F6"),
            new PaletteItem("Close split", "Put all tabs back in one pane", IconKind.ViewAgendaOutline, () => { main.Unsplit(); return Task.CompletedTask; }),
            new PaletteItem("Refresh autocomplete objects", "Reload tables, columns and functions of the current database", IconKind.Refresh, () => { RefreshCompletion(main); return Task.CompletedTask; }) with { Menu = "Tools" },
            new PaletteItem(AppServices.Settings.WrapTabs ? "Tabs: scroll in one row" : "Tabs: wrap onto more rows", "How tabs that don't fit are shown", IconKind.Tab,
                () => { AppServices.Settings.WrapTabs = !AppServices.Settings.WrapTabs; AppServices.ApplySettings(); return Task.CompletedTask; }),
            new PaletteItem("Keyboard shortcuts", "View and change shortcuts", IconKind.Keyboard, () => OpenSettingsAsync(main, "keys")),
        });

        // Crash resilience (log, notify, keep running) is App.OnDispatcherException in the WPF app.
    }

    public static void RefreshCompletion(MainViewModel main)
    {
        if (main.ActiveDocument is QueryDocumentViewModel { Server: { } s, Database: { } d })
        {
            AppServices.Caches.Invalidate(s, d);
            Dialogs.Notify($"Reloading objects of {d} for autocomplete");
        }
    }

    public static Task OpenSettingsAsync(MainViewModel main, string? section = null)
    {
        var vm = main.Documents.OfType<SettingsViewModel>().FirstOrDefault() ?? main.Add(new SettingsViewModel());
        if (section != null) vm.Section = SettingsViewModel.Sections.First(s => s.Key == section);
        main.ActiveDocument = vm;
        return Task.CompletedTask;
    }
}
