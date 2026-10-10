using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using Material.Icons;

namespace DbMaster.App.Polish;

/// <summary>Phase 6 registration: settings, keymap and crash resilience.</summary>
public static class PolishActions
{
    public static void Register()
    {
        ViewLocator.Register<SettingsViewModel>(() => new SettingsView());
        MainViewModel.SettingsHandler = m => OpenSettingsAsync(m);

        CommandPaletteViewModel.CommandProviders.Add(main => new[]
        {
            new PaletteItem("Settings", "Theme, accent, editor, grid, keyboard", MaterialIconKind.Cog, () => OpenSettingsAsync(main), "Ctrl+,"),
            new PaletteItem("Split editor right", "Show two tabs side by side", MaterialIconKind.ViewSplitVertical, () => { main.SplitRightCommand.Execute(null); return Task.CompletedTask; }, "Ctrl+\\"),
            new PaletteItem("Split editor down", "Show two tabs one above the other", MaterialIconKind.ViewSplitHorizontal, () => { main.SplitDownwardCommand.Execute(null); return Task.CompletedTask; }),
            new PaletteItem("Move tab to other pane", null, MaterialIconKind.ArrowLeftRight, () => { main.MoveToOtherPaneCommand.Execute(null); return Task.CompletedTask; }),
            new PaletteItem("Focus other pane", null, MaterialIconKind.FocusFieldHorizontal, () => { main.FocusOtherPaneCommand.Execute(null); return Task.CompletedTask; }, "F6"),
            new PaletteItem("Close split", "Put all tabs back in one pane", MaterialIconKind.ViewAgendaOutline, () => { main.Unsplit(); return Task.CompletedTask; }),
            new PaletteItem("Refresh autocomplete objects", "Reload tables, columns and functions of the current database", MaterialIconKind.Refresh, () => { RefreshCompletion(main); return Task.CompletedTask; }) with { Menu = "Tools" },
            new PaletteItem(AppServices.Settings.WrapTabs ? "Tabs: scroll in one row" : "Tabs: wrap onto more rows", "How tabs that don't fit are shown", MaterialIconKind.Tab,
                () => { AppServices.Settings.WrapTabs = !AppServices.Settings.WrapTabs; AppServices.ApplySettings(); return Task.CompletedTask; }),
            new PaletteItem("Keyboard shortcuts", "View and change shortcuts", MaterialIconKind.Keyboard, () => OpenSettingsAsync(main, "keys")),
        });

        // Keep the app alive on unexpected UI errors: log, tell the user, carry on.
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Program.Log(e.Exception);
                e.Handled = true;
                Dialogs.Notify("Something went wrong: " + e.Exception.Message + " (details in error.log)", NotifyLevel.Error);
            };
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
