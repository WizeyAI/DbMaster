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

    // Optional AI assistant (off by default, bring your own key).
    public bool AiEnabled { get; set; }
    public string AiProvider { get; set; } = "Anthropic";
    public string AiModel { get; set; } = "claude-opus-5-5";
    /// <summary>low, medium, high, xhigh or max. Medium keeps answers quick for interactive use.</summary>
    public string AiEffort { get; set; } = "medium";
    public string? AiEndpoint { get; set; }
    public string? AiKeyProtected { get; set; }
    public bool AiSendSchema { get; set; } = true;

    public Dictionary<string, string> KeyBindings { get; set; } = new();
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
