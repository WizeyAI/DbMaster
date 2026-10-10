namespace DbMaster.Core.Storage;

public sealed class Snippet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Typed prefix that expands the snippet in the editor.</summary>
    public string Trigger { get; set; } = "";
    public string Body { get; set; } = "";
    public string? Description { get; set; }
    public bool IsSavedQuery { get; set; }
    public string? ConnectionId { get; set; }
}

public sealed class SnippetStore
{
    private readonly string _path;
    public List<Snippet> Items { get; }

    public SnippetStore(string? path = null)
    {
        _path = path ?? AppPaths.File("snippets.json");
        Items = JsonStore.Load(_path, Defaults);
    }

    public void Save() => JsonStore.Save(_path, Items);

    private static List<Snippet> Defaults() => new()
    {
        new() { Name = "Select top rows", Trigger = "sel", Body = "SELECT *\nFROM ${table}\nLIMIT 100;" },
        new() { Name = "Count rows", Trigger = "cnt", Body = "SELECT count(*)\nFROM ${table};" },
        new() { Name = "Insert", Trigger = "ins", Body = "INSERT INTO ${table} (${columns})\nVALUES (${values});" },
        new() { Name = "Update", Trigger = "upd", Body = "UPDATE ${table}\nSET ${column} = ${value}\nWHERE ${condition};" },
        new() { Name = "Delete", Trigger = "del", Body = "DELETE FROM ${table}\nWHERE ${condition};" },
        new() { Name = "Create table", Trigger = "ct", Body = "CREATE TABLE ${name} (\n    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,\n    created_at timestamptz NOT NULL DEFAULT now()\n);" },
        new() { Name = "CTE", Trigger = "with", Body = "WITH ${name} AS (\n    SELECT ${columns}\n    FROM ${table}\n)\nSELECT *\nFROM ${name};" },
        new() { Name = "Explain analyze", Trigger = "ea", Body = "EXPLAIN (ANALYZE, BUFFERS, VERBOSE)\n${query};" },
        new() { Name = "Upsert", Trigger = "ups", Body = "INSERT INTO ${table} (${columns})\nVALUES (${values})\nON CONFLICT (${key}) DO UPDATE\nSET ${column} = EXCLUDED.${column};" },
        new() { Name = "Function (plpgsql)", Trigger = "fn", Body = "CREATE OR REPLACE FUNCTION ${name}(${args})\nRETURNS ${type}\nLANGUAGE plpgsql\nAS $$\nBEGIN\n    ${body}\nEND;\n$$;" },
        new() { Name = "Table sizes", Trigger = "sizes", Body = "SELECT n.nspname AS schema, c.relname AS table,\n       pg_size_pretty(pg_total_relation_size(c.oid)) AS total\nFROM pg_class c\nJOIN pg_namespace n ON n.oid = c.relnamespace\nWHERE c.relkind IN ('r','p','m')\nORDER BY pg_total_relation_size(c.oid) DESC\nLIMIT 50;" },
        new() { Name = "Running queries", Trigger = "running", Body = "SELECT pid, usename, state, now() - query_start AS duration, wait_event_type, wait_event, query\nFROM pg_stat_activity\nWHERE state <> 'idle' AND pid <> pg_backend_pid()\nORDER BY duration DESC;" },
    };
}
