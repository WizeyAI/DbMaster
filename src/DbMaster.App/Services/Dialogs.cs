using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DbMaster.App.Controls;

namespace DbMaster.App.Services;

public enum NotifyLevel { Info, Success, Warning, Error }

/// <summary>Modal dialogs and notifications. All methods are safe to call from any thread.</summary>
public static class Dialogs
{
    /// <summary>Tests replace this to answer prompts automatically.</summary>
    public static Func<string, string, Task<string?>>? TestPromptHandler { get; set; }
    public static Func<string, string, Task<bool>>? TestConfirmHandler { get; set; }

    public static event Action<string, NotifyLevel>? Notified;

    public static void Notify(string message, NotifyLevel level = NotifyLevel.Info) =>
        Dispatcher.UIThread.Post(() => Notified?.Invoke(message, level));

    public static Window? Owner =>
        CurrentOwnerOverride ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public static Window? CurrentOwnerOverride { get; set; }

    private static Task<T> OnUi<T>(Func<Task<T>> f) => Dispatcher.UIThread.CheckAccess() ? f() : Dispatcher.UIThread.InvokeAsync(f);

    /// <summary>Test hook: called for every dialog shown (headless tests use it to record and dismiss strays).</summary>
    public static Action<Window>? DialogOpened { get; set; }

    public static async Task<T?> ShowAsync<T>(Window dialog)
    {
        return await OnUi(async () =>
        {
            DialogOpened?.Invoke(dialog);
            var owner = Owner;
            if (owner != null && owner.IsVisible) return await dialog.ShowDialog<T?>(owner);
            var tcs = new TaskCompletionSource<T?>();
            dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Tag is T t ? t : default);
            dialog.Show();
            return await tcs.Task;
        });
    }

    private static Window Frame(string title, Control body, Control buttons, double width = 440)
    {
        var w = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = Shell(body, buttons),
        };
        w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(); };
        return w;
    }

    /// <summary>
    /// Windows 11 dialog layout: the content on the layer colour, the buttons in a footer band below it
    /// (the ContentDialog look). Used by every dialog window in the app.
    /// </summary>
    public static Control Shell(Control body, Control footer, Thickness? bodyPadding = null)
    {
        var g = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var top = new Border { Background = (IBrush?)Application.Current!.FindResource("Bg1"), Padding = bodyPadding ?? new Thickness(16, 14, 16, 12), Child = body };
        var bottom = new Border
        {
            Background = (IBrush?)Application.Current!.FindResource("Bg0"),
            BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(16, 10),
            Child = footer,
        };
        Grid.SetRow(bottom, 1);
        g.Children.Add(top);
        g.Children.Add(bottom);
        return g;
    }

    /// <summary>Tallest a dialog may grow when it sizes to its content: most of the owner's screen.</summary>
    public static double MaxDialogHeight()
    {
        var owner = Owner;
        var screen = owner?.Screens.ScreenFromWindow(owner) ?? owner?.Screens.Primary;
        if (screen == null) return 760;
        return Math.Max(400, screen.WorkingArea.Height / screen.Scaling * 0.9);
    }

    /// <summary>Footer buttons: equal widths, primary last (right), as in Windows 11 dialogs.</summary>
    public static Control Buttons(params Button[] buttons)
    {
        var p = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var b in buttons)
        {
            b.MinWidth = 88;
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Margin = new Thickness(8, 0, 0, 0);
            p.Children.Add(b);
        }
        return p;
    }

    public static Task<bool> ConfirmAsync(string title, string message, string okText = "OK", bool danger = false, string? detail = null)
    {
        if (TestConfirmHandler != null) return TestConfirmHandler(title, message);
        return OnUi(async () =>
        {
            var ok = new Button { Content = okText, IsDefault = true, Classes = { danger ? "danger" : "primary" } };
            var cancel = new Button { Content = "Cancel", IsCancel = true };
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
            body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(detail))
                body.Children.Add(new Border
                {
                    Classes = { "card" }, Padding = new Thickness(10), MaxHeight = 260,
                    Child = new ScrollViewer { Content = new SelectableTextBlock { Text = detail, Classes = { "mono" }, FontSize = 12, TextWrapping = TextWrapping.Wrap } },
                });
            var w = Frame(title, body, Buttons(ok, cancel), detail != null ? 560 : 440);
            ok.Click += (_, _) => { w.Tag = true; w.Close(true); };
            cancel.Click += (_, _) => w.Close(false);
            return await ShowAsync<bool>(w);
        });
    }

    public static Task InfoAsync(string title, string message) => MessageAsync(title, message, null, false);
    public static Task ErrorAsync(string title, string message, string? detail = null) => MessageAsync(title, message, detail, true);

    private static Task MessageAsync(string title, string message, string? detail, bool error)
    {
        if (TestConfirmHandler != null) return Task.CompletedTask;
        return OnUi(async () =>
        {
            var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, Classes = { "primary" } };
            var body = new StackPanel { Spacing = 6 };
            var head = new TextBlock { Text = title, Classes = { "h2" } };
            if (error && Application.Current!.FindResource("Danger") is IBrush danger) head.Foreground = danger;
            body.Children.Add(head);
            body.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(detail))
                body.Children.Add(new SelectableTextBlock { Text = detail, Classes = { "mono", "dim" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var w = Frame(title, body, Buttons(ok));
            ok.Click += (_, _) => w.Close();
            await ShowAsync<object>(w);
            return true;
        });
    }

    public static Task<string?> PromptAsync(string title, string label, string initial = "", bool isPassword = false, bool multiline = false)
    {
        if (TestPromptHandler != null) return TestPromptHandler(title, label);
        return OnUi(async () =>
        {
            var box = new TextBox
            {
                Text = initial,
                PasswordChar = isPassword ? '•' : default,
                AcceptsReturn = multiline,
                MinHeight = multiline ? 120 : 0,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            };
            var ok = new Button { Content = "OK", IsDefault = !multiline, Classes = { "primary" } };
            var cancel = new Button { Content = "Cancel", IsCancel = true };
            var body = new StackPanel { Spacing = 6 };
            body.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
            body.Children.Add(new TextBlock { Text = label, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(box);
            var w = Frame(title, body, Buttons(ok, cancel));
            ok.Click += (_, _) => { w.Tag = box.Text ?? ""; w.Close(box.Text ?? ""); };
            cancel.Click += (_, _) => w.Close(null);
            w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
            return await ShowAsync<string>(w);
        });
    }

    /// <summary>Shows SQL that is about to run. Returns the (possibly edited) SQL, or null when cancelled.</summary>
    public static Task<string?> SqlPreviewAsync(string title, string sql, string applyText = "Execute", bool danger = false, string? note = null)
    {
        if (TestConfirmHandler != null) return TestConfirmHandler(title, sql).ContinueWith(t => t.Result ? sql : null);
        return OnUi(async () =>
        {
            var editor = new SqlEditor { Text = sql, MinHeight = 160, MaxHeight = 520 };
            var ok = new Button { Content = applyText, Classes = { danger ? "danger" : "primary" } };
            var copy = new Button { Content = "Copy" };
            var cancel = new Button { Content = "Cancel", IsCancel = true };
            var body = new DockPanel();
            var head = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new TextBlock { Text = title, Classes = { "h2" } });
            if (note != null) head.Children.Add(new TextBlock { Text = note, Classes = { "dim" }, TextWrapping = TextWrapping.Wrap });
            DockPanel.SetDock(head, Dock.Top);
            var buttons = Buttons(ok, copy, cancel);
            body.Children.Add(head);
            body.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"), CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = editor });
            var w = new Window
            {
                Title = title, Width = 760, Height = 520, MinWidth = 480, MinHeight = 300,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
                Content = Shell(body, buttons),
            };
            w.KeyDown += (_, e) => { if (e.Key == Key.Escape) w.Close(null); if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { w.Tag = editor.Text; w.Close(editor.Text); } };
            // the editor handles Ctrl+Enter itself (tunnelling), so the window never sees it: treat "run" as OK
            editor.RunStatementRequested += (_, _) => { w.Tag = editor.Text; w.Close(editor.Text); };
            editor.RunAllRequested += (_, _) => { w.Tag = editor.Text; w.Close(editor.Text); };
            ok.Click += (_, _) => { w.Tag = editor.Text; w.Close(editor.Text); };
            cancel.Click += (_, _) => w.Close(null);
            copy.Click += async (_, _) => { if (w.Clipboard != null) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(w.Clipboard, editor.Text); };
            return await ShowAsync<string>(w);
        });
    }

    public static async Task<string?> OpenFileAsync(string title, params (string name, string[] patterns)[] filters)
    {
        var top = Owner;
        if (top == null) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = filters.Select(f => new FilePickerFileType(f.name) { Patterns = f.patterns }).Append(FilePickerFileTypes.All).ToList(),
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> SaveFileAsync(string title, string suggestedName, params (string name, string[] patterns)[] filters)
    {
        var top = Owner;
        if (top == null) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = filters.Select(f => new FilePickerFileType(f.name) { Patterns = f.patterns }).ToList(),
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    public static async Task<string?> PickFolderAsync(string title)
    {
        var top = Owner;
        if (top == null) return null;
        var r = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return r.Count > 0 ? r[0].TryGetLocalPath() : null;
    }

    public static async Task CopyTextAsync(string text)
    {
        var cb = Owner?.Clipboard;
        if (cb != null) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, text);
    }
}
