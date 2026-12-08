using System.Globalization;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Ddl;

/// <summary>Editable properties of a database (ALTER DATABASE).</summary>
public sealed record DatabaseProps
{
    public string Name { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Tablespace { get; init; } = "pg_default";
    public int ConnectionLimit { get; init; } = -1;
    public bool AllowConnections { get; init; } = true;
    public bool IsTemplate { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Properties of a tablespace (CREATE / ALTER TABLESPACE).</summary>
public sealed record TablespaceProps
{
    public string Name { get; init; } = "";
    public string Owner { get; init; } = "";
    public string Location { get; init; } = "";
    /// <summary>seq_page_cost, random_page_cost, effective_io_concurrency, maintenance_io_concurrency.</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();
    public string? Comment { get; init; }

    public static readonly string[] OptionNames = { "seq_page_cost", "random_page_cost", "effective_io_concurrency", "maintenance_io_concurrency" };
}

/// <summary>The properties most objects share: name, owner, schema, comment and (for storage objects) tablespace.</summary>
public sealed record ObjectProps
{
    public string Name { get; init; } = "";
    public string? Owner { get; init; }
    public string? Schema { get; init; }
    public string? Comment { get; init; }
    /// <summary>Empty means the database default. Only for tables, materialized views and indexes.</summary>
    public string? Tablespace { get; init; }
}

/// <summary>
/// Builds ALTER scripts from the difference between the loaded and the edited properties, so a properties form
/// only touches what changed. Statements are ordered so each one uses the name the object has at that point.
/// </summary>
public static class PropertiesSql
{
    private static string Q(string s) => Ident.Quote(s);
    private static string L(string? s) => string.IsNullOrEmpty(s) ? "NULL" : Ident.Literal(s);

    // ------------------------------------------------------------------ database

    public static string AlterDatabase(DatabaseProps old, DatabaseProps now)
    {
        var sql = new List<string>();
        var name = old.Name;
        if (now.Name != old.Name && now.Name.Length > 0) { sql.Add($"ALTER DATABASE {Q(name)} RENAME TO {Q(now.Name)};"); name = now.Name; }
        if (now.Owner != old.Owner && now.Owner.Length > 0) sql.Add($"ALTER DATABASE {Q(name)} OWNER TO {Q(now.Owner)};");
        var with = new List<string>();
        if (now.AllowConnections != old.AllowConnections) with.Add($"ALLOW_CONNECTIONS {(now.AllowConnections ? "true" : "false")}");
        if (now.ConnectionLimit != old.ConnectionLimit) with.Add($"CONNECTION LIMIT {Math.Max(-1, now.ConnectionLimit).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (now.IsTemplate != old.IsTemplate) with.Add($"IS_TEMPLATE {(now.IsTemplate ? "true" : "false")}");
        if (with.Count > 0) sql.Add($"ALTER DATABASE {Q(name)} WITH {string.Join(" ", with)};");
        if (now.Tablespace != old.Tablespace && now.Tablespace.Length > 0) sql.Add($"ALTER DATABASE {Q(name)} SET TABLESPACE {Q(now.Tablespace)};");
        if ((now.Comment ?? "") != (old.Comment ?? "")) sql.Add($"COMMENT ON DATABASE {Q(name)} IS {L(now.Comment)};");
        return string.Join("\n", sql);
    }

    /// <summary>Renaming a database or moving its tablespace needs every other session to that database gone.</summary>
    public static bool NeedsExclusiveAccess(DatabaseProps old, DatabaseProps now) => now.Name != old.Name || now.Tablespace != old.Tablespace;

    // ------------------------------------------------------------------ tablespace

    public static bool IsValidOption(string value) =>
        value.Length > 0 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0;

    private static string OptionList(IEnumerable<KeyValuePair<string, string>> opts) =>
        string.Join(", ", opts.Select(o => $"{o.Key} = {o.Value}"));

    public static string CreateTablespace(TablespaceProps t)
    {
        var sql = $"CREATE TABLESPACE {Q(t.Name)}";
        if (t.Owner.Length > 0) sql += $"\n    OWNER {Q(t.Owner)}";
        sql += $"\n    LOCATION {Ident.Literal(t.Location)}";
        var opts = t.Options.Where(o => TablespaceProps.OptionNames.Contains(o.Key) && IsValidOption(o.Value)).ToList();
        if (opts.Count > 0) sql += $"\n    WITH ({OptionList(opts)})";
        sql += ";";
        if (!string.IsNullOrEmpty(t.Comment)) sql += $"\nCOMMENT ON TABLESPACE {Q(t.Name)} IS {L(t.Comment)};";
        return sql;
    }

    public static string AlterTablespace(TablespaceProps old, TablespaceProps now)
    {
        var sql = new List<string>();
        var name = old.Name;
        if (now.Name != old.Name && now.Name.Length > 0) { sql.Add($"ALTER TABLESPACE {Q(name)} RENAME TO {Q(now.Name)};"); name = now.Name; }
        if (now.Owner != old.Owner && now.Owner.Length > 0) sql.Add($"ALTER TABLESPACE {Q(name)} OWNER TO {Q(now.Owner)};");
        var set = new List<KeyValuePair<string, string>>();
        var reset = new List<string>();
        foreach (var key in TablespaceProps.OptionNames)
        {
            var before = old.Options.GetValueOrDefault(key) ?? "";
            var after = now.Options.GetValueOrDefault(key) ?? "";
            if (before == after) continue;
            if (after.Length == 0) reset.Add(key);
            else if (IsValidOption(after)) set.Add(new(key, after));
        }
        if (set.Count > 0) sql.Add($"ALTER TABLESPACE {Q(name)} SET ({OptionList(set)});");
        if (reset.Count > 0) sql.Add($"ALTER TABLESPACE {Q(name)} RESET ({string.Join(", ", reset)});");
        if ((now.Comment ?? "") != (old.Comment ?? "")) sql.Add($"COMMENT ON TABLESPACE {Q(name)} IS {L(now.Comment)};");
        return string.Join("\n", sql);
    }

    // ------------------------------------------------------------------ any object

    public static bool HasOwner(ObjectKind k) => k is not (ObjectKind.Column or ObjectKind.Index or ObjectKind.Constraint or ObjectKind.Trigger
        or ObjectKind.Policy or ObjectKind.Rule or ObjectKind.Extension or ObjectKind.Cast);

    public static bool HasSchema(DbObject o) => o.Kind is ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.View or ObjectKind.MaterializedView
        or ObjectKind.ForeignTable or ObjectKind.Sequence or ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate or ObjectKind.WindowFunction
        or ObjectKind.TriggerFunction or ObjectKind.Domain or ObjectKind.Enum or ObjectKind.Composite or ObjectKind.Range or ObjectKind.Type or ObjectKind.Collation;

    public static bool HasTablespace(ObjectKind k) => k is ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.MaterializedView or ObjectKind.Index;

    /// <param name="databaseDefault">The database's default tablespace, used when "default" is chosen for an object that had its own.</param>
    public static string AlterObject(DbObject o, ObjectProps old, ObjectProps now, string databaseDefault = "pg_default")
    {
        var sql = new List<string>();
        var cur = o;
        if (now.Name.Length > 0 && now.Name != old.Name)
        {
            sql.Add(DdlBuilder.Rename(cur, now.Name));
            cur = cur with { Name = now.Name };
        }
        if (HasSchema(o) && !string.IsNullOrEmpty(now.Schema) && now.Schema != old.Schema)
        {
            sql.Add(DdlBuilder.SetSchema(cur, now.Schema));
            cur = cur with { Schema = now.Schema };
        }
        if (HasOwner(o.Kind) && !string.IsNullOrEmpty(now.Owner) && now.Owner != old.Owner)
            sql.Add(DdlBuilder.ChangeOwner(cur, now.Owner));
        if (HasTablespace(o.Kind) && (now.Tablespace ?? "") != (old.Tablespace ?? ""))
        {
            var ts = string.IsNullOrEmpty(now.Tablespace) ? databaseDefault : now.Tablespace;
            var keyword = o.Kind == ObjectKind.Index ? "INDEX" : DdlBuilder.KindKeyword(o.Kind);
            sql.Add($"ALTER {keyword} {DdlBuilder.ObjectRef(cur)} SET TABLESPACE {Q(ts)};");
        }
        if ((now.Comment ?? "") != (old.Comment ?? "")) sql.Add(DdlBuilder.Comment(cur, now.Comment));
        return string.Join("\n", sql);
    }

    // ------------------------------------------------------------------ loading current values

    public static async Task<DatabaseProps> LoadDatabaseAsync(ServerSession server, string maintenanceDb, string name, CancellationToken ct = default)
    {
        var cat = new CatalogService(server, maintenanceDb);
        var rows = await cat.WithConnAsync(c => Db.QueryAsync(c, @"
select d.datname, pg_get_userbyid(d.datdba), t.spcname, d.datconnlimit, d.datallowconn, d.datistemplate, shobj_description(d.oid, 'pg_database')
from pg_database d join pg_tablespace t on t.oid = d.dattablespace where d.datname = $1",
            r => new DatabaseProps
            {
                Name = r.S(0), Owner = r.S(1), Tablespace = r.S(2), ConnectionLimit = r.GetInt32(3), AllowConnections = r.B(4), IsTemplate = r.B(5), Comment = r.Str(6),
            }, ct, name), ct);
        return rows.FirstOrDefault() ?? throw new InvalidOperationException($"Database {name} not found.");
    }

    public static async Task<TablespaceProps> LoadTablespaceAsync(ServerSession server, string database, string name, CancellationToken ct = default)
    {
        var cat = new CatalogService(server, database);
        var rows = await cat.WithConnAsync(c => Db.QueryAsync(c, @"
select spcname, pg_get_userbyid(spcowner), pg_tablespace_location(oid), coalesce(spcoptions, '{}'), shobj_description(oid, 'pg_tablespace')
from pg_tablespace where spcname = $1",
            r => new TablespaceProps
            {
                Name = r.S(0), Owner = r.S(1), Location = r.S(2), Comment = r.Str(4),
                Options = r.Arr(3).Select(o => o.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]),
            }, ct, name), ct);
        return rows.FirstOrDefault() ?? throw new InvalidOperationException($"Tablespace {name} not found.");
    }

    public static async Task<List<string>> ListTablespaceNamesAsync(ServerSession server, string database, CancellationToken ct = default) =>
        await new CatalogService(server, database).WithConnAsync(c => Db.QueryAsync(c, "select spcname from pg_tablespace where spcname <> 'pg_global' order by spcname <> 'pg_default', spcname", r => r.S(0), ct), ct);

    /// <summary>Current owner, comment and tablespace, read fresh from the catalog (falls back to what the object carries).</summary>
    public static async Task<ObjectProps> LoadObjectAsync(CatalogService cat, DbObject o, CancellationToken ct = default)
    {
        var props = new ObjectProps { Name = o.Name, Owner = o.Owner, Schema = string.IsNullOrEmpty(o.Schema) ? null : o.Schema, Comment = o.Comment };
        var classOid = CatalogService.CatalogClassOid(o.Kind);
        (string table, string owner)? cls = classOid switch
        {
            1259 => ("pg_class", "relowner"), 1255 => ("pg_proc", "proowner"), 1247 => ("pg_type", "typowner"),
            2615 => ("pg_namespace", "nspowner"), 3456 => ("pg_collation", "collowner"), _ => null,
        };
        if (cls == null || o.Oid == 0) return props;
        var tablespace = classOid == 1259 && HasTablespace(o.Kind)
            ? "(select coalesce(t.spcname, '') from pg_class c left join pg_tablespace t on t.oid = c.reltablespace where c.oid = x.oid)"
            : "null";
        var rows = await cat.WithConnAsync(c => Db.QueryAsync(c,
            $"select pg_get_userbyid(x.{cls.Value.owner}), obj_description(x.oid, '{cls.Value.table}'), {tablespace} from {cls.Value.table} x where x.oid = $1",
            r => props with { Owner = r.S(0), Comment = r.Str(1), Tablespace = r.Str(2) }, ct, o.Oid), ct);
        return rows.FirstOrDefault() ?? props;
    }

    public static async Task<string> DatabaseDefaultTablespaceAsync(CatalogService cat, CancellationToken ct = default) =>
        await cat.WithConnAsync(c => Db.ScalarAsync<string>(c, "select t.spcname from pg_database d join pg_tablespace t on t.oid = d.dattablespace where d.datname = current_database()", ct), ct) ?? "pg_default";
}
