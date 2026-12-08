namespace DbMaster.Core.Storage;

public sealed class SavedTab
{
    public string Kind { get; set; } = "query";
    public string? ConnectionId { get; set; }
    public string? Database { get; set; }
    public string? Title { get; set; }
    public string? Text { get; set; }
    public string? FilePath { get; set; }
    public int Caret { get; set; }
    public string? Schema { get; set; }
    public string? ObjectName { get; set; }
    /// <summary>Editor pane (0 or 1) when the editor area was split.</summary>
    public int Pane { get; set; }
}

/// <summary>Open tabs and unsaved editor text, restored at next start (also after a crash, thanks to periodic autosave).</summary>
public sealed class SessionState
{
    public List<SavedTab> Tabs { get; set; } = new();
    public int ActiveIndex { get; set; }
    /// <summary>"" (single pane), "right" or "down".</summary>
    public string Split { get; set; } = "";
    public double SplitRatio { get; set; } = 0.5;
    public List<string> ExpandedConnections { get; set; } = new();

    private static string PathOf => AppPaths.File("session.json");
    public static SessionState Load() => JsonStore.Load(PathOf, () => new SessionState());
    public void Save() => JsonStore.Save(PathOf, this);
    public string ToJson() => JsonStore.Serialize(this);
    public static void SaveJson(string json) => JsonStore.SaveText(PathOf, json);
}
