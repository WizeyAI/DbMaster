using System.Text.Json;

namespace DbMaster.Core.Storage;

public sealed class HistoryEntry
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string ConnectionId { get; set; } = "";
    public string ConnectionName { get; set; } = "";
    public string Database { get; set; } = "";
    public string Sql { get; set; } = "";
    public double DurationMs { get; set; }
    public long Rows { get; set; }
    public bool Success { get; set; } = true;
    public string? Error { get; set; }
    public bool Favorite { get; set; }
}

/// <summary>Query history as an append-only JSON-lines file; cheap to write, loaded lazily, trimmed to a maximum size.</summary>
public sealed class HistoryStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private List<HistoryEntry>? _cache;
    public int MaxEntries { get; set; } = 20_000;

    public HistoryStore(string? path = null) => _path = path ?? AppPaths.File("history.jsonl");

    public void Add(HistoryEntry e)
    {
        lock (_gate)
        {
            if (e.Sql.Length > 200_000) e.Sql = e.Sql[..200_000];
            File.AppendAllText(_path, JsonSerializer.Serialize(e, JsonStore.Options).Replace("\r", "").Replace("\n", " ") + "\n");
            _cache?.Add(e);
        }
    }

    public IReadOnlyList<HistoryEntry> All()
    {
        lock (_gate)
        {
            if (_cache != null) return _cache.ToList();
            var list = new List<HistoryEntry>();
            if (File.Exists(_path))
            {
                foreach (var line in File.ReadLines(_path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try { var e = JsonSerializer.Deserialize<HistoryEntry>(line, JsonStore.Options); if (e != null) list.Add(e); }
                    catch { /* skip bad line */ }
                }
            }
            if (list.Count > MaxEntries)
            {
                list = list.Skip(list.Count - MaxEntries).ToList();
                Rewrite(list);
            }
            _cache = list;
            return list.ToList();
        }
    }

    public void Clear()
    {
        lock (_gate) { _cache = new(); File.WriteAllText(_path, ""); }
    }

    public void SetFavorite(HistoryEntry e, bool fav)
    {
        lock (_gate)
        {
            e.Favorite = fav;
            if (_cache != null) Rewrite(_cache);
        }
    }

    private void Rewrite(List<HistoryEntry> list)
    {
        var tmp = _path + ".tmp";
        using (var w = new StreamWriter(tmp))
            foreach (var e in list) w.WriteLine(JsonSerializer.Serialize(e, JsonStore.Options).Replace("\r", "").Replace("\n", " "));
        File.Move(tmp, _path, true);
    }
}
