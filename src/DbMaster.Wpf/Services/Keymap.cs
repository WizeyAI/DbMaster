using System.Windows.Input;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Services;

public sealed record KeymapEntry(string Id, string Title, string DefaultGesture, Func<MainViewModel, ICommand> Command, object? Parameter = null)
{
    public string Gesture => AppServices.Settings.KeyBindings.TryGetValue(Id, out var g) && !string.IsNullOrWhiteSpace(g) ? g : DefaultGesture;
}

/// <summary>Window-level shortcuts. Users can rebind them in Settings; editor shortcuts are listed for reference.</summary>
public static class Keymap
{
    public static IReadOnlyList<KeymapEntry> Entries { get; } = new KeymapEntry[]
    {
        new("palette", "Go to anything", "Ctrl+K", m => m.OpenPaletteCommand),
        new("palette2", "Go to anything (alternate)", "Ctrl+P", m => m.OpenPaletteCommand),
        new("commands", "Command list", "Ctrl+Shift+P", m => m.OpenCommandsCommand),
        new("newQuery", "New query tab", "Ctrl+T", m => m.NewQueryTabCommand),
        new("close", "Close tab", "Ctrl+W", m => m.CloseDocumentCommand),
        new("close2", "Close tab (alternate)", "Ctrl+F4", m => m.CloseDocumentCommand),
        new("reopen", "Reopen closed tab", "Ctrl+Shift+T", m => m.ReopenClosedCommand),
        new("nextTab", "Next tab", "Ctrl+Tab", m => m.NextDocumentCommand, "1"),
        new("prevTab", "Previous tab", "Ctrl+Shift+Tab", m => m.NextDocumentCommand, "-1"),
        new("open", "Open SQL file", "Ctrl+O", m => m.OpenFileCommand),
        new("history", "Query history", "Ctrl+Shift+H", m => m.OpenHistoryCommand), // Ctrl+H is find/replace inside the editor
        new("explorer", "Toggle explorer", "Ctrl+B", m => m.ToggleExplorerCommand),
        new("newConnection", "New connection", "Ctrl+Shift+N", m => m.NewConnectionCommand),
        new("settings", "Settings", "Ctrl+OemComma", m => m.OpenSettingsCommand),
        new("split", "Split editor right (or move tab to the other pane)", "Ctrl+OemPipe", m => m.SplitRightCommand),
        new("splitDown", "Split editor down", "Ctrl+Shift+OemPipe", m => m.SplitDownwardCommand),
        new("focusPane", "Focus other pane", "F6", m => m.FocusOtherPaneCommand),
    };

    public static IReadOnlyList<(string Title, string Keys)> EditorShortcuts { get; } = new[]
    {
        ("Run statement at cursor / selection", "Ctrl+Enter"), ("Run whole script", "Ctrl+Shift+Enter, F5"), ("Cancel running query", "Shift+Esc"),
        ("Explain", "Ctrl+E"), ("Autocomplete", "Ctrl+Space"), ("Format SQL", "Ctrl+Shift+F"), ("Toggle comment", "Ctrl+/"),
        ("Duplicate line", "Ctrl+D"), ("Move line", "Alt+Up, Alt+Down"), ("Find / replace", "Ctrl+F / Ctrl+H"), ("Save", "Ctrl+S"),
    };

    private static readonly KeyGestureConverter Converter = new();

    public static bool TryParse(string text, out KeyGesture? gesture)
    {
        try { gesture = Converter.ConvertFromInvariantString(text) as KeyGesture; return gesture != null; }
        catch { gesture = null; return false; }
    }

    /// <summary>Rebuilds the window's key bindings from the keymap (defaults plus user overrides).</summary>
    public static void Apply(System.Windows.Window w, MainViewModel vm)
    {
        w.InputBindings.Clear();
        foreach (var e in Entries)
            if (TryParse(e.Gesture, out var g) && g != null)
            {
                var kb = new KeyBinding(e.Command(vm), g);
                if (e.Parameter != null) kb.CommandParameter = e.Parameter;
                w.InputBindings.Add(kb);
            }
    }

    /// <summary>Entries whose gestures collide with another entry.</summary>
    public static List<string> Conflicts() => Entries.GroupBy(e => e.Gesture.ToLowerInvariant()).Where(g => g.Count() > 1).Select(g => $"{g.Key}: {string.Join(", ", g.Select(x => x.Title))}").ToList();
}
