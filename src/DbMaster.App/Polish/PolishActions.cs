using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Ai;
using Material.Icons;

namespace DbMaster.App.Polish;

/// <summary>Phase 6 registration: settings, keymap, AI assistant and crash resilience.</summary>
public static class PolishActions
{
    public static void Register()
    {
        ViewLocator.Register<SettingsViewModel>(() => new SettingsView());
        ViewLocator.Register<AssistantViewModel>(() => new AssistantView());
        MainViewModel.SettingsHandler = m => OpenSettingsAsync(m);

        Views.MainWindow.ToolbarExtensions.Add(new ToolbarItem { Icon = MaterialIconKind.Creation, Tip = "AI assistant", Click = m => OpenAssistant(m) });
        CommandPaletteViewModel.CommandProviders.Add(main => new[]
        {
            new PaletteItem("Settings", "Theme, accent, editor, grid, keyboard, AI", MaterialIconKind.Cog, () => OpenSettingsAsync(main), "Ctrl+,"),
            new PaletteItem("Split editor right", "Show two tabs side by side", MaterialIconKind.ViewSplitVertical, () => { main.SplitRightCommand.Execute(null); return Task.CompletedTask; }, "Ctrl+\\"),
            new PaletteItem("Split editor down", "Show two tabs one above the other", MaterialIconKind.ViewSplitHorizontal, () => { main.SplitDownwardCommand.Execute(null); return Task.CompletedTask; }),
            new PaletteItem("Move tab to other pane", null, MaterialIconKind.ArrowLeftRight, () => { main.MoveToOtherPaneCommand.Execute(null); return Task.CompletedTask; }),
            new PaletteItem("Focus other pane", null, MaterialIconKind.FocusFieldHorizontal, () => { main.FocusOtherPaneCommand.Execute(null); return Task.CompletedTask; }, "F6"),
            new PaletteItem("Close split", "Put all tabs back in one pane", MaterialIconKind.ViewAgendaOutline, () => { main.Unsplit(); return Task.CompletedTask; }),
            new PaletteItem("Keyboard shortcuts", "View and change shortcuts", MaterialIconKind.Keyboard, () => OpenSettingsAsync(main, "keys")),
            new PaletteItem("AI: ask for a query", "Natural language to SQL using this database's schema", MaterialIconKind.Creation, () => { OpenAssistant(main); return Task.CompletedTask; }),
            new PaletteItem("AI: explain query", "Explain the query at the cursor", MaterialIconKind.TextBoxSearchOutline, () => OpenAssistant(main).RunAsync(AssistantTask.Explain)),
            new PaletteItem("AI: fix last error", "Explain and fix the last error in the query tab", MaterialIconKind.WrenchOutline, () => OpenAssistant(main).RunAsync(AssistantTask.Fix)),
            new PaletteItem("AI: optimize query", "Faster query and index suggestions", MaterialIconKind.Speedometer, () => OpenAssistant(main).RunAsync(AssistantTask.Optimize)),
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

    public static Task OpenSettingsAsync(MainViewModel main, string? section = null)
    {
        var vm = main.Documents.OfType<SettingsViewModel>().FirstOrDefault() ?? main.Add(new SettingsViewModel());
        if (section != null) vm.Section = SettingsViewModel.Sections.First(s => s.Key == section);
        main.ActiveDocument = vm;
        return Task.CompletedTask;
    }

    /// <summary>Opens (or focuses) the assistant, bound to the query tab that was active.</summary>
    public static AssistantViewModel OpenAssistant(MainViewModel main)
    {
        var q = main.ActiveDocument as QueryDocumentViewModel;
        var vm = main.Documents.OfType<AssistantViewModel>().FirstOrDefault() ?? main.Add(new AssistantViewModel(q));
        if (q != null) vm.Bind(q);
        main.ActiveDocument = vm;
        return vm;
    }
}
