using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using AvaloniaEdit;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;

namespace DbMaster.App.Views;

/// <summary>Full-size value viewer: text, pretty JSON, hex; optionally editable (returns the new value).</summary>
public static class CellViewer
{
    public static async Task<(bool changed, string? value)> Show(GridColumn col, string? value, bool editable)
    {
        var editor = new TextEditor
        {
            Text = value ?? "",
            FontFamily = new Avalonia.Media.FontFamily(AppServices.Settings.EditorFontFamily),
            FontSize = AppServices.Settings.EditorFontSize,
            ShowLineNumbers = true,
            WordWrap = true,
            IsReadOnly = !editable,
            Padding = new Thickness(6),
        };
        var mode = new ComboBox { ItemsSource = new[] { "Text", "JSON (pretty)", "Hex" }, SelectedIndex = col.IsJson ? 1 : 0, MinWidth = 140 };
        void Render()
        {
            if (value == null) { editor.Text = ""; return; }
            switch (mode.SelectedIndex)
            {
                case 1:
                    try { editor.Text = JsonSerializer.Serialize(JsonDocument.Parse(value).RootElement, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }); }
                    catch { editor.Text = value; }
                    break;
                case 2:
                    var bytes = value.StartsWith("\\x") ? Convert.FromHexString(value[2..].Length % 2 == 0 ? value[2..] : "0" + value[2..]) : Encoding.UTF8.GetBytes(value);
                    var sb = new StringBuilder();
                    for (int i = 0; i < bytes.Length && i < 1 << 20; i += 16)
                    {
                        var chunk = bytes.Skip(i).Take(16).ToArray();
                        sb.Append($"{i:X8}  {string.Join(" ", chunk.Select(b => b.ToString("X2"))),-48}  ");
                        sb.Append(new string(chunk.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray())).Append('\n');
                    }
                    editor.Text = sb.ToString();
                    break;
                default: editor.Text = value; break;
            }
        }
        if (col.IsJson) Render();
        mode.SelectionChanged += (_, _) => Render();
        var nullBox = new CheckBox { Content = "NULL", IsChecked = value == null, IsVisible = editable };
        var info = new TextBlock { Text = $"{col.Name} · {col.TypeName} · {(value == null ? "NULL" : $"{value.Length:N0} chars")}", Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center };
        var copy = new Button { Content = "Copy" };
        var save = new Button { Content = "Apply", Classes = { "primary" }, IsVisible = editable };
        var close = new Button { Content = editable ? "Cancel" : "Close", IsCancel = true };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        right.Children.Add(nullBox);
        right.Children.Add(mode);
        DockPanel.SetDock(right, Dock.Right);
        top.Children.Add(right);
        top.Children.Add(info);
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        bottom.Children.Add(copy);
        bottom.Children.Add(close);
        bottom.Children.Add(save);
        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(bottom);
        root.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = (Avalonia.Media.IBrush?)Application.Current!.FindResource("BorderBrush"), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = editor });
        var w = new Window { Title = col.Name, Width = 760, Height = 560, Content = root, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        (bool, string?) result = (false, null);
        copy.Click += async (_, _) => await Dialogs.CopyTextAsync(editor.Text);
        close.Click += (_, _) => w.Close();
        save.Click += (_, _) =>
        {
            string? v = nullBox.IsChecked == true ? null : editor.Text;
            if (mode.SelectedIndex == 1 && v != null)
            {
                try { v = JsonSerializer.Serialize(JsonDocument.Parse(v).RootElement); } catch { /* keep text */ }
            }
            result = (v != value, v);
            w.Close();
        };
        w.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) w.Close(); };
        await Dialogs.ShowAsync<object>(w);
        return result;
    }
}
