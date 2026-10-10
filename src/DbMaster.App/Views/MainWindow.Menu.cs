using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using DbMaster.App.Controls;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Settings;
using Material.Icons;

namespace DbMaster.App.Views;

/// <summary>
/// The menu bar (File, Edit, View, Query, Tools, Help), built in code so shortcut hints follow the user's keymap
/// and the Tools menu lists whatever the feature modules register.
/// </summary>
public partial class MainWindow
{
    private MainViewModel Vm => (MainViewModel)DataContext!;
    private QueryDocumentViewModel? ActiveQuery => Vm.ActiveDocument as QueryDocumentViewModel;

    private void InitMenu()
    {
        DataContextChanged += (_, _) => { if (DataContext is MainViewModel) BuildMenu(); };
        AppServices.SettingsChanged += BuildMenuIfReady;
        Closed += (_, _) => AppServices.SettingsChanged -= BuildMenuIfReady;
    }

    private void BuildMenuIfReady() { if (DataContext is MainViewModel) BuildMenu(); }

    private static string? Gesture(string keymapId) => Keymap.Entries.FirstOrDefault(e => e.Id == keymapId)?.Gesture;

    private static MenuItem Item(string header, MaterialIconKind? icon, Action run, string? gesture = null, Func<bool>? enabled = null)
    {
        var mi = new MenuItem { Header = header, Tag = enabled };
        if (icon != null) mi.Icon = new AppIcon { Kind = icon.Value, Width = 16, Height = 16 };
        if (gesture != null && TryGesture(gesture, out var g)) mi.InputGesture = g;
        mi.Click += (_, _) => run();
        return mi;
    }

    private static MenuItem Item(string header, MaterialIconKind? icon, ICommand command, string? gesture = null) =>
        Item(header, icon, () => { if (command.CanExecute(null)) command.Execute(null); }, gesture);

    private static MenuItem Check(string header, bool isChecked, Action toggle, string? gesture = null) =>
        Configure(Item(header, null, toggle, gesture), m => { m.ToggleType = MenuItemToggleType.CheckBox; m.IsChecked = isChecked; });

    private static MenuItem Configure(MenuItem mi, Action<MenuItem> f) { f(mi); return mi; }

    private static bool TryGesture(string text, out KeyGesture? g)
    {
        try { g = KeyGesture.Parse(text); return true; }
        catch { g = null; return false; }
    }

    private static MenuItem Top(string header, params object[] items)
    {
        var top = new MenuItem { Header = header };
        foreach (var i in items) top.Items.Add(i);
        // grey out commands that do not apply to the current tab when the menu opens
        top.SubmenuOpened += (_, _) =>
        {
            foreach (var mi in top.Items.OfType<MenuItem>())
                if (mi.Tag is Func<bool> enabled) mi.IsEnabled = enabled();
        };
        return top;
    }

    private void Editor(string command) => ActiveQuery?.Host?.EditorCommand(command);

    private void BuildMenu()
    {
        var vm = Vm;
        bool HasQuery() => ActiveQuery != null;
        bool CanRun() => ActiveQuery is { IsRunning: false, Host: not null };
        void Q(Func<QueryDocumentViewModel, ICommand> cmd, object? arg = null)
        {
            if (ActiveQuery is { } q && cmd(q) is { } c && c.CanExecute(arg)) c.Execute(arg);
        }
        void SetTheme(ThemeMode m) { AppServices.Settings.Theme = m; AppServices.ApplySettings(); }

        MainMenu.Items.Clear();
        MainMenu.Items.Add(Top("_File",
            Item("New _connection…", MaterialIconKind.PowerPlug, vm.NewConnectionCommand, Gesture("newConnection")),
            Item("New _query", MaterialIconKind.CodeTags, vm.NewQueryTabCommand, Gesture("newQuery")),
            Item("_Open SQL file…", MaterialIconKind.FolderOpen, vm.OpenFileCommand, Gesture("open")),
            Item("_Save", MaterialIconKind.ContentSave, () => Q(q => q.SaveCommand), "Ctrl+S", HasQuery),
            Item("Save _as…", null, () => Q(q => q.SaveAsCommand), null, HasQuery),
            new Separator(),
            Item("_Close tab", MaterialIconKind.Close, () => vm.CloseDocumentCommand.Execute(null), Gesture("close"), () => vm.ActiveDocument != null),
            Item("Close _all tabs", null, () => vm.CloseAllCommand.Execute(null), null, () => vm.Documents.Count > 0),
            Item("_Reopen closed tab", MaterialIconKind.Restore, vm.ReopenClosedCommand, Gesture("reopen")),
            new Separator(),
            Item("Se_ttings", MaterialIconKind.CogOutline, vm.OpenSettingsCommand, Gesture("settings")),
            new Separator(),
            Item("E_xit", null, Close, "Alt+F4")));

        MainMenu.Items.Add(Top("_Edit",
            Item("_Undo", MaterialIconKind.Undo, () => Editor("undo"), "Ctrl+Z", HasQuery),
            Item("_Redo", null, () => Editor("redo"), "Ctrl+Y", HasQuery),
            new Separator(),
            Item("Cu_t", null, () => Editor("cut"), "Ctrl+X", HasQuery),
            Item("_Copy", MaterialIconKind.ContentCopy, () => Editor("copy"), "Ctrl+C", HasQuery),
            Item("_Paste", null, () => Editor("paste"), "Ctrl+V", HasQuery),
            Item("Select _all", null, () => Editor("selectAll"), "Ctrl+A", HasQuery),
            new Separator(),
            Item("_Find…", MaterialIconKind.Magnify, () => Editor("find"), "Ctrl+F", HasQuery),
            Item("_Replace…", null, () => Editor("replace"), null, HasQuery),
            new Separator(),
            Item("F_ormat SQL", MaterialIconKind.FormatAlignLeft, () => Editor("format"), "Ctrl+Shift+F", HasQuery),
            Item("Toggle co_mment", MaterialIconKind.CommentOutline, () => Editor("comment"), "Ctrl+OemQuestion", HasQuery),
            new Separator(),
            Item("_Go to anything…", MaterialIconKind.Magnify, vm.OpenPaletteCommand, Gesture("palette")),
            Item("Command _list…", null, vm.OpenCommandsCommand, Gesture("commands"))));

        var theme = new MenuItem { Header = "_Theme" };
        foreach (var (label, mode) in new[] { ("Follow Windows", ThemeMode.System), ("Light", ThemeMode.Light), ("Dark", ThemeMode.Dark) })
        {
            var m = mode;
            theme.Items.Add(Configure(Item(label, null, () => SetTheme(m)), mi => { mi.ToggleType = MenuItemToggleType.Radio; mi.IsChecked = AppServices.Settings.Theme == m; }));
        }
        MainMenu.Items.Add(Top("_View",
            Check("_Explorer", vm.IsExplorerVisible, () => vm.ToggleExplorerCommand.Execute(null), Gesture("explorer")),
            Item("Query _history", MaterialIconKind.History, vm.OpenHistoryCommand, Gesture("history")),
            new Separator(),
            Item("Split _right", MaterialIconKind.ViewSplitVertical, vm.SplitRightCommand, Gesture("split")),
            Item("Split _down", MaterialIconKind.ViewSplitHorizontal, vm.SplitDownwardCommand, Gesture("splitDown")),
            Item("_Close split", null, () => vm.Unsplit(), null, () => vm.IsSplit),
            Item("_Focus other pane", null, vm.FocusOtherPaneCommand, Gesture("focusPane")),
            new Separator(),
            Check("_Wrap tabs onto more rows", AppServices.Settings.WrapTabs, () => { AppServices.Settings.WrapTabs = !AppServices.Settings.WrapTabs; AppServices.ApplySettings(); }),
            Check("_Mica background (Windows 11)", AppServices.Settings.UseMica, () => { AppServices.Settings.UseMica = !AppServices.Settings.UseMica; AppServices.ApplySettings(); }),
            theme));

        MainMenu.Items.Add(Top("_Query",
            Item("_Run statement", MaterialIconKind.Play, () => Q(q => q.RunStatementCommand), "Ctrl+Enter", CanRun),
            Item("Run _all", MaterialIconKind.PlaySpeed, () => Q(q => q.RunAllCommand), "F5", CanRun),
            Item("_Explain", MaterialIconKind.ChartTimelineVariant, () => Q(q => q.ExplainCommand, "plan"), "Ctrl+E", CanRun),
            Item("Explain _analyze", null, () => Q(q => q.ExplainCommand, "analyze"), null, CanRun),
            Item("_Cancel", MaterialIconKind.StopCircleOutline, () => Q(q => q.CancelCommand), "Shift+Escape", () => ActiveQuery is { IsRunning: true }),
            new Separator(),
            Item("C_ommit", MaterialIconKind.Check, () => Q(q => q.CommitCommand), null, HasQuery),
            Item("Roll_back", MaterialIconKind.Undo, () => Q(q => q.RollbackCommand), null, HasQuery),
            new Separator(),
            Item("E_xport all results…", MaterialIconKind.Export, () => Q(q => q.ExportFullCommand), null, HasQuery),
            Item("Change _connection…", MaterialIconKind.SwapHorizontal, () => Q(q => q.ChangeConnectionCommand), null, HasQuery)));

        var tools = Top("_Tools");
        tools.SubmenuOpened += (_, _) =>
        {
            tools.Items.Clear();
            var items = CommandPaletteViewModel.CommandProviders.SelectMany(p => p(vm)).Where(i => i.Menu == "Tools").OrderBy(i => i.Title).ToList();
            foreach (var i in items) { var item = i; tools.Items.Add(Item(item.Title, item.Icon, () => _ = item.Run())); }
            if (items.Count > 0) tools.Items.Add(new Separator());
            tools.Items.Add(Item("Se_ttings", MaterialIconKind.CogOutline, vm.OpenSettingsCommand, Gesture("settings")));
        };
        tools.Items.Add(new MenuItem { Header = "…" }); // placeholder so the submenu can open; filled on open
        MainMenu.Items.Add(tools);

        MainMenu.Items.Add(Top("_Help",
            Item("_Keyboard shortcuts", MaterialIconKind.Keyboard, () => _ = Polish.PolishActions.OpenSettingsAsync(vm, "keys")),
            Item("_About DbMaster", MaterialIconKind.InformationOutline, vm.AboutCommand)));
    }
}
