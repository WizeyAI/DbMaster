using DbMaster.Core.Storage;

namespace DbMaster.Core.Settings;

public enum ThemeMode { System, Light, Dark }
public enum Density { Compact, Comfortable }

public sealed class AppSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public Density Density { get; set; } = Density.Comfortable;
    /// <summary>Accent colour as #RRGGBB; empty uses the theme's own accent.</summary>
    public string AccentColor { get; set; } = "";

    public string EditorFontFamily { get; set; } = "Cascadia Mono, Cascadia Code, Consolas, JetBrains Mono, Menlo, monospace";
    public double EditorFontSize { get; set; } = 13;
    public double GridFontSize { get; set; } = 12.5;
    public bool EditorShowLineNumbers { get; set; } = true;
    public bool EditorWordWrap { get; set; }
    public bool EditorHighlightCurrentLine { get; set; } = true;
    public bool UppercaseKeywords { get; set; } = true;
    public bool AutoCompleteOnType { get; set; } = true;
    /// <summary>How often open databases are checked for new or changed objects (0 = only after DDL from this app).</summary>
    public int SchemaRefreshSeconds { get; set; } = 60;
    public int TabSize { get; set; } = 4;

    public int MaxRowsInEditor { get; set; } = 100_000;
    public int TablePageSize { get; set; } = 1_000;
    public bool AlternateRowColors { get; set; } = true;
    public bool ShowRowNumbers { get; set; } = true;
    public string NullDisplay { get; set; } = "NULL";
    public bool AutoCommitDefault { get; set; } = true;
    public bool StopOnError { get; set; } = true;
    public bool ConfirmDestructive { get; set; } = true;
    public bool RestoreSession { get; set; } = true;
    public bool ExactCountsByDefault { get; set; }

    public string? PgToolsPath { get; set; }

    public Dictionary<string, string> KeyBindings { get; set; } = new();
    /// <summary>Tabs that do not fit wrap onto more rows instead of scrolling.</summary>
    public bool WrapTabs { get; set; }
    /// <summary>Windows 11 Mica backdrop behind the window chrome (ignored where unsupported).</summary>
    public bool UseMica { get; set; } = true;
    public double ExplorerWidth { get; set; } = 290;
    public double EditorSplit { get; set; } = 0.45;

    private static string PathOf => AppPaths.File("settings.json");
    public static AppSettings Load()
    {
        var s = JsonStore.Load(PathOf, () => new AppSettings());
        if (s.AccentColor == "#3B82F6") s.AccentColor = ""; // the pre-1.0 placeholder meant "theme default"
        return s;
    }
    public void Save() => JsonStore.Save(PathOf, this);
}
