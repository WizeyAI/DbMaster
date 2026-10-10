using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Controls;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.App.Tools;
using DbMaster.App.ViewModels;
using DbMaster.Core.Settings;
using DbMaster.Core.Storage;
using DbMaster.Core.Transfer;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Polish;

public sealed record SettingsSection(string Key, string Title, MaterialIconKind Icon);

public sealed partial class SettingsViewModel : DocumentViewModel
{
    public static IReadOnlyList<SettingsSection> Sections { get; } = new SettingsSection[]
    {
        new("appearance", "Appearance", MaterialIconKind.Palette),
        new("editor", "SQL editor", MaterialIconKind.CodeBraces),
        new("grid", "Results grid", MaterialIconKind.Table),
        new("behavior", "Behaviour and safety", MaterialIconKind.ShieldCheckOutline),
        new("tools", "PostgreSQL tools", MaterialIconKind.Tools),
        new("ai", "AI assistant", MaterialIconKind.Creation),
        new("keys", "Keyboard", MaterialIconKind.Keyboard),
        new("about", "About and data", MaterialIconKind.InformationOutline),
    };

    [ObservableProperty] private SettingsSection _section = Sections[0];

    public SettingsViewModel()
    {
        Title = "Settings";
        Icon = MaterialIconKind.Cog;
    }

    public AppSettings S => AppServices.Settings;
    public override string? StatusText => $"Settings are saved automatically to {AppPaths.File("settings.json")}";

    public void Changed() => AppServices.ApplySettings();

    public string? AiKey
    {
        get => SecretProtector.Unprotect(S.AiKeyProtected);
        set { S.AiKeyProtected = string.IsNullOrWhiteSpace(value) ? null : SecretProtector.Protect(value.Trim()); Changed(); }
    }

    public void ResetAll()
    {
        var keep = (S.AiKeyProtected, S.ExplorerWidth, S.EditorSplit);
        var d = new AppSettings { AiKeyProtected = keep.AiKeyProtected, ExplorerWidth = keep.ExplorerWidth, EditorSplit = keep.EditorSplit };
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite)) p.SetValue(S, p.GetValue(d));
        Changed();
    }
}

public sealed class SettingsView : UserControl
{
    private readonly ContentControl _page = new();
    private SettingsViewModel? _vm;

    public SettingsView()
    {
        Background = Ui.Res("Bg0");
        var nav = new ListBox { Classes = { "flat", "tree" }, Width = 220, ItemsSource = SettingsViewModel.Sections };
        nav.ItemTemplate = new FuncDataTemplate<SettingsSection>((s, _) => new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(12, 0),
            Children = { new MaterialIcon { Kind = s?.Icon ?? MaterialIconKind.Circle, Width = 16, Height = 16 }, new TextBlock { Text = s?.Title, VerticalAlignment = VerticalAlignment.Center } },
        });
        nav.SelectionChanged += (_, _) => { if (_vm != null && nav.SelectedItem is SettingsSection s) { _vm.Section = s; Show(); } };
        AutomationPropertiesHelper.Name(nav, "Settings sections");
        var navBox = new Border { Background = Ui.Res("Bg1"), BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(0, 10, 0, 0), Child = nav };
        var root = new DockPanel();
        DockPanel.SetDock(navBox, Dock.Left);
        root.Children.Add(navBox);
        root.Children.Add(new ScrollViewer { Content = _page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root;
        _nav = nav;
    }

    private readonly ListBox _nav;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as SettingsViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        _nav.SelectedItem = _vm.Section;
        Show();
    }

    private void OnVm(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.Section)) return;
        if (_nav.SelectedItem != _vm!.Section) _nav.SelectedItem = _vm.Section;
        else Show();
    }

    public void Show()
    {
        var vm = _vm!;
        var page = new StackPanel { Spacing = 6, Margin = new Thickness(28, 20, 28, 28), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        page.Children.Add(new TextBlock { Text = vm.Section.Title, Classes = { "h1" }, Margin = new Thickness(0, 0, 0, 10) });
        switch (vm.Section.Key)
        {
            case "appearance": Appearance(page, vm); break;
            case "editor": Editor(page, vm); break;
            case "grid": GridPage(page, vm); break;
            case "behavior": Behavior(page, vm); break;
            case "tools": ToolsPage(page, vm); break;
            case "ai": Ai(page, vm); break;
            case "keys": Keys(page, vm); break;
            default: About(page, vm); break;
        }
        _page.Content = page;
    }

    // ------------------------------------------------------------------ field builders

    private static Control Row(string label, Control input, string? help = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*"), Margin = new Thickness(0, 4) };
        var l = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        l.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        if (help != null) l.Children.Add(new TextBlock { Text = help, Classes = { "faint" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 16, 0) });
        Grid.SetColumn(input, 1);
        input.HorizontalAlignment = input.HorizontalAlignment == HorizontalAlignment.Stretch ? HorizontalAlignment.Left : input.HorizontalAlignment;
        input.VerticalAlignment = VerticalAlignment.Center;
        AutomationPropertiesHelper.Name(input, label);
        g.Children.Add(l);
        g.Children.Add(input);
        return g;
    }

    private static Control Header(string text) => new TextBlock { Text = text, Classes = { "section" }, Margin = new Thickness(0, 14, 0, 2) };

    private static ToggleSwitch Toggle(bool value, Action<bool> set)
    {
        var t = new ToggleSwitch { IsChecked = value, OnContent = null, OffContent = null };
        t.IsCheckedChanged += (_, _) => set(t.IsChecked == true);
        return t;
    }

    private static NumericUpDown Number(double value, double min, double max, double step, Action<double> set, string format = "0")
    {
        var n = new NumericUpDown { Value = (decimal)value, Minimum = (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, FormatString = format, Width = 140 };
        n.ValueChanged += (_, _) => { if (n.Value is decimal d) set((double)d); };
        return n;
    }

    private static TextBox Text(string? value, Action<string> set, double width = 320, string? placeholder = null, bool password = false)
    {
        var t = new TextBox { Text = value, Width = width, PlaceholderText = placeholder };
        if (password) t.PasswordChar = '•';
        void Commit() => set((t.Text ?? "").Trim());
        t.LostFocus += (_, _) => Commit();
        t.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return t;
    }

    private static ComboBox Choice<T>(IReadOnlyList<T> items, T selected, Action<T> set, Func<T, string>? label = null, double width = 200)
    {
        var c = new ComboBox { ItemsSource = items, SelectedItem = selected, Width = width };
        if (label != null) c.ItemTemplate = new FuncDataTemplate<T>((x, _) => new TextBlock { Text = x is null ? "" : label(x) });
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is T v) set(v); };
        return c;
    }

    // ------------------------------------------------------------------ pages

    private static void Appearance(StackPanel p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(Row("Theme", Choice(Enum.GetValues<ThemeMode>(), s.Theme, v => { s.Theme = v; vm.Changed(); }, v => v == ThemeMode.System ? "Follow Windows" : v.ToString())));
        var swatches = new WrapPanel();
        foreach (var (name, hex) in DbMaster.App.Services.Appearance.Accents)
        {
            Color? color = hex.Length == 0 ? null : Color.Parse(hex);
            var b = new Button
            {
                Width = 30, Height = 30, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(0), CornerRadius = new CornerRadius(15),
                Background = color is { } c ? new SolidColorBrush(c) : Ui.Res("Bg2"),
                BorderThickness = new Thickness(string.Equals(s.AccentColor, hex, StringComparison.OrdinalIgnoreCase) ? 3 : 1),
                BorderBrush = string.Equals(s.AccentColor, hex, StringComparison.OrdinalIgnoreCase) ? Ui.Res("TextBrush") : Ui.Res("BorderBrush"),
                Content = hex.Length == 0 ? new MaterialIcon { Kind = MaterialIconKind.ThemeLightDark, Width = 15, Height = 15 } : null,
            };
            ToolTip.SetTip(b, name);
            AutomationPropertiesHelper.Name(b, "Accent " + name);
            var h = hex;
            b.Click += (_, _) => { s.AccentColor = h; vm.Changed(); (b.FindAncestorOfType<SettingsView>())?.Show(); };
            swatches.Children.Add(b);
        }
        p.Children.Add(Row("Accent colour", swatches, "Used for selection, focus and primary buttons."));
        p.Children.Add(Row("Density", Choice(Enum.GetValues<Density>(), s.Density, v => { s.Density = v; vm.Changed(); }), "Compact fits more rows in result grids."));
    }

    private static readonly string[] Fonts = { "Cascadia Mono, Cascadia Code, Consolas, JetBrains Mono, Menlo, monospace", "Cascadia Code", "Consolas", "JetBrains Mono", "Fira Code", "Courier New" };

    private static void Editor(StackPanel p, SettingsViewModel vm)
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
        p.Children.Add(Header("Preview"));
        var editor = new SqlEditor { Height = 150, IsReadOnly = true, Text = "-- Orders per customer\nSELECT c.name, count(o.id) AS orders\nFROM shop.customers c\nLEFT JOIN shop.orders o ON o.customer_id = c.id\nWHERE c.created_at > now() - interval '30 days'\nGROUP BY c.name\nORDER BY 2 DESC;" };
        p.Children.Add(new Border { BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = editor });
    }

    private static void GridPage(StackPanel p, SettingsViewModel vm)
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
        var rows = Enumerable.Range(1, 8).Select(i => new[] { i.ToString(), $"Customer {i}", (i * 37.5).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), i % 3 == 0 ? null : $"note {i}" }).ToList<string?[]>();
        p.Children.Add(new Border { Height = 230, BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = new DataGridView { Source = new ListGridSource(cols, rows) } });
    }

    private static void Behavior(StackPanel p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(Row("Auto-commit in new query tabs", Toggle(s.AutoCommitDefault, v => { s.AutoCommitDefault = v; vm.Changed(); }), "Off starts every tab in manual-commit mode."));
        p.Children.Add(Row("Stop scripts at the first error", Toggle(s.StopOnError, v => { s.StopOnError = v; vm.Changed(); })));
        p.Children.Add(Row("Confirm destructive statements", Toggle(s.ConfirmDestructive, v => { s.ConfirmDestructive = v; vm.Changed(); }), "DELETE or UPDATE without WHERE, DROP, TRUNCATE, and any write on a production connection."));
        p.Children.Add(Row("Reopen tabs on start", Toggle(s.RestoreSession, v => { s.RestoreSession = v; vm.Changed(); }), "Unsaved query text is kept between sessions."));
    }

    private static void ToolsPage(StackPanel p, SettingsViewModel vm)
    {
        var s = vm.S;
        var status = new StackPanel { Spacing = 2 };
        void Detect()
        {
            status.Children.Clear();
            foreach (var name in new[] { "pg_dump", "pg_restore", "psql", "pg_dumpall" })
            {
                var found = PgTools.FindAll(name, s.PgToolsPath);
                status.Children.Add(new TextBlock
                {
                    Text = found.Count == 0 ? $"{name}: not found" : $"{name}: {string.Join(", ", found.Take(3).Select(f => $"{f.Version.ToString(2)} ({f.Path})"))}",
                    Classes = { found.Count == 0 ? "error" : "dim" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                });
            }
        }
        var path = Text(s.PgToolsPath, v => { s.PgToolsPath = v.Length == 0 ? null : v; vm.Changed(); Detect(); }, 420, "Folder containing pg_dump.exe (optional)");
        var browse = Ui.Tool(MaterialIconKind.FolderOpenOutline, "Browse…", async () =>
        {
            var dir = await Dialogs.PickFolderAsync("PostgreSQL bin folder");
            if (dir == null) return;
            path.Text = dir;
            s.PgToolsPath = dir;
            vm.Changed();
            Detect();
        });
        p.Children.Add(Row("Tools folder", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { path, browse } },
            "Backup and restore use pg_dump and pg_restore. A \"pgtools\" folder next to DbMaster.exe, PATH and standard install folders are searched too; the newest version that supports the server is used."));
        p.Children.Add(Header("Found"));
        p.Children.Add(status);
        Detect();
    }

    private static readonly string[] Models = { "claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-1" };
    private static readonly string[] Efforts = { "low", "medium", "high", "xhigh", "max" };

    private static void Ai(StackPanel p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(new Border
        {
            Classes = { "card" }, Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, FontSize = 12.5,
                Text = "Off by default. When on, the assistant sends your question, the SQL you ask about and (if allowed below) table and column names to the Claude API using your own API key. Row data is never sent. The key is stored encrypted for your Windows account.",
            },
        });
        p.Children.Add(Row("Enable the assistant", Toggle(s.AiEnabled, v => { s.AiEnabled = v; vm.Changed(); })));
        p.Children.Add(Row("API key", Text(vm.AiKey, v => vm.AiKey = v, 360, "sk-ant-…", password: true), "From console.anthropic.com. Saved encrypted."));
        var model = new ComboBox { ItemsSource = Models.Contains(s.AiModel) ? Models : Models.Prepend(s.AiModel).ToArray(), SelectedItem = s.AiModel, Width = 220 };
        model.SelectionChanged += (_, _) => { if (model.SelectedItem is string m) { s.AiModel = m; vm.Changed(); } };
        p.Children.Add(Row("Model", model, "Claude Opus 5.5 is the default. Smaller models answer faster and cost less."));
        p.Children.Add(Row("Effort", Choice(Efforts, Efforts.Contains(s.AiEffort) ? s.AiEffort : "medium", v => { s.AiEffort = v; vm.Changed(); }), "Higher effort thinks longer on hard queries."));
        p.Children.Add(Row("Send schema", Toggle(s.AiSendSchema, v => { s.AiSendSchema = v; vm.Changed(); }), "Table, column and foreign key names make answers match your database."));
        p.Children.Add(Row("API endpoint", Text(s.AiEndpoint, v => { s.AiEndpoint = v.Length == 0 ? null : v; vm.Changed(); }, 360, "https://api.anthropic.com (default)"), "Only change this for a proxy or gateway."));
    }

    private static void Keys(StackPanel p, SettingsViewModel vm)
    {
        var s = vm.S;
        p.Children.Add(new TextBlock { Text = "Click a shortcut and press the new key combination. Backspace clears it back to the default.", Classes = { "dim" }, TextWrapping = TextWrapping.Wrap });
        var conflicts = new TextBlock { Classes = { "error" }, TextWrapping = TextWrapping.Wrap };
        void Refresh() { var c = Keymap.Conflicts(); conflicts.Text = c.Count == 0 ? "" : "Conflicts: " + string.Join("; ", c); conflicts.IsVisible = c.Count > 0; }
        foreach (var e in Keymap.Entries)
        {
            var entry = e;
            var box = new TextBox { Text = e.Gesture, Width = 200, IsReadOnly = true, Cursor = new Cursor(StandardCursorType.Hand) };
            box.AddHandler(KeyDownEvent, (_, k) =>
            {
                k.Handled = true;
                if (k.Key == Key.Back) { s.KeyBindings.Remove(entry.Id); box.Text = entry.DefaultGesture; vm.Changed(); Refresh(); return; }
                if (k.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.Tab && k.KeyModifiers == KeyModifiers.None) return;
                var g = new KeyGesture(k.Key, k.KeyModifiers).ToString();
                box.Text = g;
                if (g == entry.DefaultGesture) s.KeyBindings.Remove(entry.Id); else s.KeyBindings[entry.Id] = g;
                vm.Changed();
                Refresh();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            p.Children.Add(Row(e.Title, box));
        }
        p.Children.Add(conflicts);
        Refresh();
        p.Children.Add(Ui.Tool(MaterialIconKind.Restore, "Restore all defaults", () => { s.KeyBindings.Clear(); vm.Changed(); p.FindAncestorOfType<SettingsView>()?.Show(); }));
        p.Children.Add(Header("SQL editor (fixed)"));
        foreach (var (title, keys) in Keymap.EditorShortcuts)
            p.Children.Add(Row(title, new TextBlock { Text = keys, Classes = { "dim" } }));
    }

    private static void About(StackPanel p, SettingsViewModel vm)
    {
        var version = typeof(SettingsView).Assembly.GetName().Version?.ToString(3) ?? "";
        p.Children.Add(Row("Version", new TextBlock { Text = $"DbMaster {version} · .NET {Environment.Version} · {(AppPaths.IsPortable ? "portable" : "per-user data")}" }));
        var dir = new SelectableTextBlock { Text = AppPaths.DataDir, TextWrapping = TextWrapping.Wrap };
        p.Children.Add(Row("Data folder", dir, "Connections, settings, history, snippets and open tabs. Copy this folder to move DbMaster to another machine (passwords are encrypted per Windows account and must be re-entered)."));
        p.Children.Add(Ui.Tool(MaterialIconKind.FolderOpenOutline, "Open data folder", () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.DataDir) { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Notify(ex.Message, NotifyLevel.Error); }
        }));
        p.Children.Add(Row("Error log", new SelectableTextBlock { Text = AppPaths.File("error.log"), TextWrapping = TextWrapping.Wrap }, "Unexpected errors are written here; nothing is sent anywhere."));
        p.Children.Add(Header("Reset"));
        p.Children.Add(Ui.Tool(MaterialIconKind.Restore, "Reset all settings to defaults…", async () =>
        {
            if (!await Dialogs.ConfirmAsync("Reset settings", "Restore every setting to its default? Connections, history and the AI key are kept.", "Reset", danger: true)) return;
            vm.ResetAll();
            p.FindAncestorOfType<SettingsView>()?.Show();
        }));
    }
}

/// <summary>Screen reader names for custom controls and icon-only buttons.</summary>
public static class AutomationPropertiesHelper
{
    public static void Name(Control c, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(c)))
            Avalonia.Automation.AutomationProperties.SetName(c, name);
    }
}

internal static class VisualFind
{
    public static T? FindAncestorOfType<T>(this Visual v) where T : Visual => Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<T>(v);
}
