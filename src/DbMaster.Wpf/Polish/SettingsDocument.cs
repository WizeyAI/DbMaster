using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.Core.Settings;
using ThemeMode = DbMaster.Core.Settings.ThemeMode;
using DbMaster.Core.Storage;
using DbMaster.Core.Transfer;
using DbMaster.Wpf.Admin;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Polish;

public sealed record SettingsSection(string Key, string Title, IconKind Icon);

public sealed partial class SettingsViewModel : DocumentViewModel
{
    public static IReadOnlyList<SettingsSection> Sections { get; } = new SettingsSection[]
    {
        new("appearance", "Appearance", IconKind.Palette),
        new("editor", "SQL editor", IconKind.CodeBraces),
        new("grid", "Results grid", IconKind.Table),
        new("behavior", "Behaviour and safety", IconKind.ShieldCheckOutline),
        new("tools", "PostgreSQL tools", IconKind.Tools),
        new("keys", "Keyboard", IconKind.Keyboard),
        new("about", "About and data", IconKind.InformationOutline),
    };

    [ObservableProperty] private SettingsSection _section = Sections[0];

    public SettingsViewModel()
    {
        Title = "Settings";
        Icon = IconKind.Cog;
    }

    public AppSettings S => AppServices.Settings;
    public override string? StatusText => $"Settings are saved automatically to {AppPaths.File("settings.json")}";

    public void Changed() => AppServices.ApplySettings();

    public void ResetAll()
    {
        var d = new AppSettings { ExplorerWidth = S.ExplorerWidth, EditorSplit = S.EditorSplit };
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite)) p.SetValue(S, p.GetValue(d));
        Changed();
    }
}

/// <summary>Windows 11 Settings layout: navigation on the left, a page of setting cards beside it.</summary>
public sealed class SettingsView : UserControl
{
    private readonly ContentControl _page = new() { Focusable = false };
    private readonly ScrollViewer _scroll;
    private readonly ListBox _nav;
    private SettingsViewModel? _vm;

    public SettingsView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
        _nav = new ListBox { Width = 220, ItemsSource = SettingsViewModel.Sections }.Styled("FlatList");
        _nav.ItemContainerStyle = UiKit.Style("TreeItem");
        _nav.ItemTemplate = CodeTemplate.For<SettingsSection>(s => new Stack
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 10, 0),
            Children = { new AppIcon { Kind = s.Icon, Width = 16, Height = 16 }, UiKit.Text(s.Title) },
        });
        _nav.SelectionChanged += (_, _) =>
        {
            if (_vm == null || _nav.SelectedItem is not SettingsSection s) return;
            if (s != _vm.Section) _vm.Section = s; // OnVm shows the page
            else Show();
        };
        AutomationPropertiesHelper.Name(_nav, "Settings sections");
        var navBox = new Border { Padding = new Thickness(4, 10, 0, 0), Child = _nav }.Docked(Dock.Left);
        _scroll = new ScrollViewer { Content = _page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        Content = new DockPanel { Children = { navBox, _scroll } };

        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => { if (_vm != null) _vm.PropertyChanged -= OnVm; _vm = null; };
    }

    private void Attach()
    {
        var vm = DataContext as SettingsViewModel;
        if (vm == _vm) return;
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = vm;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        if (!Equals(_nav.SelectedItem, _vm.Section)) _nav.SelectedItem = _vm.Section; // shows the page through SelectionChanged
        else Show();
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.Section) || _vm == null) return;
        if (!Equals(_nav.SelectedItem, _vm.Section)) _nav.SelectedItem = _vm.Section;
        else Show();
    }

    public void Show()
    {
        var vm = _vm;
        if (vm == null) return;
        var page = new Stack { Spacing = 3, Margin = new Thickness(20, 12, 20, 20), MaxWidth = 1000 };
        page.Children.Add(new TextBlock { Text = vm.Section.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        switch (vm.Section.Key)
        {
            case "appearance": AppearancePage(page, vm); break;
            case "editor": Editor(page, vm); break;
            case "grid": GridPage(page, vm); break;
            case "behavior": Behavior(page, vm); break;
            case "tools": ToolsPage(page, vm); break;
            case "keys": Keys(page, vm); break;
            default: About(page, vm); break;
        }
        _page.Content = page;
    }

    /// <summary>Rebuilds the current page while keeping the scroll position (after a change that alters the page itself).</summary>
    private void Rebuild()
    {
        var offset = _scroll.VerticalOffset;
        Show();
        _scroll.UpdateLayout();
        _scroll.ScrollToVerticalOffset(offset);
    }

    // ------------------------------------------------------------------ field builders

    /// <summary>One setting as a Windows 11 Settings card: title and description on the left, the control on the right.</summary>
    private static FrameworkElement Row(string label, FrameworkElement input, string? help = null)
    {
        var g = new Grid().Cols("*,Auto");
        var l = new Stack { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        l.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        if (help != null) l.Children.Add(new TextBlock { Text = help, FontSize = 12, TextWrapping = TextWrapping.Wrap }.Styled("Dim"));
        input.HorizontalAlignment = HorizontalAlignment.Right;
        input.VerticalAlignment = VerticalAlignment.Center;
        AutomationPropertiesHelper.Name(input, label);
        g.Children.Add(l.At(0, 0));
        g.Children.Add(input.At(0, 1));
        return new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 5, 12, 5), MinHeight = 40, Child = g,
        }.Dyn(Border.BackgroundProperty, "Bg1").Dyn(Border.BorderBrushProperty, "BorderBrush");
    }

    private static FrameworkElement Header(string text) => new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) };

    private static Button Tool(IconKind icon, string text, Action click)
    {
        var b = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Content = new Stack { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new AppIcon { Kind = icon, Width = 16, Height = 16 }, UiKit.Text(text) } },
        }.Styled("ToolButton");
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    private static CheckBox Toggle(bool value, Action<bool> set)
    {
        var t = new CheckBox { IsChecked = value };
        t.OnToggled(set);
        return t;
    }

    /// <summary>A number box (WPF has no NumericUpDown): commits on Enter or focus loss, Up/Down step, the value is clamped.</summary>
    private static TextBox Number(double value, double min, double max, double step, Action<double> set, string format = "0")
    {
        var current = value;
        var t = new TextBox { Width = 120, Text = current.ToString(format, CultureInfo.CurrentCulture), HorizontalContentAlignment = HorizontalAlignment.Right };
        void Show() => t.Text = current.ToString(format, CultureInfo.CurrentCulture);
        void Commit(double v)
        {
            v = Math.Clamp(step >= 1 ? Math.Round(v) : Math.Round(v, 2), min, max); // whole-number settings stay whole
            if (v != current) { current = v; set(v); }
            Show();
        }
        void Parse()
        {
            var s = Regex.Replace(t.Text ?? "", @"[^\d.,\-]", "");
            if (double.TryParse(s, NumberStyles.Number, CultureInfo.CurrentCulture, out var d)) Commit(d);
            else Show();
        }
        t.LostKeyboardFocus += (_, _) => Parse();
        t.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Parse(); e.Handled = true; }
            else if (e.Key == Key.Up) { Commit(current + step); e.Handled = true; }
            else if (e.Key == Key.Down) { Commit(current - step); e.Handled = true; }
        };
        return t;
    }

    private static TextBox Text(string? value, Action<string> set, double width = 320, string? placeholder = null)
    {
        var t = new TextBox { Text = value ?? "", Width = width };
        if (placeholder != null) t.Hint(placeholder);
        var last = (value ?? "").Trim();
        void Commit()
        {
            var v = (t.Text ?? "").Trim();
            if (v == last) return; // focus moved without an edit
            last = v;
            set(v);
        }
        t.LostKeyboardFocus += (_, _) => Commit();
        t.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return t;
    }

    private static ComboBox Choice<T>(IReadOnlyList<T> items, T selected, Action<T> set, Func<T, string>? label = null, double width = 200)
    {
        var c = new ComboBox { ItemsSource = items, Width = width };
        if (label != null) c.ItemTemplate = CodeTemplate.For<T>(x => UiKit.Text(x is null ? "" : label(x)));
        c.SelectedItem = selected;
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is T v) set(v); };
        return c;
    }

    // ------------------------------------------------------------------ pages

    private void AppearancePage(Stack p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(Row("Theme", Choice(Enum.GetValues<ThemeMode>(), s.Theme, v => { s.Theme = v; vm.Changed(); }, v => v == ThemeMode.System ? "Follow Windows" : v.ToString())));
        var swatches = new WrapPanel { MaxWidth = 340 };
        foreach (var (name, hex) in Services.Appearance.Accents)
        {
            var selected = string.Equals(s.AccentColor, hex, StringComparison.OrdinalIgnoreCase);
            var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(selected ? 3 : 1) };
            if (hex.Length == 0)
            {
                dot.SetResourceReference(Border.BackgroundProperty, "Bg2");
                dot.Child = new AppIcon { Kind = IconKind.ThemeLightDark, Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            }
            else dot.Background = Icons.Brush(hex);
            dot.SetResourceReference(Border.BorderBrushProperty, selected ? "TextBrush" : "BorderBrush");
            var b = new Button { Padding = new Thickness(2), Margin = new Thickness(0, 2, 4, 2), Content = dot }.Styled("ToolButton").Tip(name);
            System.Windows.Automation.AutomationProperties.SetName(b, "Accent " + name);
            var h = hex;
            b.Click += (_, _) => { s.AccentColor = h; vm.Changed(); Rebuild(); };
            swatches.Children.Add(b);
        }
        p.Children.Add(Row("Accent colour", swatches, "Used for selection, focus and primary buttons."));
        p.Children.Add(Row("Tabs that don't fit", Choice(new[] { "Scroll", "Wrap onto more rows" }, s.WrapTabs ? "Wrap onto more rows" : "Scroll", v => { s.WrapTabs = v != "Scroll"; vm.Changed(); }),
            "Scroll keeps one row of tabs with a slim scrollbar below them (mouse wheel scrolls too)."));
        p.Children.Add(Row("Density", Choice(Enum.GetValues<Density>(), s.Density, v => { s.Density = v; vm.Changed(); }), "Compact fits more rows in result grids."));
    }

    private static readonly string[] Fonts = { "Cascadia Mono, Cascadia Code, Consolas, JetBrains Mono, Menlo, monospace", "Cascadia Code", "Consolas", "JetBrains Mono", "Fira Code", "Courier New" };

    private static void Editor(Stack p, SettingsViewModel vm)
    {
        var s = vm.S;
        var fonts = Fonts.Contains(s.EditorFontFamily) ? Fonts.ToList() : Fonts.Prepend(s.EditorFontFamily).ToList();
        p.Children.Add(Row("Font", Choice(fonts, s.EditorFontFamily, v => { s.EditorFontFamily = v; vm.Changed(); }, v => v.Split(',')[0] + (v.Contains(',') ? " (with fallbacks)" : ""), 320)));
        p.Children.Add(Row("Font size", Number(s.EditorFontSize, 8, 32, 0.5, v => { s.EditorFontSize = v; vm.Changed(); }, "0.0")));
        p.Children.Add(Row("Tab size", Number(s.TabSize, 1, 8, 1, v => { s.TabSize = (int)v; vm.Changed(); })));
        p.Children.Add(Row("Line numbers", Toggle(s.EditorShowLineNumbers, v => { s.EditorShowLineNumbers = v; vm.Changed(); })));
        p.Children.Add(Row("Word wrap", Toggle(s.EditorWordWrap, v => { s.EditorWordWrap = v; vm.Changed(); })));
        p.Children.Add(Row("Highlight current line", Toggle(s.EditorHighlightCurrentLine, v => { s.EditorHighlightCurrentLine = v; vm.Changed(); })));
        p.Children.Add(Row("Uppercase keywords", Toggle(s.UppercaseKeywords, v => { s.UppercaseKeywords = v; vm.Changed(); }), "Applies to completion and Format SQL."));
        p.Children.Add(Row("Complete while typing", Toggle(s.AutoCompleteOnType, v => { s.AutoCompleteOnType = v; vm.Changed(); }), "Ctrl+Space always opens completion."));
        p.Children.Add(Row("Check for schema changes every", Number(s.SchemaRefreshSeconds, 0, 3600, 15, v => { s.SchemaRefreshSeconds = (int)v; vm.Changed(); }, "0 's'"),
            "Keeps completion current when objects change outside this app. One small catalog query; 0 turns it off."));
        p.Children.Add(Header("Preview"));
        var editor = new SqlEditor { Height = 150, IsReadOnly = true, Text = "-- Orders per customer\nSELECT c.name, count(o.id) AS orders\nFROM shop.customers c\nLEFT JOIN shop.orders o ON o.customer_id = c.id\nWHERE c.created_at > now() - interval '30 days'\nGROUP BY c.name\nORDER BY 2 DESC;" };
        p.Children.Add(new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = editor }.Dyn(Border.BorderBrushProperty, "BorderBrush"));
    }

    private static void GridPage(Stack p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(Row("Font size", Number(s.GridFontSize, 9, 24, 0.5, v => { s.GridFontSize = v; vm.Changed(); }, "0.0")));
        p.Children.Add(Row("Striped rows", Toggle(s.AlternateRowColors, v => { s.AlternateRowColors = v; vm.Changed(); })));
        p.Children.Add(Row("Row numbers", Toggle(s.ShowRowNumbers, v => { s.ShowRowNumbers = v; vm.Changed(); })));
        p.Children.Add(Row("Show NULL as", Text(s.NullDisplay, v => { s.NullDisplay = v.Length == 0 ? "NULL" : v; vm.Changed(); }, 140)));
        p.Children.Add(Row("Rows kept per query result", Number(s.MaxRowsInEditor, 1000, 10_000_000, 10_000, v => { s.MaxRowsInEditor = (int)v; vm.Changed(); }, "N0"), "Beyond this the result stops streaming; export streams everything."));
        p.Children.Add(Row("Table page size", Number(s.TablePageSize, 100, 1_000_000, 500, v => { s.TablePageSize = (int)v; vm.Changed(); }, "N0"), "Rows loaded at a time when browsing table data."));
        p.Children.Add(Row("Exact row counts", Toggle(s.ExactCountsByDefault, v => { s.ExactCountsByDefault = v; vm.Changed(); }), "Off uses the planner's estimate, which is instant on big tables."));
        p.Children.Add(Header("Preview"));
        var cols = new[] { ("id", "integer", 23u), ("name", "text", 25u), ("total", "numeric", 1700u), ("note", "text", 25u) }.Select(c => new GridColumn { Name = c.Item1, TypeName = c.Item2, TypeOid = c.Item3 }).ToList();
        var rows = Enumerable.Range(1, 8).Select(i => new[] { i.ToString(), $"Customer {i}", (i * 37.5).ToString("0.00", CultureInfo.InvariantCulture), i % 3 == 0 ? null : $"note {i}" }).ToList<string?[]>();
        p.Children.Add(new Border { Height = 230, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = new DataGridView { Source = new ListGridSource(cols, rows) } }
            .Dyn(Border.BorderBrushProperty, "BorderBrush"));
    }

    private static void Behavior(Stack p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(Row("Auto-commit in new query tabs", Toggle(s.AutoCommitDefault, v => { s.AutoCommitDefault = v; vm.Changed(); }), "Off starts every tab in manual-commit mode."));
        p.Children.Add(Row("Stop scripts at the first error", Toggle(s.StopOnError, v => { s.StopOnError = v; vm.Changed(); })));
        p.Children.Add(Row("Confirm destructive statements", Toggle(s.ConfirmDestructive, v => { s.ConfirmDestructive = v; vm.Changed(); }), "DELETE or UPDATE without WHERE, DROP, TRUNCATE, and any write on a production connection."));
        p.Children.Add(Row("Reopen tabs on start", Toggle(s.RestoreSession, v => { s.RestoreSession = v; vm.Changed(); }), "Unsaved query text is kept between sessions."));
    }

    private static void ToolsPage(Stack p, SettingsViewModel vm)
    {
        var s = vm.S;
        var status = new Stack { Spacing = 2 };
        int detectRun = 0;
        void Detect() => _ = DetectAsync();
        async Task DetectAsync()
        {
            // every candidate is started with "--version": do that off the UI thread, and only show the latest run
            int run = ++detectRun;
            var configured = s.PgToolsPath;
            status.Children.Clear();
            status.Children.Add(UiKit.Text("Looking for tools…", "Dim", 12));
            var names = new[] { "pg_dump", "pg_restore", "psql", "pg_dumpall" };
            List<List<PgTool>> found;
            try { found = await Task.Run(() => names.Select(n => PgTools.FindAll(n, configured)).ToList()); }
            catch (Exception ex) { found = names.Select(_ => new List<PgTool>()).ToList(); App.Log(ex); }
            if (run != detectRun) return;
            status.Children.Clear();
            for (int i = 0; i < names.Length; i++)
            {
                var name = names[i];
                var list = found[i];
                status.Children.Add(UiKit.Text(
                    list.Count == 0 ? $"{name}: not found" : $"{name}: {string.Join(", ", list.Take(3).Select(f => $"{f.Version.ToString(2)} ({f.Path})"))}",
                    list.Count == 0 ? "Error" : "Dim", 12, wrap: true));
            }
        }
        var path = Text(s.PgToolsPath, v =>
        {
            s.PgToolsPath = v.Length == 0 ? null : v;
            vm.Changed();
            Detect();
        }, 360, "Folder containing pg_dump.exe (optional)");
        var browse = Tool(IconKind.FolderOpenOutline, "Browse…", async () =>
        {
            var dir = await Dialogs.PickFolderAsync("PostgreSQL bin folder");
            if (dir == null) return;
            path.Text = dir;
            s.PgToolsPath = dir;
            vm.Changed();
            Detect();
        });
        p.Children.Add(Row("Tools folder", new Stack { Orientation = Orientation.Horizontal, Spacing = 6, Children = { path, browse } },
            "Backup and restore use pg_dump and pg_restore. A \"pgtools\" folder next to DbMaster.exe, PATH and standard install folders are searched too; the newest version that supports the server is used."));
        p.Children.Add(Header("Found"));
        p.Children.Add(status);
        Detect();
    }

    private static readonly Key[] ModifierOnlyKeys = { Key.LeftCtrl, Key.RightCtrl, Key.LeftShift, Key.RightShift, Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin, Key.System, Key.ImeProcessed, Key.DeadCharProcessed };
    private static readonly KeyGestureConverter GestureConverter = new();

    private void Keys(Stack p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(new TextBlock { Text = "Click a shortcut and press the new key combination. Backspace clears it back to the default.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) }.Styled("Dim"));
        var conflicts = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }.Styled("Error");
        void Refresh() { var c = Keymap.Conflicts(); conflicts.Text = c.Count == 0 ? "" : "Conflicts: " + string.Join("; ", c); conflicts.Visibility = UiKit.Vis(c.Count > 0); }
        foreach (var e in Keymap.Entries)
        {
            var entry = e;
            var box = new TextBox { Text = e.Gesture, Width = 200, IsReadOnly = true, IsReadOnlyCaretVisible = false, Cursor = Cursors.Hand };
            box.PreviewKeyDown += (_, k) =>
            {
                var mods = Keyboard.Modifiers;
                var key = k.Key == Key.System ? k.SystemKey : k.Key;
                if (key == Key.Tab && mods is ModifierKeys.None or ModifierKeys.Shift) return; // keep keyboard navigation
                k.Handled = true;
                if (key == Key.Back && mods == ModifierKeys.None) { s.KeyBindings.Remove(entry.Id); box.Text = entry.DefaultGesture; vm.Changed(); Refresh(); return; }
                if (ModifierOnlyKeys.Contains(key)) return; // wait for the real key
                string g;
                try { g = GestureConverter.ConvertToInvariantString(new KeyGesture(key, mods)) ?? ""; }
                catch (NotSupportedException) { return; } // e.g. a plain letter: not a valid window shortcut
                if (g.Length == 0 || !Keymap.TryParse(g, out KeyGesture? _)) return;
                if (SameGesture(g, entry.DefaultGesture)) { s.KeyBindings.Remove(entry.Id); box.Text = entry.DefaultGesture; }
                else { s.KeyBindings[entry.Id] = g; box.Text = g; }
                vm.Changed();
                Refresh();
            };
            p.Children.Add(Row(e.Title, box));
        }
        p.Children.Add(conflicts);
        Refresh();
        p.Children.Add(Tool(IconKind.Restore, "Restore all defaults", () => { s.KeyBindings.Clear(); vm.Changed(); Rebuild(); }));
        p.Children.Add(Header("SQL editor (fixed)"));
        foreach (var (title, keys) in Keymap.EditorShortcuts)
            p.Children.Add(Row(title, UiKit.Text(keys, "Dim")));
    }

    /// <summary>True when two gesture texts name the same keys (e.g. "Ctrl+OemPipe" and "Ctrl+Oem5").</summary>
    private static bool SameGesture(string a, string b) =>
        Keymap.TryParse(a, out var ga) && Keymap.TryParse(b, out var gb) && ga != null && gb != null && ga.Key == gb.Key && ga.Modifiers == gb.Modifiers;

    private void About(Stack p, SettingsViewModel vm)
    {
        var version = typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "";
        p.Children.Add(Row("Version", UiKit.Text($"DbMaster {version} · .NET {Environment.Version} · {(AppPaths.IsPortable ? "portable" : "per-user data")}")));
        var dir = UiKit.SelectableText(AppPaths.DataDir);
        dir.MaxWidth = 420;
        p.Children.Add(Row("Data folder", dir, "Connections, settings, history, snippets and open tabs. Copy this folder to move DbMaster to another machine (passwords are encrypted per Windows account and must be re-entered)."));
        p.Children.Add(Tool(IconKind.FolderOpenOutline, "Open data folder", () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Notify(ex.Message, NotifyLevel.Error); }
        }));
        var log = UiKit.SelectableText(AppPaths.File("error.log"));
        log.MaxWidth = 420;
        p.Children.Add(Row("Error log", log, "Unexpected errors are written here; nothing is sent anywhere."));
        p.Children.Add(Header("Reset"));
        p.Children.Add(Tool(IconKind.Restore, "Reset all settings to defaults…", async () =>
        {
            if (!await Dialogs.ConfirmAsync("Reset settings", "Restore every setting to its default? Connections and history are kept.", "Reset", danger: true)) return;
            vm.ResetAll();
            Rebuild();
        }));
    }
}

/// <summary>Screen reader names for custom controls and icon-only buttons.</summary>
public static class AutomationPropertiesHelper
{
    public static void Name(FrameworkElement c, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(c)))
            System.Windows.Automation.AutomationProperties.SetName(c, name);
    }
}
