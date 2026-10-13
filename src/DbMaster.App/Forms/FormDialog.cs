using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DbMaster.App.Controls;
using DbMaster.App.Services;
using DbMaster.Core.Ddl;

namespace DbMaster.App.Forms;

public static class FormDialog
{
    /// <summary>Shows the form; returns true when the generated SQL was executed successfully.</summary>
    public static async Task<bool> ShowAsync(DdlForm form)
    {
        if (Dialogs.TestConfirmHandler != null) return await RunHeadlessAsync(form);
        var values = new FormValues();
        var preview = new SqlEditor { IsReadOnly = !form.PreviewEditable };
        var error = new SelectableTextBlock { Classes = { "mono" }, Foreground = Icons.Brush("#F26B6B"), TextWrapping = TextWrapping.Wrap, IsVisible = false, FontSize = 12.5 };
        var rows = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 12, 0) };
        var visibility = new List<(FormField f, Control c)>();
        bool userEditedSql = false;
        bool touched = false; // validation messages wait until the user changes something or presses OK
        string lastGenerated = "";

        void Refresh()
        {
            foreach (var (f, c) in visibility) c.IsVisible = f.VisibleWhen?.Invoke(values) ?? true;
            string sql;
            try { sql = form.BuildSql(values); }
            catch (Exception ex) { sql = "-- " + ex.Message; }
            if (!userEditedSql || preview.Text == lastGenerated) { preview.Text = sql; userEditedSql = false; }
            lastGenerated = sql;
            var problem = touched ? form.Validate?.Invoke(values) : null;
            error.Text = problem ?? "";
            error.IsVisible = problem != null;
        }

        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        debounce.Tick += (_, _) => { debounce.Stop(); Refresh(); };
        void Changed() { touched = true; debounce.Stop(); debounce.Start(); }
        preview.TextChanged += (_, _) => { if (preview.Text != lastGenerated) userEditedSql = true; };

        foreach (var f in form.Fields)
        {
            Control row;
            switch (f)
            {
                case TextField t:
                {
                    values[t.Key] = t.Initial;
                    var box = new TextBox
                    {
                        Text = t.Initial, PlaceholderText = t.Placeholder, PasswordChar = t.Password ? '•' : default, AcceptsReturn = t.Multiline,
                        TextWrapping = t.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = t.Multiline ? 90 : 0, MaxHeight = t.Multiline ? 220 : double.PositiveInfinity,
                    };
                    if (t.Mono) box.Classes.Add("mono");
                    box.TextChanged += (_, _) => { values[t.Key] = box.Text; Changed(); };
                    row = Labeled(t.Label + (t.Required ? " *" : ""), box, t.Help);
                    break;
                }
                case FileField ff:
                {
                    values[ff.Key] = ff.Initial;
                    var box = new TextBox { Text = ff.Initial };
                    box.TextChanged += (_, _) => { values[ff.Key] = box.Text; Changed(); };
                    var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
                    browse.Click += async (_, _) =>
                    {
                        string? p = ff.Folder ? await Dialogs.PickFolderAsync(ff.Label)
                            : ff.Save ? await Dialogs.SaveFileAsync(ff.Label, ff.SuggestedName ?? Path.GetFileName(box.Text ?? "") ?? "", (ff.FilterName, ff.Patterns))
                            : await Dialogs.OpenFileAsync(ff.Label, (ff.FilterName, ff.Patterns));
                        if (p != null) box.Text = p;
                    };
                    var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                    g.Children.Add(box);
                    Grid.SetColumn(browse, 1);
                    g.Children.Add(browse);
                    row = Labeled(ff.Label, g, ff.Help);
                    break;
                }
                case CheckField c:
                {
                    values[c.Key] = c.Initial;
                    var cb = new CheckBox { Content = new TextBlock { Text = c.Label, TextWrapping = TextWrapping.Wrap }, IsChecked = c.Initial, Margin = new Thickness(0, 4, 0, 0) };
                    cb.IsCheckedChanged += (_, _) => { values[c.Key] = cb.IsChecked == true; Changed(); };
                    row = c.Help == null ? cb : new StackPanel { Children = { cb, Hint(c.Help) } };
                    break;
                }
                case ChoiceField ch:
                {
                    var initial = ch.Initial ?? ch.Items.FirstOrDefault() ?? "";
                    values[ch.Key] = initial;
                    Control input;
                    if (ch.Editable)
                    {
                        var ac = new AutoCompleteBox { ItemsSource = ch.Items, Text = initial, FilterMode = AutoCompleteFilterMode.ContainsOrdinal, MinimumPrefixLength = 0 };
                        ac.TextChanged += (_, _) => { values[ch.Key] = ac.Text; Changed(); };
                        input = ac;
                    }
                    else
                    {
                        var cbx = new ComboBox { ItemsSource = ch.Items, SelectedItem = initial, HorizontalAlignment = HorizontalAlignment.Stretch };
                        cbx.SelectionChanged += (_, _) => { values[ch.Key] = cbx.SelectedItem as string; Changed(); };
                        input = cbx;
                    }
                    row = Labeled(ch.Label, input, ch.Help);
                    break;
                }
                case MultiCheckField m:
                {
                    var selected = new List<string>(m.Initial ?? Array.Empty<string>());
                    values[m.Key] = selected;
                    var grid = new UniformGrid { Columns = m.Columns };
                    foreach (var item in m.Items)
                    {
                        var cb = new CheckBox { Content = new TextBlock { Text = item }, IsChecked = selected.Contains(item) };
                        cb.IsCheckedChanged += (_, _) =>
                        {
                            if (cb.IsChecked == true) { if (!selected.Contains(item)) selected.Add(item); }
                            else selected.Remove(item);
                            Changed();
                        };
                        grid.Children.Add(cb);
                    }
                    row = Labeled(m.Label, new ScrollViewer { MaxHeight = 180, Content = grid }, m.Help);
                    break;
                }
                case InfoField info:
                    row = new Border
                    {
                        Background = info.Warning ? new SolidColorBrush(Color.FromArgb(34, 242, 107, 107)) : (IBrush?)Application.Current!.FindResource("Bg2"),
                        CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8), Margin = new Thickness(0, 6, 0, 2),
                        Child = info.Warning
                            ? new SelectableTextBlock { Text = info.Text, TextWrapping = TextWrapping.Wrap, Foreground = Icons.Brush("#F26B6B") }
                            : new SelectableTextBlock { Text = info.Text, TextWrapping = TextWrapping.Wrap },
                    };
                    break;
                default: continue;
            }
            visibility.Add((f, row));
            rows.Children.Add(row);
        }

        var ok = new Button { Content = form.ExecuteText, Classes = { form.Danger ? "danger" : "primary" } };
        var openEditor = new Button { Content = "Open in editor" };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Classes = { "dim" } };
        // footer: secondary action and status on the left, primary + cancel on the right (Windows order)
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        buttons.Children.Add(openEditor);
        status.Margin = new Thickness(12, 0);
        Grid.SetColumn(status, 1);
        buttons.Children.Add(status);
        var bp = Services.Dialogs.Buttons(ok, cancel);
        Grid.SetColumn(bp, 2);
        buttons.Children.Add(bp);

        var header = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(new TextBlock { Text = form.Title, Classes = { "h2" } });
        if (form.Subtitle != null) header.Children.Add(new TextBlock { Text = form.Subtitle, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap });

        // The fields take the flexible row and scroll when the window is short; the SQL keeps a fixed height (the
        // divider resizes it), so it is never squeezed below its border by tall forms.
        var layout = new Grid { RowDefinitions = new RowDefinitions($"Auto,*,Auto,{PreviewHeight.ToString(System.Globalization.CultureInfo.InvariantCulture)},Auto") };
        layout.RowDefinitions[1].MinHeight = 60;
        layout.RowDefinitions[3].MinHeight = 70;
        layout.Children.Add(header);
        var formScroll = new ScrollViewer { Content = rows, Margin = new Thickness(0, 0, 0, 4) };
        Grid.SetRow(formScroll, 1);
        layout.Children.Add(formScroll);
        var previewLabel = new TextBlock { Text = form.PreviewLabel, Classes = { "section" } };
        // a thin line above the label that can be dragged to give the SQL more or less room
        var divider = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Height = 6, VerticalAlignment = VerticalAlignment.Top };
        var labelRow = new Panel { Children = { previewLabel, divider } };
        Grid.SetRow(labelRow, 2);
        layout.Children.Add(labelRow);
        var previewFrame = new Border { BorderThickness = new Thickness(1), BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"), CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = preview };
        Grid.SetRow(previewFrame, 3);
        layout.Children.Add(previewFrame);
        error.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(error, 4);
        layout.Children.Add(error);

        var w = new Window
        {
            Title = form.Title, Width = form.Width, SizeToContent = SizeToContent.Height, MaxHeight = Dialogs.MaxDialogHeight(), MinHeight = 320, MinWidth = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = Services.Dialogs.Shell(layout, buttons, new Thickness(16, 12, 16, 10)),
        };
        // grow to fit the form once, then stay put: a validation message must not make the window jump
        w.Opened += (_, _) => Dispatcher.UIThread.Post(() => w.SizeToContent = SizeToContent.Manual, DispatcherPriority.Background);
        bool success = false;
        cancel.Click += (_, _) => w.Close();
        openEditor.Click += (_, _) => { form.Target.Profile.ToString(); MainHolder.Main?.OpenQuery(form.Target.Profile, form.Database ?? form.Target.Database, preview.Text); w.Close(); };
        ok.Click += async (_, _) =>
        {
            touched = true;
            Refresh();
            var problem = form.Validate?.Invoke(values);
            if (problem != null) { error.Text = problem; error.IsVisible = true; return; }
            ok.IsEnabled = false;
            status.Text = "Executing…";
            try
            {
                if (form.Execute != null)
                {
                    var problem2 = await form.Execute(values, preview.Text);
                    ok.IsEnabled = true;
                    status.Text = "";
                    if (problem2 != null) { error.Text = problem2; error.IsVisible = true; return; }
                    success = true;
                    w.Close();
                    if (form.AfterSuccess != null) await form.AfterSuccess(values);
                    return;
                }
                var target = form.Database ?? form.Target.Database;
                var script = preview.Text;
                var r = await Task.Run(() => DdlExecutor.ExecuteAsync(form.Target.Server, target, script));
                ok.IsEnabled = true;
                if (!r.Success)
                {
                    status.Text = "";
                    error.Text = r.Error + (r.FailedStatement != null ? "\n\nIn: " + (r.FailedStatement.Length > 300 ? r.FailedStatement[..300] + "…" : r.FailedStatement) : "");
                    error.IsVisible = true;
                    return;
                }
                success = true;
                w.Close();
                AppServices.History.Add(new DbMaster.Core.Storage.HistoryEntry { ConnectionId = form.Target.Profile.Id, ConnectionName = form.Target.Profile.Name, Database = form.Database ?? form.Target.Database, Sql = RedactSecrets(form, values, preview.Text) });
                Dialogs.Notify(form.Title + ": done", NotifyLevel.Success);
                if (form.AfterSuccess != null) await form.AfterSuccess(values);
            }
            catch (Exception ex)
            {
                // connection lost, file system errors, etc.: show in the dialog instead of leaving it stuck on "Executing…"
                ok.IsEnabled = true;
                status.Text = "";
                if (success) { Program.Log(ex); Dialogs.Notify(ex.Message, NotifyLevel.Error); return; }
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        };
        Refresh();
        await Dialogs.ShowAsync<object>(w);
        return success;
    }

    /// <summary>The SQL as kept in the history: values typed into password fields are replaced so secrets never reach disk.</summary>
    internal static string RedactSecrets(DdlForm form, FormValues values, string sql)
    {
        foreach (var f in form.Fields.OfType<TextField>().Where(f => f.Password))
        {
            var secret = values.N(f.Key);
            if (secret == null) continue;
            sql = sql.Replace(DbMaster.Core.Sql.Ident.Literal(secret), "'********'", StringComparison.Ordinal);
            sql = sql.Replace(secret, "********", StringComparison.Ordinal);
        }
        return sql;
    }

    /// <summary>Tests: build with initial values and execute directly.</summary>
    private static async Task<bool> RunHeadlessAsync(DdlForm form)
    {
        var values = new FormValues();
        foreach (var f in form.Fields)
            switch (f)
            {
                case TextField t: values[t.Key] = t.Initial; break;
                case FileField ff: values[ff.Key] = ff.Initial; break;
                case CheckField c: values[c.Key] = c.Initial; break;
                case ChoiceField ch: values[ch.Key] = ch.Initial ?? ch.Items.FirstOrDefault(); break;
                case MultiCheckField m: values[m.Key] = new List<string>(m.Initial ?? Array.Empty<string>()); break;
            }
        HeadlessValues?.Invoke(form, values);
        if (form.Validate?.Invoke(values) is { } problem) throw new InvalidOperationException(problem);
        var sql = form.BuildSql(values);
        LastHeadlessSql = sql;
        if (form.Execute != null)
        {
            var problem2 = await form.Execute(values, sql);
            if (problem2 != null) throw new InvalidOperationException(problem2);
            if (form.AfterSuccess != null) await form.AfterSuccess(values);
            return true;
        }
        var r = await DdlExecutor.ExecuteAsync(form.Target.Server, form.Database ?? form.Target.Database, sql);
        if (!r.Success) throw new InvalidOperationException(r.Error + "\n" + sql);
        if (form.AfterSuccess != null) await form.AfterSuccess(values);
        return true;
    }

    public static Action<DdlForm, FormValues>? HeadlessValues { get; set; }
    public static string? LastHeadlessSql { get; private set; }

    /// <summary>Initial height of the SQL box at the bottom of every form.</summary>
    internal const double PreviewHeight = 150;

    private static Control Labeled(string label, Control input, string? help)
    {
        var p = new StackPanel { Spacing = 2, Margin = new Thickness(0, 2, 0, 0) };
        p.Children.Add(new TextBlock { Text = label, Classes = { "dim" }, FontSize = 12 });
        p.Children.Add(input);
        if (help != null) p.Children.Add(Hint(help));
        return p;
    }

    private static TextBlock Hint(string text) => new() { Text = text, Classes = { "faint" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
}

/// <summary>Lets static helpers reach the main view model.</summary>
public static class MainHolder
{
    public static ViewModels.MainViewModel? Main { get; set; }
}
