using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;

namespace DbMaster.Core.Analysis;

public sealed record ErColumn(string Name, string Type, bool IsPk, bool IsFk, bool NotNull);
public sealed record ErTable(uint Oid, string Schema, string Name, char Kind, List<ErColumn> Columns, string? Comment);
public sealed record ErRelation(uint FromTable, string[] FromColumns, uint ToTable, string[] ToColumns, string Name);

public sealed class ErModel
{
    public List<ErTable> Tables { get; } = new();
    public List<ErRelation> Relations { get; } = new();

    /// <summary>All tables (and optionally views) of the given schemas, or only the listed tables plus their direct neighbours.</summary>
    public static async Task<ErModel> LoadAsync(ServerSession server, string database, IReadOnlyCollection<string> schemas, IReadOnlyCollection<uint>? onlyTables = null, bool includeViews = false, CancellationToken ct = default)
    {
        var cat = new CatalogService(server, database);
        var model = new ErModel();
        await cat.WithConnAsync(async c =>
        {
            var kinds = includeViews ? "('r','p','f','v','m')" : "('r','p','f')";
            var tables = await Db.QueryAsync(c, $@"
select c.oid, n.nspname, c.relname, c.relkind::text, obj_description(c.oid, 'pg_class'),
       array(select a.attname::text from pg_attribute a where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped order by a.attnum),
       array(select format_type(a.atttypid, a.atttypmod) from pg_attribute a where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped order by a.attnum),
       array(select a.attnotnull::text from pg_attribute a where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped order by a.attnum),
       coalesce((select array_agg(a.attname::text) from pg_constraint k join pg_attribute a on a.attrelid = k.conrelid and a.attnum = any(k.conkey) where k.conrelid = c.oid and k.contype = 'p'), '{{}}'),
       coalesce((select array_agg(distinct a.attname::text) from pg_constraint k join pg_attribute a on a.attrelid = k.conrelid and a.attnum = any(k.conkey) where k.conrelid = c.oid and k.contype = 'f'), '{{}}')
from pg_class c join pg_namespace n on n.oid = c.relnamespace
where n.nspname = any($1) and c.relkind in {kinds} and not c.relispartition
order by n.nspname, c.relname",
                r =>
                {
                    var names = r.Arr(5); var types = r.Arr(6); var nn = r.Arr(7); var pk = r.Arr(8).ToHashSet(); var fk = r.Arr(9).ToHashSet();
                    return new ErTable(r.U(0), r.S(1), r.S(2), r.S(3)[0],
                        names.Select((n, i) => new ErColumn(n, i < types.Length ? types[i] : "", pk.Contains(n), fk.Contains(n), i < nn.Length && nn[i] == "true")).ToList(), r.Str(4));
                }, ct, (object)schemas.ToArray());
            model.Tables.AddRange(tables);
            return true;
        }, ct);
        var fks = await cat.ListForeignKeysAsync(ct);
        var ids = model.Tables.Select(t => t.Oid).ToHashSet();
        if (onlyTables is { Count: > 0 })
        {
            var keep = onlyTables.ToHashSet();
            foreach (var f in fks)
            {
                if (keep.Contains(f.FromTable) && ids.Contains(f.ToTable)) keep.Add(f.ToTable);
                if (keep.Contains(f.ToTable) && ids.Contains(f.FromTable)) keep.Add(f.FromTable);
            }
            model.Tables.RemoveAll(t => !keep.Contains(t.Oid));
            ids = model.Tables.Select(t => t.Oid).ToHashSet();
        }
        foreach (var f in fks.Where(f => ids.Contains(f.FromTable) && ids.Contains(f.ToTable)))
            model.Relations.Add(new ErRelation(f.FromTable, f.FromColumns, f.ToTable, f.ToColumns, f.ConstraintName));
        return model;
    }

    /// <summary>
    /// Layered layout: referenced tables to the left of the tables that reference them, then each column of tables
    /// is ordered to reduce crossings (barycenter of neighbours). Returns positions in abstract units.
    /// </summary>
    public Dictionary<uint, (int col, int row)> Layout()
    {
        var level = Tables.ToDictionary(t => t.Oid, _ => 0);
        for (int iter = 0; iter < Tables.Count; iter++)
        {
            bool changed = false;
            foreach (var r in Relations.Where(r => r.FromTable != r.ToTable))
                if (level[r.FromTable] < level[r.ToTable] + 1 && level[r.ToTable] + 1 <= Tables.Count)
                {
                    level[r.FromTable] = level[r.ToTable] + 1;
                    changed = true;
                }
            if (!changed) break;
        }
        var maxCols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Tables.Count * 1.6)));
        // squash very deep chains so the diagram stays roughly landscape
        int depth = level.Values.DefaultIfEmpty(0).Max() + 1;
        var columns = Enumerable.Range(0, depth).Select(l => Tables.Where(t => level[t.Oid] == l).Select(t => t.Oid).ToList()).Where(c => c.Count > 0).ToList();
        // isolated tables (no relations) go into extra columns
        var related = Relations.SelectMany(r => new[] { r.FromTable, r.ToTable }).ToHashSet();
        var isolated = Tables.Where(t => !related.Contains(t.Oid)).Select(t => t.Oid).ToList();
        foreach (var c in columns) c.RemoveAll(isolated.Contains);
        columns.RemoveAll(c => c.Count == 0);
        int perCol = Math.Max(3, (int)Math.Ceiling(Tables.Count / (double)maxCols));
        for (int i = 0; i < isolated.Count; i += perCol) columns.Add(isolated.Skip(i).Take(perCol).ToList());
        // split overly tall columns
        var final = new List<List<uint>>();
        foreach (var c in columns)
            for (int i = 0; i < c.Count; i += Math.Max(perCol, 6)) final.Add(c.Skip(i).Take(Math.Max(perCol, 6)).ToList());
        // barycenter ordering, a few sweeps
        var pos = new Dictionary<uint, (int col, int row)>();
        void Assign() { for (int ci = 0; ci < final.Count; ci++) for (int ri = 0; ri < final[ci].Count; ri++) pos[final[ci][ri]] = (ci, ri); }
        Assign();
        for (int sweep = 0; sweep < 4; sweep++)
        {
            for (int ci = 0; ci < final.Count; ci++)
            {
                final[ci] = final[ci].OrderBy(id =>
                {
                    var nb = Relations.Where(r => r.FromTable == id || r.ToTable == id).Select(r => r.FromTable == id ? r.ToTable : r.FromTable).Where(pos.ContainsKey).ToList();
                    return nb.Count == 0 ? pos[id].row : nb.Average(n => pos[n].row);
                }).ToList();
                Assign();
            }
        }
        return pos;
    }
}
