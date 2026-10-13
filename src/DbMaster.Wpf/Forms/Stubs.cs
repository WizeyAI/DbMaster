// STUB: replaced by the WPF port of the Forms module (DDL forms, table designer, import/export).
using System.Windows.Controls;
using DbMaster.Core.Catalog;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Forms;

public static partial class DdlActions
{
    public static void Register() { }
    public static Task<bool> RenameAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o) => Task.FromResult(false);
    public static Task<bool> DropAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o) => Task.FromResult(false);
}

public static class TransferActions
{
    public static void Register() { }
    public static Task<bool> ExportAsync(MainViewModel main, DbTarget t, List<DbObject> tables, string? query = null, string? queryName = null) => Task.FromResult(false);
}

public sealed partial class TableDesignerViewModel : DocumentViewModel
{
    public static Task OpenAsync(MainViewModel main, DbTarget t, string schema, DbObject? existing) => Task.CompletedTask;
}

public sealed class TableDesignerView : UserControl { }

// Added for the Tools module (same signatures as the Avalonia Forms/FormModel.cs, FormDialog.cs and DdlActions.cs).
public static partial class DdlActions
{
    public static Task RefreshOwnerAsync(MainViewModel main, ExplorerNode node) => Task.CompletedTask;
}

public static class FormDialog
{
    public static Task<bool> ShowAsync(DdlForm form) => Task.FromResult(false);
}

public abstract record FormField(string Key, string Label)
{
    public string? Help { get; init; }
    public Func<FormValues, bool>? VisibleWhen { get; init; }
}

public sealed record TextField(string Key, string Label, string Initial = "") : FormField(Key, Label)
{
    public bool Password { get; init; }
    public bool Multiline { get; init; }
    public bool Mono { get; init; }
    public string? Placeholder { get; init; }
    public bool Required { get; init; }
}

public sealed record CheckField(string Key, string Label, bool Initial = false) : FormField(Key, Label);

public sealed record ChoiceField(string Key, string Label, IReadOnlyList<string> Items, string? Initial = null) : FormField(Key, Label)
{
    public bool Editable { get; init; }
}

public sealed record InfoField(string Key, string Text, bool Warning = false) : FormField(Key, "");

public sealed class FormValues
{
    private readonly Dictionary<string, object?> _v = new();
    public object? this[string key] { get => _v.GetValueOrDefault(key); set => _v[key] = value; }
    public string S(string key) => (_v.GetValueOrDefault(key) as string ?? "").Trim();
    public string? N(string key) { var s = S(key); return s.Length == 0 ? null : s; }
    public bool B(string key) => _v.GetValueOrDefault(key) is true;
    public List<string> L(string key) => _v.GetValueOrDefault(key) as List<string> ?? new List<string>();
    public long? Long(string key) => long.TryParse(S(key), out var l) ? l : null;
    public int Int(string key, int fallback) => int.TryParse(S(key), out var i) ? i : fallback;
}

public sealed class DdlForm
{
    public string Title { get; init; } = "";
    public string? Subtitle { get; init; }
    public List<FormField> Fields { get; init; } = new();
    public required Func<FormValues, string> BuildSql { get; init; }
    public Func<FormValues, string, Task<string?>>? Execute { get; init; }
    public string PreviewLabel { get; init; } = "SQL (you can edit it before executing)";
    public bool PreviewEditable { get; init; } = true;
    public Func<FormValues, string?>? Validate { get; init; }
    public string ExecuteText { get; init; } = "Execute";
    public bool Danger { get; init; }
    public required DbTarget Target { get; init; }
    public string? Database { get; init; }
    public Func<FormValues, Task>? AfterSuccess { get; init; }
    public double Width { get; init; } = 620;
}
