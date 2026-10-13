using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Forms;

public abstract record FormField(string Key, string Label)
{
    public string? Help { get; init; }
    /// <summary>Optional: only show when this returns true for the current values.</summary>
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

public sealed record FileField(string Key, string Label, string Initial = "") : FormField(Key, Label)
{
    public bool Save { get; init; }
    public bool Folder { get; init; }
    public string FilterName { get; init; } = "All files";
    public string[] Patterns { get; init; } = { "*" };
    public string? SuggestedName { get; init; }
}

public sealed record CheckField(string Key, string Label, bool Initial = false) : FormField(Key, Label);

public sealed record ChoiceField(string Key, string Label, IReadOnlyList<string> Items, string? Initial = null) : FormField(Key, Label)
{
    /// <summary>Allow typing a value that is not in the list.</summary>
    public bool Editable { get; init; }
}

public sealed record MultiCheckField(string Key, string Label, IReadOnlyList<string> Items, IReadOnlyList<string>? Initial = null) : FormField(Key, Label)
{
    public int Columns { get; init; } = 3;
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

/// <summary>A declarative create/alter/drop dialog: fields on top, the generated SQL below, updated live.</summary>
public sealed class DdlForm
{
    public string Title { get; init; } = "";
    public string? Subtitle { get; init; }
    public List<FormField> Fields { get; init; } = new();
    public required Func<FormValues, string> BuildSql { get; init; }
    /// <summary>When set, OK runs this instead of executing the SQL (the preview then shows e.g. a command line). Returns an error or null.</summary>
    public Func<FormValues, string, Task<string?>>? Execute { get; init; }
    public string PreviewLabel { get; init; } = "SQL (you can edit it before executing)";
    public bool PreviewEditable { get; init; } = true;
    public Func<FormValues, string?>? Validate { get; init; }
    public string ExecuteText { get; init; } = "Execute";
    public bool Danger { get; init; }
    public required DbTarget Target { get; init; }
    /// <summary>Database to run in (defaults to the target's database). CREATE/DROP DATABASE run in the maintenance DB.</summary>
    public string? Database { get; init; }
    public Func<FormValues, Task>? AfterSuccess { get; init; }
    public double Width { get; init; } = 620;
}
