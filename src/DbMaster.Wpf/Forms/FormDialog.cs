using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DbMaster.Core.Ddl;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Forms;

public static class FormDialog
{
    /// <summary>Shows the form; returns true when the generated SQL was executed successfully.</summary>
    public static async Task<bool> ShowAsync(DdlForm form)
    {
        if (Dialogs.TestConfirmHandler != null) return await RunHeadlessAsync(form);
        var values = new FormValues();
        var preview = new SqlEditor { IsReadOnly = !form.PreviewEditable };
        var error = UiKit.SelectableText("", mono: true).Dyn(Control.ForegroundProperty, "Danger");
        error.FontSize = 12.5;
        error.MaxHeight = 180; // room for a "still connected" session list; scrolls beyond that
        error.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        error.Visibility = Visibility.Collapsed;
        var rows = new Stack { Spacing = 4, Margin = new Thickness(0, 0, 12, 0) };
        var visibility = new List<(FormField f, FrameworkElement c)>();
        bool userEditedSql = false;
        bool touched = false; // validation messages wait until the user changes something or presses OK
        string lastGenerated = "";
        Window? win = null;
        TextBlock? status = null;
        Grid? layoutGrid = null;
        ScrollViewer? fieldsScroll = null;
        double roomMadeForError = 0; // height already added (window growth / smaller SQL box) so the error does not cover the fields

        void ShowError(string? text)
        {
            var changed = error.Text != (text ?? "") || error.Visibility != UiKit.Vis(text != null);
            error.Text = text ?? "";
            error.Visibility = UiKit.Vis(text != null);
            if (text != null && changed && win is { IsLoaded: true }) UiThread.Post(MakeRoomForError, DispatcherPriority.Loaded);
        }

        // The window stops sizing to its content once shown, so an error appearing below the SQL takes its height from the
        // fields (scrolling the confirm box out of view) or, in short forms, is pushed past the bottom edge and never seen.
        // Grow the window by what the error needs; if it cannot grow, shrink the SQL box instead of the fields.
        void MakeRoomForError()
        {
            if (win == null || layoutGrid == null || fieldsScroll == null || error.Visibility != Visibility.Visible) return;
            win.UpdateLayout();
            var errorHeight = error.ActualHeight + error.Margin.Top;
            var errorBottom = error.TranslatePoint(new Point(0, error.ActualHeight), layoutGrid).Y;
            var cutOff = Math.Max(0, errorBottom - layoutGrid.ActualHeight);                       // error below the visible area
            var fieldsHidden = Math.Max(0, fieldsScroll.ExtentHeight - fieldsScroll.ViewportHeight); // fields scrolled away
            var need = Math.Min(Math.Max(0, errorHeight - roomMadeForError), fieldsHidden) + cutOff;
            if (need > 1)
            {
                var work = SystemParameters.WorkArea;
                var grow = Math.Max(0, Math.Min(need, Math.Min(win.MaxHeight, work.Height) - win.ActualHeight));
                if (grow > 0)
                {
                    win.Height = win.ActualHeight + grow;
                    if (win.Top + win.Height > work.Bottom) win.Top = Math.Max(work.Top, work.Bottom - win.Height);
                    roomMadeForError += grow;
                    need -= grow;
                }
                if (need > 1)
                {
                    var sqlRow = layoutGrid.RowDefinitions[3];
                    var current = sqlRow.ActualHeight;
                    var smaller = Math.Max(sqlRow.MinHeight, current - need);
                    if (smaller < current)
                    {
                        sqlRow.Height = new GridLength(smaller);
                        roomMadeForError += current - smaller;
                    }
                }
                win.UpdateLayout();
            }
            // keep the field being typed into on screen (the confirm box is usually the last one)
            if (Keyboard.FocusedElement is FrameworkElement focused && rows.IsAncestorOf(focused)) focused.BringIntoView();
        }

        void SetStatus(string text, bool failed = false)
        {
            status!.Text = text;
            if (failed) status.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            else status.ClearValue(TextBlock.ForegroundProperty);
        }

        void Refresh()
        {
            foreach (var (f, c) in visibility) c.Visibility = UiKit.Vis(f.VisibleWhen?.Invoke(values) ?? true);
            string sql;
            try { sql = form.BuildSql(values); }
            catch (Exception ex) { sql = "-- " + ex.Message; }
            if (!userEditedSql || preview.Text == lastGenerated) { preview.Text = sql; userEditedSql = false; }
            lastGenerated = sql;
            ShowError(touched ? form.Validate?.Invoke(values) : null);
        }

        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        debounce.Tick += (_, _) => { debounce.Stop(); Refresh(); };
        void Changed()
        {
            touched = true;
            if (status is { } st && st.Text.StartsWith("Failed", StringComparison.Ordinal)) SetStatus(""); // the next OK tries again
            debounce.Stop();
            debounce.Start();
        }
        preview.TextChanged += (_, _) => { if (preview.Text != lastGenerated) userEditedSql = true; };

        foreach (var f in form.Fields)
        {
            FrameworkElement row;
            switch (f)
            {
                case TextField t:
                {
                    values[t.Key] = t.Initial;
                    FrameworkElement input;
                    if (t.Password)
                    {
                        var pb = new PasswordBox { Password = t.Initial };
                        pb.PasswordChanged += (_, _) => { values[t.Key] = pb.Password; Changed(); };
                        input = pb;
                    }
                    else
                    {
                        var box = new TextBox
                        {
                            Text = t.Initial, AcceptsReturn = t.Multiline,
                            TextWrapping = t.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = t.Multiline ? 90 : 0, MaxHeight = t.Multiline ? 220 : double.PositiveInfinity,
                            VerticalScrollBarVisibility = t.Multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                            VerticalContentAlignment = t.Multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
                        };
                        if (t.Placeholder != null) box.Hint(t.Placeholder);
                        if (t.Mono) box.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
                        box.TextChanged += (_, _) => { values[t.Key] = box.Text; Changed(); };
                        input = box;
                    }
                    row = Labeled(t.Label + (t.Required ? " *" : ""), input, t.Help);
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
                    var g = new Grid().Cols("*,Auto");
                    g.Children.Add(box);
                    g.Children.Add(browse.At(0, 1));
                    row = Labeled(ff.Label, g, ff.Help);
                    break;
                }
                case CheckField c:
                {
                    values[c.Key] = c.Initial;
                    var cb = new CheckBox { Content = new TextBlock { Text = c.Label, TextWrapping = TextWrapping.Wrap }, IsChecked = c.Initial, Margin = new Thickness(0, 4, 0, 0) };
                    cb.OnToggled(on => { values[c.Key] = on; Changed(); });
                    if (c.Help == null) row = cb;
                    else
                    {
                        var sp = new StackPanel();
                        sp.Children.Add(cb);
                        sp.Children.Add(Hint(c.Help));
                        row = sp;
                    }
                    break;
                }
                case ChoiceField ch:
                {
                    var initial = ch.Initial ?? ch.Items.FirstOrDefault() ?? "";
                    values[ch.Key] = initial;
                    ComboBox input;
                    if (ch.Editable)
                    {
                        // typed values are allowed: the list is only a suggestion (no prefix auto-completion hijacking the text)
                        var ac = new ComboBox { ItemsSource = ch.Items, IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true, Text = initial, HorizontalAlignment = HorizontalAlignment.Stretch };
                        ac.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
                        {
                            if (Equals(values[ch.Key], ac.Text)) return;
                            values[ch.Key] = ac.Text;
                            Changed();
                        }));
                        ac.SelectionChanged += (_, _) =>
                        {
                            if (ac.SelectedItem is not string s || Equals(values[ch.Key], s)) return;
                            values[ch.Key] = s;
                            Changed();
                        };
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
                    var grid = new UniformGrid { Columns = Math.Max(1, m.Columns) };
                    foreach (var item in m.Items)
                    {
                        var cb = new CheckBox { Content = new TextBlock { Text = item, TextTrimming = TextTrimming.CharacterEllipsis }, IsChecked = selected.Contains(item), Margin = new Thickness(0, 1, 6, 1) };
                        cb.OnToggled(on =>
                        {
                            if (on) { if (!selected.Contains(item)) selected.Add(item); }
                            else selected.Remove(item);
                            Changed();
                        });
                        grid.Children.Add(cb);
                    }
                    row = Labeled(m.Label, new ScrollViewer { MaxHeight = 180, Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, m.Help);
                    break;
                }
                case InfoField info:
                {
                    var text = UiKit.SelectableText(info.Text);
                    var border = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 2), Child = text };
                    if (info.Warning)
                    {
                        var warnBg = new SolidColorBrush(Color.FromArgb(34, 242, 107, 107));
                        warnBg.Freeze();
                        border.Background = warnBg;
                        text.SetResourceReference(Control.ForegroundProperty, "Danger");
                    }
                    else border.SetResourceReference(Border.BackgroundProperty, "Bg2");
                    row = border;
                    break;
                }
                default: continue;
            }
            visibility.Add((f, row));
            rows.Children.Add(row);
        }

        var ok = Dialogs.Button(form.ExecuteText, form.Danger ? "DangerButton" : "PrimaryButton");
        var openEditor = Dialogs.Button("Open in editor");
        var cancel = Dialogs.Button("Cancel", isCancel: true);
        status = UiKit.Text("", "Dim");
        status.TextWrapping = TextWrapping.Wrap;
        // footer: secondary action and status on the left, primary + cancel on the right (Windows order)
        var buttons = new Grid().Cols("Auto,*,Auto");
        buttons.Children.Add(openEditor);
        status.Margin = new Thickness(12, 0, 12, 0);
        buttons.Children.Add(status.At(0, 1));
        buttons.Children.Add(Dialogs.Buttons(ok, cancel).At(0, 2));

        var header = new Stack { Spacing = 2, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(UiKit.Text(form.Title, "H2"));
        if (form.Subtitle != null) header.Children.Add(UiKit.Text(form.Subtitle, "Dim", wrap: true));

        // The fields take the flexible row and scroll when the window is short; the SQL keeps a fixed height (the
        // divider resizes it), so it is never squeezed below its border by tall forms.
        var layout = new Grid().Rows($"Auto,*,Auto,{PreviewHeight.ToString(System.Globalization.CultureInfo.InvariantCulture)},Auto");
        layout.RowDefinitions[1].MinHeight = 60;
        layout.RowDefinitions[3].MinHeight = 70;
        layout.Children.Add(header);
        var formScroll = new ScrollViewer
        {
            Content = rows, Margin = new Thickness(0, 0, 0, 4),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        layout.Children.Add(formScroll.At(1));
        layoutGrid = layout;
        fieldsScroll = formScroll;
        // the label sits below a thin line (the splitter) that can be dragged to give the SQL more or less room;
        // the splitter must be a direct child of the layout grid to resize its rows
        layout.Children.Add(UiKit.Text(form.PreviewLabel, "Section").At(2));
        var divider = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Height = 6, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        layout.Children.Add(divider.At(2));
        var previewFrame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = preview };
        previewFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        layout.Children.Add(previewFrame.At(3));
        error.Margin = new Thickness(0, 6, 0, 0);
        layout.Children.Add(error.At(4));

        var w = Dialogs.NewWindow(form.Title, form.Width, sizeToContent: true, resizable: true);
        win = w;
        w.MaxHeight = Dialogs.MaxDialogHeight();
        w.MinHeight = 320;
        w.MinWidth = 480;
        w.Content = Dialogs.Shell(layout, buttons, new Thickness(16, 12, 16, 10));
        // grow to fit the form once, then stay put: a validation message must not make the window jump
        w.ContentRendered += (_, _) => UiThread.Post(() => w.SizeToContent = SizeToContent.Manual, DispatcherPriority.Background);
        w.Closed += (_, _) => debounce.Stop();
        bool success = false;
        cancel.Click += (_, _) => w.Close();
        openEditor.Click += (_, _) => { MainHolder.Main?.OpenQuery(form.Target.Profile, form.Database ?? form.Target.Database, preview.Text); w.Close(); };
        ok.Click += async (_, _) =>
        {
            debounce.Stop();
            touched = true;
            Refresh();
            var problem = form.Validate?.Invoke(values);
            if (problem != null) { SetStatus(""); ShowError(problem); return; }
            ok.IsEnabled = false;
            ShowError(null);
            SetStatus("Executing…");
            try
            {
                if (form.Execute != null)
                {
                    var problem2 = await form.Execute(values, preview.Text);
                    ok.IsEnabled = true;
                    if (problem2 != null) { Failed(problem2); return; }
                    SetStatus("");
                    success = true;
                    w.Close();
                    if (form.AfterSuccess != null) await form.AfterSuccess(values);
                    return;
                }
                var target = form.Database ?? form.Target.Database;
                var script = preview.Text;
                if (DbMaster.Core.Sql.SqlSplitter.Split(script).Count == 0)
                {
                    ok.IsEnabled = true;
                    Failed("Nothing to execute: the SQL box is empty or only has comments.");
                    return;
                }
                var r = await Task.Run(() => DdlExecutor.ExecuteAsync(form.Target.Server, target, script));
                ok.IsEnabled = true;
                if (!r.Success)
                {
                    Failed(r.Error + (r.FailedStatement != null ? "\n\nIn: " + (r.FailedStatement.Length > 300 ? r.FailedStatement[..300] + "…" : r.FailedStatement) : ""));
                    return;
                }
                SetStatus("");
                success = true;
                w.Close();
                AppServices.History.Add(new DbMaster.Core.Storage.HistoryEntry { ConnectionId = form.Target.Profile.Id, ConnectionName = form.Target.Profile.Name, Database = form.Database ?? form.Target.Database, Sql = RedactSecrets(form, values, script) });
                // "… does not exist, skipping" means nothing changed: say so instead of "done"
                var skipped = r.Notices.Where(n => n.Contains("skipping", StringComparison.OrdinalIgnoreCase)).ToList();
                if (skipped.Count > 0) Dialogs.Notify(form.Title + ": nothing changed. " + string.Join(" ", skipped.Select(n => n.Split('\n')[0])), NotifyLevel.Warning);
                else Dialogs.Notify(form.Title + ": done", NotifyLevel.Success);
                if (form.AfterSuccess != null) await form.AfterSuccess(values);
            }
            catch (Exception ex)
            {
                // connection lost, file system errors, etc.: show in the dialog instead of leaving it stuck on "Executing…"
                ok.IsEnabled = true;
                if (success) { SetStatus(""); App.Log(ex); Dialogs.Notify(ex.Message, NotifyLevel.Error); return; }
                Failed(ex.Message);
            }
        };
        // the server refused (or nothing ran): keep the dialog open, say so in the footer and show the reason
        void Failed(string reason)
        {
            SetStatus("Failed. The reason is shown below.", failed: true);
            ShowError(reason);
        }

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

    private static FrameworkElement Labeled(string label, FrameworkElement input, string? help)
    {
        var p = new Stack { Spacing = 2, Margin = new Thickness(0, 2, 0, 0) };
        p.Children.Add(UiKit.Text(label, "Dim", 12));
        p.Children.Add(input);
        if (help != null) p.Children.Add(Hint(help));
        return p;
    }

    private static TextBlock Hint(string text) => UiKit.Text(text, "Faint", 11.5, wrap: true);
}
