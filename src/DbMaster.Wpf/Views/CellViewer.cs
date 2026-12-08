using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Views;

/// <summary>Full-size value viewer: text, pretty JSON, hex; optionally editable (returns the new value).</summary>
public static class CellViewer
{
    public static async Task<(bool changed, string? value)> Show(GridColumn col, string? value, bool editable)
    {
        var editor = new TextBox
        {
            Text = value ?? "",
            FontSize = AppServices.Settings.EditorFontSize,
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalContentAlignment = VerticalAlignment.Top,
            IsReadOnly = !editable,
            IsReadOnlyCaretVisible = true,
            Padding = new Thickness(6),
            BorderThickness = new Thickness(0),
            MinHeight = 0,
        };
        try { editor.FontFamily = new FontFamily(AppServices.Settings.EditorFontFamily); }
        catch (Exception) { editor.SetResourceReference(Control.FontFamilyProperty, "MonoFont"); }

        var mode = new ComboBox { ItemsSource = new[] { "Text", "JSON (pretty)", "Hex" }, SelectedIndex = col.IsJson ? 1 : 0, MinWidth = 140 };
        void Render()
        {
            if (value == null) { editor.Text = ""; return; }
            switch (mode.SelectedIndex)
            {
                case 1:
                    try { editor.Text = JsonSerializer.Serialize(JsonDocument.Parse(value).RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }); }
                    catch (Exception) { editor.Text = value; }
                    break;
                case 2:
                    editor.Text = Hex(value);
                    break;
                default: editor.Text = value; break;
            }
        }
        if (col.IsJson) Render();
        mode.SelectionChanged += (_, _) => Render();

        var nullBox = new CheckBox { Content = "NULL", IsChecked = value == null, Visibility = UiKit.Vis(editable), VerticalAlignment = VerticalAlignment.Center };
        var info = UiKit.Text($"{col.Name} · {col.TypeName} · {(value == null ? "NULL" : $"{value.Length:N0} chars")}", "Dim");
        info.TextTrimming = TextTrimming.CharacterEllipsis;

        var right = new Stack { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(nullBox);
        right.Children.Add(mode);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(right.Docked(Dock.Right));
        top.Children.Add(info);

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = editor, ClipToBounds = true };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "Bg0");

        var body = new DockPanel();
        body.Children.Add(top.Docked(Dock.Top));
        body.Children.Add(frame);

        var copy = Dialogs.Button("Copy");
        var close = Dialogs.Button(editable ? "Cancel" : "Close", isCancel: true);
        var buttons = new List<Button> { copy, close };
        Button? save = null;
        if (editable)
        {
            save = Dialogs.Button("Apply", "PrimaryButton");
            buttons.Add(save);
        }

        var w = Dialogs.NewWindow(string.IsNullOrEmpty(col.Name) ? "Value" : col.Name, 760, sizeToContent: false, resizable: true);
        w.Height = 560;
        w.MinWidth = 420;
        w.MinHeight = 280;
        w.Content = Dialogs.Shell(body, Dialogs.Buttons(buttons.ToArray()), new Thickness(12, 10, 12, 10));

        (bool, string?) result = (false, null);
        copy.Click += async (_, _) => await Dialogs.CopyTextAsync(editor.Text);
        close.Click += (_, _) => w.Close();
        if (save != null)
            save.Click += (_, _) =>
            {
                string? v = nullBox.IsChecked == true ? null : editor.Text;
                if (mode.SelectedIndex == 1 && v != null)
                {
                    try { v = JsonSerializer.Serialize(JsonDocument.Parse(v).RootElement); } catch (Exception) { /* keep text */ }
                }
                result = (v != value, v);
                w.Close();
            };
        w.Loaded += (_, _) => editor.Focus();
        await Dialogs.ShowAsync<object>(w);
        return result;
    }

    /// <summary>Offset, hex bytes and printable characters, 16 bytes a line (bytea "\x…" values are decoded first).</summary>
    private static string Hex(string value)
    {
        byte[] bytes;
        try
        {
            bytes = value.StartsWith("\\x", StringComparison.Ordinal)
                ? Convert.FromHexString(value[2..].Length % 2 == 0 ? value[2..] : "0" + value[2..])
                : Encoding.UTF8.GetBytes(value);
        }
        catch (FormatException) { bytes = Encoding.UTF8.GetBytes(value); }
        var sb = new StringBuilder();
        for (int i = 0; i < bytes.Length && i < 1 << 20; i += 16)
        {
            var chunk = bytes.AsSpan(i, Math.Min(16, bytes.Length - i));
            sb.Append(i.ToString("X8")).Append("  ");
            int used = 0;
            foreach (var b in chunk) { if (used > 0) { sb.Append(' '); used++; } sb.Append(b.ToString("X2")); used += 2; }
            sb.Append(' ', Math.Max(0, 48 - used)).Append("  ");
            foreach (var b in chunk) sb.Append(b is >= 32 and < 127 ? (char)b : '.');
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
