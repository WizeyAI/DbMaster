using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;

namespace DbMaster.Core.Completion;

public sealed record CachedColumn(string Name, string Type);

public sealed record CachedRelation(string Schema, string Name, char Kind, uint Oid, CachedColumn[] Columns, string? Comment)
{
    public string KindName => Kind switch { 'v' => "view", 'm' => "materialized view", 'f' => "foreign table", 'p' => "partitioned table", _ => "table" };
}

public sealed record CachedFunction(string Schema, string Name, string Args, string Result, char Kind);

/// <summary>
/// A snapshot of one database's names, loaded with three bulk queries. Autocomplete and "go to object" read
/// only from this snapshot, so typing never waits for the network.
/// </summary>
public sealed class SchemaCache
{
    public string Database { get; init; } = "";
    public DateTime LoadedAt { get; init; } = DateTime.Now;
    /// <summary>Catalog change marker at load time; see <see cref="FingerprintAsync"/>.</summary>
    public string Fingerprint { get; init; } = "";
    public List<string> Schemas { get; init; } = new();
    public List<string> SearchPath { get; init; } = new() { "public" };
    public List<CachedRelation> Relations { get; init; } = new();
    public List<CachedFunction> Functions { get; init; } = new();
    public List<ForeignKeyLink> ForeignKeys { get; init; } = new();
    public List<string> Types { get; init; } = new();
    private Dictionary<string, List<CachedRelation>>? _byName;
    private Dictionary<uint, CachedRelation>? _byOid;

    public static async Task<SchemaCache> LoadAsync(ServerSession server, string database, CancellationToken ct = default)
    {
        var cat = new CatalogService(server, database);
        return await cat.WithConnAsync(async c =>
        {
            var fingerprint = await FingerprintAsync(c, ct);
            var schemas = await Db.QueryAsync(c, "select nspname from pg_namespace where nspname not like 'pg_toast%' and nspname not like 'pg_temp%' order by 1", r => r.S(0), ct);
            var sp = await Db.QueryAsync(c, "select unnest(current_schemas(true))::text", r => r.S(0), ct);
            var rels = await Db.QueryAsync(c, @"
select n.nspname, c.relname, c.relkind::text, c.oid,
       array(select a.attname::text from pg_attribute a where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped order by a.attnum),
       array(select format_type(a.atttypid, a.atttypmod) from pg_attribute a where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped order by a.attnum),
       obj_description(c.oid, 'pg_class')
from pg_class c join pg_namespace n on n.oid = c.relnamespace
where c.relkind in ('r','p','v','m','f') and n.nspname not like 'pg_toast%' and n.nspname not like 'pg_temp%'
  and (n.nspname <> 'pg_catalog' or c.relname like 'pg\_%') and not c.relispartition",
                r =>
                {
                    var names = r.Arr(4);
                    var types = r.Arr(5);
                    var cols = new CachedColumn[names.Length];
                    for (int i = 0; i < names.Length; i++) cols[i] = new CachedColumn(names[i], i < types.Length ? types[i] : "");
                    return new CachedRelation(r.S(0), r.S(1), r.S(2)[0], r.U(3), cols, r.Str(6));
                }, ct);
            var funcs = await Db.QueryAsync(c, @"
select distinct on (n.nspname, p.proname, pg_get_function_identity_arguments(p.oid))
       n.nspname, p.proname, pg_get_function_identity_arguments(p.oid), pg_get_function_result(p.oid), p.prokind::text
from pg_proc p join pg_namespace n on n.oid = p.pronamespace
where n.nspname not in ('information_schema') and n.nspname not like 'pg_toast%'
  and p.prorettype not in ('internal'::regtype, 'cstring'::regtype, 'trigger'::regtype, 'event_trigger'::regtype, 'language_handler'::regtype, 'fdw_handler'::regtype, 'index_am_handler'::regtype, 'table_am_handler'::regtype, 'tsm_handler'::regtype)
  and not ('internal'::regtype = any(p.proargtypes)) and not ('cstring'::regtype = any(p.proargtypes))
  and p.proname !~ '^(_|bt|gist|gin|brin|spg|hash)'",
                r => new CachedFunction(r.S(0), r.S(1), r.S(2), r.S(3), r.S(4)[0]), ct);
            var types = await Db.QueryAsync(c, @"
select distinct format_type(t.oid, null) from pg_type t join pg_namespace n on n.oid = t.typnamespace
where t.typtype in ('b','e','d','r','m','c') and (t.typrelid = 0 or (select relkind from pg_class where oid = t.typrelid) = 'c')
  and t.typname !~ '^_' and n.nspname not in ('information_schema') and t.typname not like 'pg\_%' order by 1", r => r.S(0), ct);
            var fks = await new CatalogService(server, database).ListForeignKeysAsync(ct);
            return new SchemaCache
            {
                Database = database, Fingerprint = fingerprint, Schemas = schemas, SearchPath = sp, Relations = rels, Functions = funcs, Types = types, ForeignKeys = fks,
            };
        }, ct);
    }

    // Row count and newest xmin of each catalog the snapshot reads. Any CREATE, ALTER, DROP or RENAME
    // inserts or rewrites a catalog row with a newer transaction id (VACUUM/ANALYZE update in place and do
    // not), so this changes exactly when a reload is worth it. Temporary objects are left out so sessions
    // that churn temp tables do not cause reloads. search_path is per connection (pooled connections can
    // differ), so it is not part of the marker. One round trip, a few milliseconds on typical catalogs.
    private const string FingerprintSql = @"
with tmp as (select oid from pg_namespace where nspname like 'pg\_temp\_%' or nspname like 'pg\_toast\_temp\_%'),
rel as (select oid, xmin from pg_class where relnamespace not in (select oid from tmp))
select concat_ws(':',
  (select count(*) || '/' || coalesce(max(xmin::text::bigint), 0) from rel),
  (select count(*) || '/' || coalesce(max(a.xmin::text::bigint), 0) from pg_attribute a join rel on rel.oid = a.attrelid where a.attnum > 0),
  (select count(*) || '/' || coalesce(max(xmin::text::bigint), 0) from pg_proc),
  (select count(*) || '/' || coalesce(max(xmin::text::bigint), 0) from pg_namespace where oid not in (select oid from tmp)),
  (select count(*) || '/' || coalesce(max(xmin::text::bigint), 0) from pg_type where typnamespace not in (select oid from tmp)),
  (select count(*) || '/' || coalesce(max(xmin::text::bigint), 0) from pg_constraint where contype = 'f'),
  (select count(*) || '/' || coalesce(max(xmin::text::bigint), 0) from pg_description))";

    public static async Task<string> FingerprintAsync(Npgsql.NpgsqlConnection c, CancellationToken ct = default) =>
        (await Db.QueryAsync(c, FingerprintSql, r => r.S(0), ct))[0];

    public static Task<string> FingerprintAsync(ServerSession server, string database, CancellationToken ct = default) =>
        new CatalogService(server, database).WithConnAsync(c => FingerprintAsync(c, ct), ct);

    private Dictionary<string, List<CachedRelation>> ByName => _byName ??= Relations
        .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

    public CachedRelation? ByOid(uint oid) => (_byOid ??= Relations.ToDictionary(r => r.Oid)).GetValueOrDefault(oid);

    /// <summary>Resolves a (possibly unqualified) relation name the way PostgreSQL does, using search_path.</summary>
    public CachedRelation? Find(string? schema, string name)
    {
        if (!ByName.TryGetValue(name, out var list)) return null;
        if (schema != null) return list.FirstOrDefault(r => r.Schema == schema) ?? list.FirstOrDefault(r => string.Equals(r.Schema, schema, StringComparison.OrdinalIgnoreCase));
        foreach (var s in SearchPath)
        {
            var hit = list.FirstOrDefault(r => r.Schema == s);
            if (hit != null) return hit;
        }
        return list.FirstOrDefault(r => r.Name == name) ?? list[0];
    }

    public bool IsVisible(CachedRelation r) => SearchPath.Contains(r.Schema) && Find(null, r.Name) == r;
}
