using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;
using CoreTheme = DbMaster.Core.Settings.ThemeMode;

namespace DbMaster.Wpf.Views;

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

    private bool _menuRebuildPending;

    /// <summary>
    /// Settings changes come from the menu's own items (Wrap tabs, Theme) among other places. Rebuilding the menu
    /// from inside one of its clicks tears down the open menu while it still holds the mouse and keyboard, which
    /// leaves the window stuck in menu mode; the rebuild is posted for after the click has fully completed.
    /// </summary>
    private void BuildMenuIfReady()
    {
        if (_menuRebuildPending) return;
        _menuRebuildPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _menuRebuildPending = false;
            if (DataContext is MainViewModel) BuildMenu();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private static string? Gesture(string keymapId) => Keymap.Entries.FirstOrDefault(e => e.Id == keymapId)?.Gesture;

    private static MenuItem Item(string header, IconKind? icon, Action run, string? gesture = null, Func<bool>? enabled = null)
    {
        var mi = new MenuItem { Header = header, Tag = enabled };
        if (icon != null) mi.Icon = new AppIcon { Kind = icon.Value, Width = 16, Height = 16 };
        if (gesture != null) mi.InputGestureText = Pretty(gesture);
        mi.Click += (_, _) => run();
        return mi;
    }

    /// <summary>How a gesture reads in a menu ("Ctrl+OemComma" → "Ctrl+,").</summary>
    private static string Pretty(string gesture) => gesture.Replace("OemComma", ",").Replace("OemPipe", "\\").Replace("OemQuestion", "/").Replace("Escape", "Esc");

    private static MenuItem Item(string header, IconKind? icon, ICommand command, string? gesture = null) =>
        Item(header, icon, () => { if (command.CanExecute(null)) command.Execute(null); }, gesture);

    private static MenuItem Check(string header, bool isChecked, Action toggle, string? gesture = null) =>
        Configure(Item(header, null, toggle, gesture), m => m.IsChecked = isChecked);

    private static MenuItem Configure(MenuItem mi, Action<MenuItem> f) { f(mi); return mi; }

    private static MenuItem TopMenu(string header, params object[] items)
    {
        var top = new MenuItem { Header = header };
        foreach (var i in items) top.Items.Add(i);
        // grey out commands that do not apply to the current tab when the menu opens
        top.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != top) return;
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
        void SetTheme(CoreTheme m) { AppServices.Settings.Theme = m; AppServices.ApplySettings(); }

        MainMenu.Items.Clear();
        MainMenu.Items.Add(TopMenu("_File",
            Item("New _connection…", IconKind.PowerPlug, vm.NewConnectionCommand, Gesture("newConnection")),
            Item("New _query", IconKind.CodeTags, vm.NewQueryTabCommand, Gesture("newQuery")),
            Item("_Open SQL file…", IconKind.FolderOpen, vm.OpenFileCommand, Gesture("open")),
            Item("_Save", IconKind.ContentSave, () => Q(q => q.SaveCommand), "Ctrl+S", HasQuery),
            Item("Save _as…", null, () => Q(q => q.SaveAsCommand), null, HasQuery),
            new Separator(),
            Item("_Close tab", IconKind.Close, () => vm.CloseDocumentCommand.Execute(null), Gesture("close"), () => vm.ActiveDocument != null),
            Item("Close _all tabs", null, () => vm.CloseAllCommand.Execute(null), null, () => vm.Documents.Count > 0),
            Item("_Reopen closed tab", IconKind.Restore, vm.ReopenClosedCommand, Gesture("reopen")),
            new Separator(),
            Item("Se_ttings", IconKind.CogOutline, vm.OpenSettingsCommand, Gesture("settings")),
            new Separator(),
            Item("E_xit", null, Close, "Alt+F4")));

        MainMenu.Items.Add(TopMenu("_Edit",
            Item("_Undo", IconKind.Undo, () => Editor("undo"), "Ctrl+Z", HasQuery),
            Item("_Redo", null, () => Editor("redo"), "Ctrl+Y", HasQuery),
            new Separator(),
            Item("Cu_t", null, () => Editor("cut"), "Ctrl+X", HasQuery),
            Item("_Copy", IconKind.ContentCopy, () => Editor("copy"), "Ctrl+C", HasQuery),
            Item("_Paste", null, () => Editor("paste"), "Ctrl+V", HasQuery),
            Item("Select _all", null, () => Editor("selectAll"), "Ctrl+A", HasQuery),
            new Separator(),
            Item("_Find…", IconKind.Magnify, () => Editor("find"), "Ctrl+F", HasQuery),
            Item("_Replace…", null, () => Editor("replace"), null, HasQuery),
            new Separator(),
            Item("F_ormat SQL", IconKind.FormatAlignLeft, () => Editor("format"), "Ctrl+Shift+F", HasQuery),
            Item("Toggle co_mment", IconKind.CommentOutline, () => Editor("comment"), "Ctrl+OemQuestion", HasQuery),
            new Separator(),
            Item("_Go to anything…", IconKind.Magnify, vm.OpenPaletteCommand, Gesture("palette")),
            Item("Command _list…", null, vm.OpenCommandsCommand, Gesture("commands"))));

        var theme = new MenuItem { Header = "_Theme" };
        foreach (var (label, mode) in new[] { ("Follow Windows", CoreTheme.System), ("Light", CoreTheme.Light), ("Dark", CoreTheme.Dark) })
        {
            var m = mode;
            theme.Items.Add(Configure(Item(label, null, () => SetTheme(m)), mi => mi.IsChecked = AppServices.Settings.Theme == m));
        }
        MainMenu.Items.Add(TopMenu("_View",
            Check("_Explorer", vm.IsExplorerVisible, () => vm.ToggleExplorerCommand.Execute(null), Gesture("explorer")),
            Item("_History", IconKind.History, vm.OpenHistoryCommand, Gesture("history")),
            new Separator(),
            Item("Split _right", IconKind.ViewSplitVertical, vm.SplitRightCommand, Gesture("split")),
            Item("Split _down", IconKind.ViewSplitHorizontal, vm.SplitDownwardCommand, Gesture("splitDown")),
            Item("_Close split", null, () => vm.Unsplit(), null, () => vm.IsSplit),
            Item("Other _pane", null, vm.FocusOtherPaneCommand, Gesture("focusPane")),
            new Separator(),
            Check("_Wrap tabs", AppServices.Settings.WrapTabs, () => { AppServices.Settings.WrapTabs = !AppServices.Settings.WrapTabs; AppServices.ApplySettings(); }),
            theme));

        MainMenu.Items.Add(TopMenu("_Query",
            Item("_Run statement", IconKind.Play, () => Q(q => q.RunStatementCommand), "Ctrl+Enter", CanRun),
            Item("Run _all", IconKind.PlaySpeed, () => Q(q => q.RunAllCommand), "F5", CanRun),
            Item("_Explain", IconKind.ChartTimelineVariant, () => Q(q => q.ExplainCommand, "plan"), "Ctrl+E", CanRun),
            Item("Explain _analyze", null, () => Q(q => q.ExplainCommand, "analyze"), null, CanRun),
            Item("_Cancel", IconKind.StopCircleOutline, () => Q(q => q.CancelCommand), "Shift+Escape", () => ActiveQuery is { IsRunning: true }),
            new Separator(),
            Item("C_ommit", IconKind.Check, () => Q(q => q.CommitCommand), null, HasQuery),
            Item("Roll_back", IconKind.Undo, () => Q(q => q.RollbackCommand), null, HasQuery),
            new Separator(),
            Item("E_xport all results…", IconKind.Export, () => Q(q => q.ExportFullCommand), null, HasQuery),
            Item("Change _connection…", IconKind.SwapHorizontal, () => Q(q => q.ChangeConnectionCommand), null, HasQuery)));

        var tools = TopMenu("_Tools");
        tools.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != tools) return;
            tools.Items.Clear();
            var items = CommandPaletteViewModel.CommandProviders.SelectMany(p => p(vm)).Where(i => i.Menu == "Tools").OrderBy(i => i.Title).ToList();
            foreach (var i in items) { var item = i; tools.Items.Add(Item(item.Title, item.Icon, () => _ = item.Run())); }
            if (items.Count > 0) tools.Items.Add(new Separator());
            tools.Items.Add(Item("Se_ttings", IconKind.CogOutline, vm.OpenSettingsCommand, Gesture("settings")));
        };
        tools.Items.Add(new MenuItem { Header = "…" }); // placeholder so the submenu can open; filled on open
        MainMenu.Items.Add(tools);

        MainMenu.Items.Add(TopMenu("_Help",
            Item("_Keyboard shortcuts", IconKind.Keyboard, () => _ = Polish.PolishActions.OpenSettingsAsync(vm, "keys")),
            Item("_About DbMaster", IconKind.InformationOutline, vm.AboutCommand)));
    }
}
