using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DbMaster.Wpf.Controls;

namespace DbMaster.Wpf.Services;

public enum NotifyLevel { Info, Success, Warning, Error }

/// <summary>Modal dialogs and notifications. All methods are safe to call from any thread.</summary>
public static class Dialogs
{
    /// <summary>Tests replace this to answer prompts automatically.</summary>
    public static Func<string, string, Task<string?>>? TestPromptHandler { get; set; }
    public static Func<string, string, Task<bool>>? TestConfirmHandler { get; set; }

    public static event Action<string, NotifyLevel>? Notified;

    public static void Notify(string message, NotifyLevel level = NotifyLevel.Info) =>
        UiThread.Post(() => Notified?.Invoke(message, level));

    public static Window? Owner =>
        CurrentOwnerOverride ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    public static Window? CurrentOwnerOverride { get; set; }

    private static Task<T> OnUi<T>(Func<Task<T>> f) => UiThread.CheckAccess() ? f() : UiThread.InvokeAsync(f);

    /// <summary>Hook called for every dialog shown.</summary>
    public static Action<Window>? DialogOpened { get; set; }

    /// <summary>Shows a window modally over the active window; the result is what the dialog put in its Tag.</summary>
    public static Task<T?> ShowAsync<T>(Window dialog)
    {
        return OnUi(() =>
        {
            DialogOpened?.Invoke(dialog);
            var owner = Owner;
            if (owner != null && owner != dialog && owner.IsVisible)
            {
                dialog.Owner = owner;
                dialog.ShowDialog();
                return Task.FromResult(dialog.Tag is T t ? t : default);
            }
            var tcs = new TaskCompletionSource<T?>();
            dialog.Closed += (_, _) => tcs.TrySetResult(dialog.Tag is T t ? t : default);
            dialog.Show();
            return tcs.Task;
        });
    }

    /// <summary>A dialog window with the app's look; Escape closes it.</summary>
    public static Window NewWindow(string title, double width, bool sizeToContent = true, bool resizable = false)
    {
        var w = UiKit.PrepareWindow(new Window
        {
            Title = title, Width = width, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = sizeToContent ? SizeToContent.Height : SizeToContent.Manual,
            ResizeMode = resizable ? ResizeMode.CanResizeWithGrip : ResizeMode.NoResize,
        });
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
        return w;
    }

    private static Window Frame(string title, UIElement body, UIElement buttons, double width = 440)
    {
        var w = NewWindow(title, width);
        w.Content = Shell(body, buttons);
        return w;
    }

    /// <summary>
    /// Windows 11 dialog layout: the content on the layer colour, the buttons in a footer band below it.
    /// Used by every dialog window in the app.
    /// </summary>
    public static Grid Shell(UIElement body, UIElement footer, Thickness? bodyPadding = null)
    {
        var g = new Grid().Rows("*,Auto");
        var top = new Border { Padding = bodyPadding ?? new Thickness(16, 14, 16, 12), Child = body };
        top.SetResourceReference(Border.BackgroundProperty, "Bg1");
        var bottom = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10, 16, 10), Child = footer };
        bottom.SetResourceReference(Border.BackgroundProperty, "Bg0");
        bottom.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        g.Children.Add(top);
        g.Children.Add(bottom.At(1));
        return g;
    }

    /// <summary>Footer buttons: equal widths, right-aligned, as in Windows dialogs.</summary>
    public static UIElement Buttons(params Button[] buttons)
    {
        var p = new UniformGrid { Rows = 1, HorizontalAlignment = HorizontalAlignment.Right };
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

    public static Button Button(string text, string? style = null, bool isDefault = false, bool isCancel = false)
    {
        var b = new Button { Content = text, IsDefault = isDefault, IsCancel = isCancel };
        if (style != null) b.Styled(style);
        return b;
    }

    /// <summary>Tallest a dialog may grow when it sizes to its content: most of the screen.</summary>
    public static double MaxDialogHeight() => Math.Max(400, SystemParameters.WorkArea.Height * 0.9);

    public static Task<bool> ConfirmAsync(string title, string message, string okText = "OK", bool danger = false, string? detail = null)
    {
        if (TestConfirmHandler != null) return TestConfirmHandler(title, message);
        return OnUi(async () =>
        {
            var ok = Button(okText, danger ? "DangerButton" : "PrimaryButton", isDefault: true);
            var cancel = Button("Cancel", isCancel: true);
            var body = new Stack { Spacing = 6 };
            body.Children.Add(UiKit.Text(title, "H2"));
            body.Children.Add(UiKit.Text(message, wrap: true));
            if (!string.IsNullOrEmpty(detail))
                body.Children.Add(new Border
                {
                    Padding = new Thickness(8), MaxHeight = 260,
                    Child = new ScrollViewer { Content = UiKit.SelectableText(detail, mono: true), VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                }.Styled("Card"));
            var w = Frame(title, body, Buttons(ok, cancel), detail != null ? 560 : 440);
            ok.Click += (_, _) => { w.Tag = true; w.Close(); };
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
            var ok = Button("OK", "PrimaryButton", isDefault: true, isCancel: true);
            var body = new Stack { Spacing = 6 };
            var head = UiKit.Text(title, "H2");
            if (error) head.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            body.Children.Add(head);
            body.Children.Add(UiKit.SelectableText(message));
            if (!string.IsNullOrEmpty(detail))
            {
                var d = UiKit.SelectableText(detail, mono: true);
                d.FontSize = 12;
                d.SetResourceReference(Control.ForegroundProperty, "TextDim");
                body.Children.Add(new ScrollViewer { Content = d, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            }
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
            Control input;
            Func<string> read;
            if (isPassword)
            {
                var pb = new PasswordBox { Password = initial };
                input = pb;
                read = () => pb.Password;
            }
            else
            {
                var tb = new TextBox
                {
                    Text = initial, AcceptsReturn = multiline, MinHeight = multiline ? 120 : 0,
                    TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                };
                input = tb;
                read = () => tb.Text ?? "";
            }
            var ok = Button("OK", "PrimaryButton", isDefault: !multiline);
            var cancel = Button("Cancel", isCancel: true);
            var body = new Stack { Spacing = 6 };
            body.Children.Add(UiKit.Text(title, "H2"));
            body.Children.Add(UiKit.Text(label, "Dim", wrap: true));
            body.Children.Add(input);
            var w = Frame(title, body, Buttons(ok, cancel));
            ok.Click += (_, _) => { w.Tag = read(); w.Close(); };
            w.Loaded += (_, _) =>
            {
                input.Focus();
                if (input is TextBox t) t.SelectAll();
                else if (input is PasswordBox p) p.SelectAll();
            };
            return await ShowAsync<string>(w);
        });
    }

    /// <summary>Shows SQL that is about to run. Returns the (possibly edited) SQL, or null when cancelled.</summary>
    public static Task<string?> SqlPreviewAsync(string title, string sql, string applyText = "Execute", bool danger = false, string? note = null)
    {
        if (TestConfirmHandler != null) return TestConfirmHandler(title, sql).ContinueWith(t => t.Result ? sql : null);
        return OnUi(async () =>
        {
            var editor = new SqlEditor { Text = sql };
            var ok = Button(applyText, danger ? "DangerButton" : "PrimaryButton");
            var copy = Button("Copy");
            var cancel = Button("Cancel", isCancel: true);
            var body = new DockPanel();
            var head = new Stack { Spacing = 4, Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(UiKit.Text(title, "H2"));
            if (note != null) head.Children.Add(UiKit.Text(note, "Dim", wrap: true));
            body.Children.Add(head.Docked(Dock.Top));
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = editor };
            frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            body.Children.Add(frame);
            var w = NewWindow(title, 760, sizeToContent: false, resizable: true);
            w.Height = 520;
            w.MinWidth = 480;
            w.MinHeight = 300;
            w.Content = Shell(body, Buttons(ok, copy, cancel));
            void Accept() { w.Tag = editor.Text; w.Close(); }
            // the editor handles Ctrl+Enter itself: treat "run" as OK
            editor.RunStatementRequested += (_, _) => Accept();
            editor.RunAllRequested += (_, _) => Accept();
            ok.Click += (_, _) => Accept();
            copy.Click += async (_, _) => await CopyTextAsync(editor.Text);
            return await ShowAsync<string>(w);
        });
    }

    private static string Filter((string name, string[] patterns)[] filters, bool all = true)
    {
        var parts = filters.Select(f => $"{f.name} ({string.Join(", ", f.patterns)})|{string.Join(";", f.patterns)}").ToList();
        if (all) parts.Add("All files (*.*)|*.*");
        return string.Join("|", parts);
    }

    public static Task<string?> OpenFileAsync(string title, params (string name, string[] patterns)[] filters)
    {
        var d = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = Filter(filters), Multiselect = false };
        return Task.FromResult(d.ShowDialog(Owner) == true ? d.FileName : null);
    }

    public static Task<string?> SaveFileAsync(string title, string suggestedName, params (string name, string[] patterns)[] filters)
    {
        var d = new Microsoft.Win32.SaveFileDialog { Title = title, FileName = suggestedName, Filter = Filter(filters, all: filters.Length == 0), OverwritePrompt = true };
        return Task.FromResult(d.ShowDialog(Owner) == true ? d.FileName : null);
    }

    public static Task<string?> PickFolderAsync(string title)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        return Task.FromResult(d.ShowDialog(Owner) == true ? d.FolderName : null);
    }

    /// <summary>Puts text on the clipboard (retries briefly: another program may hold the clipboard open).</summary>
    public static async Task CopyTextAsync(string text)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                await UiThread.InvokeAsync(() => Clipboard.SetDataObject(text ?? "", true));
                return;
            }
            catch (System.Runtime.InteropServices.COMException) { await Task.Delay(50); }
        }
        Notify("The clipboard is in use by another program; try again.", NotifyLevel.Warning);
    }

    public static Task<string?> GetClipboardTextAsync() =>
        UiThread.InvokeAsync(() => Task.FromResult<string?>(Clipboard.ContainsText() ? Clipboard.GetText() : null));
}
