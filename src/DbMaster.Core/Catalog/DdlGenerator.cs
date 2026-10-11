using System.Globalization;
using System.Text;
using Npgsql;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Catalog;

public sealed class DdlOptions
{
    public bool IncludeOwner { get; set; } = true;
    public bool IncludePrivileges { get; set; } = true;
    public bool IncludeComments { get; set; } = true;
    public bool IncludeIndexes { get; set; } = true;
    public bool IncludeTriggers { get; set; } = true;
    /// <summary>Emit foreign keys as separate ALTER TABLE statements (needed when scripting many tables).</summary>
    public bool ForeignKeysSeparate { get; set; }
    public bool IfNotExists { get; set; }
}

/// <summary>Generates CREATE scripts from the catalog, using the server's own pg_get_*def functions where they exist.</summary>
public sealed class DdlGenerator
{
    private readonly CatalogService _cat;
    public DdlGenerator(CatalogService cat) => _cat = cat;

    public Task<string> GenerateAsync(DbObject o, DdlOptions? opt = null, CancellationToken ct = default)
    {
        opt ??= new DdlOptions();
        return _cat.WithConnAsync(c => GenerateAsync(c, o, opt, ct), ct);
    }

    public async Task<string> GenerateAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        return o.Kind switch
        {
            ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.ForeignTable => await TableAsync(c, o, opt, ct),
            ObjectKind.View => await ViewAsync(c, o, opt, ct),
            ObjectKind.MaterializedView => await MatViewAsync(c, o, opt, ct),
            ObjectKind.Function or ObjectKind.Procedure or ObjectKind.TriggerFunction or ObjectKind.WindowFunction => await RoutineAsync(c, o, opt, ct),
            ObjectKind.Aggregate => await AggregateAsync(c, o, opt, ct),
            ObjectKind.Sequence => await SequenceAsync(c, o, opt, ct),
            ObjectKind.Enum or ObjectKind.Composite or ObjectKind.Range or ObjectKind.Type => await TypeAsync(c, o, opt, ct),
            ObjectKind.Domain => await DomainAsync(c, o, opt, ct),
            ObjectKind.Schema => await SchemaAsync(c, o, opt, ct),
            ObjectKind.Database => await DatabaseAsync(c, o, ct),
            ObjectKind.Role => await RoleAsync(c, o, ct),
            ObjectKind.Extension => await ExtensionAsync(c, o, ct),
            ObjectKind.Index => await Db.ScalarAsync<string>(c, "select pg_get_indexdef($1) || ';'", ct, o.Oid) ?? "",
            ObjectKind.Trigger => await Db.ScalarAsync<string>(c, "select pg_get_triggerdef($1, true) || ';'", ct, o.Oid) ?? "",
            ObjectKind.Constraint => await Db.ScalarAsync<string>(c, "select 'ALTER TABLE ' || conrelid::regclass || ' ADD CONSTRAINT ' || quote_ident(conname) || ' ' || pg_get_constraintdef(oid, true) || ';' from pg_constraint where oid = $1", ct, o.Oid) ?? "",
            ObjectKind.Rule => await Db.ScalarAsync<string>(c, "select pg_get_ruledef($1, true)", ct, o.Oid) ?? "",
            ObjectKind.Tablespace => await Db.ScalarAsync<string>(c, "select format('CREATE TABLESPACE %I OWNER %I LOCATION %L;', spcname, pg_get_userbyid(spcowner), pg_tablespace_location(oid)) from pg_tablespace where oid = $1", ct, o.Oid) ?? "",
            ObjectKind.EventTrigger => await Db.ScalarAsync<string>(c, @"select format('CREATE EVENT TRIGGER %I ON %s%s EXECUTE FUNCTION %s();', evtname, evtevent,
                case when evttags is not null then format(E'\n    WHEN TAG IN (%s)', (select string_agg(quote_literal(t), ', ') from unnest(evttags) t)) else '' end, evtfoid::regproc) from pg_event_trigger where oid = $1", ct, o.Oid) ?? "",
            ObjectKind.Publication => await PublicationAsync(c, o, ct),
            ObjectKind.ForeignServer => await Db.ScalarAsync<string>(c, @"select format('CREATE SERVER %I%s FOREIGN DATA WRAPPER %I%s;', s.srvname,
                coalesce(' TYPE ' || quote_literal(s.srvtype), '') || coalesce(' VERSION ' || quote_literal(s.srvversion), ''), w.fdwname,
                coalesce(E'\n    OPTIONS (' || (select string_agg(quote_ident(split_part(o, '=', 1)) || ' ' || quote_literal(substr(o, strpos(o, '=') + 1)), ', ') from unnest(s.srvoptions) o) || ')', ''))
                from pg_foreign_server s join pg_foreign_data_wrapper w on w.oid = s.srvfdw where s.oid = $1", ct, o.Oid) ?? "",
            ObjectKind.Collation => await Db.ScalarAsync<string>(c, @"select format('CREATE COLLATION %I.%I (provider = %s, locale = %L);', n.nspname, c.collname,
                case c.collprovider when 'i' then 'icu' when 'b' then 'builtin' else 'libc' end, coalesce(c.collcollate, " + (_cat.Server.ServerVersionNum >= 170000 ? "c.colllocale" : _cat.Server.ServerVersionNum >= 150000 ? "c.colliculocale" : "null") + @"))
                from pg_collation c join pg_namespace n on n.oid = c.collnamespace where c.oid = $1", ct, o.Oid) ?? "",
            _ => $"-- DDL generation for {o.Kind} is not available.",
        };
    }

    // --------------------------------------------------------------------------------- tables

    private async Task<string> TableAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var info = (await Db.QueryAsync(c, @"
select c.relkind::text, c.relispartition, pg_get_partkeydef(c.oid), pg_get_expr(c.relpartbound, c.oid),
       (select string_agg(p.oid::regclass::text, ', ' order by i.inhseqno) from pg_inherits i join pg_class p on p.oid = i.inhparent where i.inhrelid = c.oid),
       array_to_string(c.reloptions, ', '), t.spcname, pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class'),
       c.relpersistence::text, c.relrowsecurity, c.relforcerowsecurity, am.amname, c.relreplident::text
from pg_class c left join pg_tablespace t on t.oid = c.reltablespace left join pg_am am on am.oid = c.relam where c.oid = $1",
            r => new
            {
                Kind = r.S(0), IsPartition = r.B(1), PartKey = r.Str(2), PartBound = r.Str(3), Parents = r.Str(4), Options = r.Str(5),
                Tablespace = r.Str(6), Owner = r.S(7), Comment = r.Str(8), Persistence = r.S(9), Rls = r.B(10), ForceRls = r.B(11),
                AccessMethod = r.Str(12), ReplIdent = r.S(13),
            }, ct, o.Oid)).Single();

        var cols = await Db.QueryAsync(c, $@"
select a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, pg_get_expr(ad.adbin, ad.adrelid), a.attidentity::text,
       {(_cat.Server.ServerVersionNum >= 120000 ? "a.attgenerated::text" : "''")},
       case when a.attcollation <> t.typcollation and a.attcollation <> 0 then quote_ident(cn.nspname) || '.' || quote_ident(co.collname) end,
       col_description(a.attrelid, a.attnum), a.attislocal,
       (select format('    GENERATED %s AS IDENTITY%s', case a.attidentity when 'a' then 'ALWAYS' else 'BY DEFAULT' end,
           case when s.seqincrement <> 1 or s.seqstart <> 1 then format(' (START WITH %s INCREMENT BY %s)', s.seqstart, s.seqincrement) else '' end)
        from pg_sequence s where s.seqrelid = pg_get_serial_sequence(quote_ident(n.nspname) || '.' || quote_ident(c.relname), a.attname)::regclass)
from pg_attribute a
join pg_class c on c.oid = a.attrelid join pg_namespace n on n.oid = c.relnamespace
join pg_type t on t.oid = a.atttypid
left join pg_attrdef ad on ad.adrelid = a.attrelid and ad.adnum = a.attnum
left join pg_collation co on co.oid = a.attcollation left join pg_namespace cn on cn.oid = co.collnamespace
where a.attrelid = $1 and a.attnum > 0 and not a.attisdropped order by a.attnum",
            r => new
            {
                Name = r.S(0), Type = r.S(1), NotNull = r.B(2), Default = r.Str(3), Identity = r.S(4), Generated = r.S(5),
                Collation = r.Str(6), Comment = r.Str(7), IsLocal = r.B(8), IdentitySpec = r.Str(9),
            }, ct, o.Oid);

        var cons = await _cat.ListConstraintsAsync(o.Oid, ct);
        var sb = new StringBuilder();
        var name = o.QualifiedName;
        string create = info.Kind == "f" ? "CREATE FOREIGN TABLE" : info.Persistence switch { "u" => "CREATE UNLOGGED TABLE", "t" => "CREATE TEMPORARY TABLE", _ => "CREATE TABLE" };
        if (opt.IfNotExists) create += " IF NOT EXISTS";

        if (info.IsPartition && info.Parents != null)
        {
            // constraints inherited from the parent come with the partition; only ones declared on it are repeated,
            // and the list goes before the bound: CREATE TABLE p PARTITION OF parent (...) FOR VALUES ...
            var local = (await Db.QueryAsync(c, "select conname from pg_constraint where conrelid = $1 and conislocal and coninhcount = 0", r => r.S(0), ct, o.Oid)).ToHashSet();
            var extra = cons.Where(k => k.Type is 'c' or 'u' or 'p' && local.Contains(k.Name)).ToList();
            sb.Append($"{create} {name} PARTITION OF {info.Parents}");
            if (extra.Count > 0)
            {
                sb.Append(" (\n");
                sb.Append(string.Join(",\n", extra.Select(k => $"    CONSTRAINT {Ident.Quote(k.Name)} {k.Definition}")));
                sb.Append("\n)");
            }
            sb.Append($"\n    {info.PartBound}");
            if (info.PartKey != null) sb.Append($"\n    PARTITION BY {info.PartKey}");
            sb.Append(";\n");
        }
        else
        {
            sb.Append($"{create} {name} (\n");
            var lines = new List<string>();
            foreach (var col in cols.Where(x => x.IsLocal || info.Parents == null))
            {
                var l = new StringBuilder($"    {Ident.Quote(col.Name)} {col.Type}");
                if (col.Collation != null) l.Append($" COLLATE {col.Collation}");
                if (col.Generated == "s") l.Append($" GENERATED ALWAYS AS ({col.Default}) STORED");
                else if (col.Generated == "v") l.Append($" GENERATED ALWAYS AS ({col.Default}) VIRTUAL");
                else if (col.Identity is "a" or "d") l.Append(' ').Append(col.IdentitySpec?.Trim() ?? $"GENERATED {(col.Identity == "a" ? "ALWAYS" : "BY DEFAULT")} AS IDENTITY");
                else if (col.Default != null) l.Append($" DEFAULT {col.Default}");
                if (col.NotNull && col.Identity == "") l.Append(" NOT NULL");
                lines.Add(l.ToString());
            }
            foreach (var k in cons)
            {
                if (k.Type == 'f' && opt.ForeignKeysSeparate) continue;
                if (k.Type == 't') continue;
                lines.Add($"    CONSTRAINT {Ident.Quote(k.Name)} {k.Definition}");
            }
            sb.Append(string.Join(",\n", lines));
            sb.Append("\n)");
            if (info.Parents != null) sb.Append($"\nINHERITS ({info.Parents})");
            if (info.PartKey != null) sb.Append($"\nPARTITION BY {info.PartKey}");
            if (info.Kind == "f")
            {
                var ft = (await Db.QueryAsync(c, @"select s.srvname, (select string_agg(quote_ident(split_part(x, '=', 1)) || ' ' || quote_literal(substr(x, strpos(x, '=') + 1)), ', ') from unnest(f.ftoptions) x)
                    from pg_foreign_table f join pg_foreign_server s on s.oid = f.ftserver where f.ftrelid = $1", r => (r.S(0), r.Str(1)), ct, o.Oid)).FirstOrDefault();
                sb.Append($"\nSERVER {Ident.Quote(ft.Item1)}");
                if (ft.Item2 != null) sb.Append($"\nOPTIONS ({ft.Item2})");
            }
            if (info.AccessMethod != null && info.AccessMethod != "heap" && info.Kind != "f") sb.Append($"\nUSING {Ident.Quote(info.AccessMethod)}");
            if (!string.IsNullOrEmpty(info.Options)) sb.Append($"\nWITH ({info.Options})");
            if (info.Tablespace != null) sb.Append($"\nTABLESPACE {Ident.Quote(info.Tablespace)}");
            sb.Append(";\n");
        }

        if (opt.ForeignKeysSeparate)
            foreach (var k in cons.Where(k => k.Type == 'f'))
                sb.Append($"\nALTER TABLE {name} ADD CONSTRAINT {Ident.Quote(k.Name)} {k.Definition};\n");

        if (info.ReplIdent is "f") sb.Append($"\nALTER TABLE {name} REPLICA IDENTITY FULL;\n");
        else if (info.ReplIdent is "n") sb.Append($"\nALTER TABLE {name} REPLICA IDENTITY NOTHING;\n");

        if (opt.IncludeOwner) sb.Append($"\nALTER TABLE {name} OWNER TO {Ident.Quote(info.Owner)};\n");

        if (opt.IncludeComments)
        {
            var comments = new StringBuilder();
            if (info.Comment != null) comments.Append($"COMMENT ON TABLE {name} IS {Ident.Literal(info.Comment)};\n");
            foreach (var col in cols.Where(x => x.Comment != null))
                comments.Append($"COMMENT ON COLUMN {name}.{Ident.Quote(col.Name)} IS {Ident.Literal(col.Comment)};\n");
            foreach (var k in cons.Where(x => x.Comment != null))
                comments.Append($"COMMENT ON CONSTRAINT {Ident.Quote(k.Name)} ON {name} IS {Ident.Literal(k.Comment)};\n");
            if (comments.Length > 0) sb.Append('\n').Append(comments);
        }

        if (opt.IncludeIndexes)
        {
            var idx = (await _cat.ListIndexesAsync(o.Oid, ct)).Where(i => !i.IsConstraint).ToList();
            if (idx.Count > 0)
            {
                sb.Append('\n');
                foreach (var i in idx)
                {
                    sb.Append(i.Definition).Append(";\n");
                    if (opt.IncludeComments && i.Comment != null) sb.Append($"COMMENT ON INDEX {Ident.Qualified(o.Schema, i.Name)} IS {Ident.Literal(i.Comment)};\n");
                }
            }
        }

        if (opt.IncludeTriggers)
        {
            var trg = await _cat.ListTriggersAsync(o.Oid, ct);
            if (trg.Count > 0)
            {
                sb.Append('\n');
                foreach (var t in trg)
                {
                    sb.Append(t.Definition).Append(";\n");
                    if (!t.Enabled) sb.Append($"ALTER TABLE {name} DISABLE TRIGGER {Ident.Quote(t.Name)};\n");
                }
            }
        }

        var rules = await _cat.ListRulesAsync(o.Oid, ct);
        foreach (var r in rules) sb.Append('\n').Append(r.Detail).Append('\n');

        if (info.Rls || info.ForceRls)
        {
            sb.Append('\n');
            if (info.Rls) sb.Append($"ALTER TABLE {name} ENABLE ROW LEVEL SECURITY;\n");
            if (info.ForceRls) sb.Append($"ALTER TABLE {name} FORCE ROW LEVEL SECURITY;\n");
        }
        foreach (var p in await _cat.ListPoliciesAsync(o.Oid, ct))
            sb.Append(PolicyDdl(name, p));

        if (opt.IncludePrivileges) sb.Append(await GrantsAsync(c, "TABLE", name, $"select relacl, relowner from pg_class where oid = {o.Oid}", ct, columnsFor: o.Oid));
        return sb.ToString().TrimEnd() + "\n";
    }

    public static string PolicyDdl(string table, PolicyInfo p)
    {
        var sb = new StringBuilder($"\nCREATE POLICY {Ident.Quote(p.Name)} ON {table}");
        if (!p.Permissive) sb.Append("\n    AS RESTRICTIVE");
        if (p.Command != "ALL") sb.Append($"\n    FOR {p.Command}");
        if (p.Roles != "PUBLIC") sb.Append($"\n    TO {p.Roles}");
        if (p.Using != null) sb.Append($"\n    USING ({p.Using})");
        if (p.WithCheck != null) sb.Append($"\n    WITH CHECK ({p.WithCheck})");
        sb.Append(";\n");
        return sb.ToString();
    }

    private async Task<string> GrantsAsync(NpgsqlConnection c, string objType, string name, string aclQuery, CancellationToken ct, uint columnsFor = 0)
    {
        var sb = new StringBuilder();
        var rows = await Db.QueryAsync(c, $@"
with src as ({aclQuery}), x as (select (aclexplode(src.relacl)).* , src.relowner from src where src.relacl is not null)
select case when grantee = 0 then 'PUBLIC' else quote_ident(pg_get_userbyid(grantee)) end, string_agg(privilege_type, ', ' order by privilege_type), bool_or(is_grantable), bool_or(grantee = relowner)
from x group by grantee order by 1", r => (r.S(0), r.S(1), r.B(2), r.B(3)), ct);
        foreach (var (grantee, privs, grantable, isOwner) in rows)
        {
            if (isOwner) continue;
            sb.Append($"GRANT {privs} ON {objType} {name} TO {grantee}{(grantable ? " WITH GRANT OPTION" : "")};\n");
        }
        if (columnsFor != 0)
        {
            var colGrants = await Db.QueryAsync(c, @"
select a.attname, case when x.grantee = 0 then 'PUBLIC' else quote_ident(pg_get_userbyid(x.grantee)) end, string_agg(x.privilege_type, ', ')
from pg_attribute a, aclexplode(a.attacl) x where a.attrelid = $1 and a.attacl is not null group by 1, 2 order by 1, 2",
                r => (r.S(0), r.S(1), r.S(2)), ct, columnsFor);
            foreach (var (col, grantee, privs) in colGrants)
                sb.Append($"GRANT {privs} ({Ident.Quote(col)}) ON {name} TO {grantee};\n");
        }
        return sb.Length > 0 ? "\n" + sb : "";
    }

    // --------------------------------------------------------------------------------- views

    private async Task<string> ViewAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, "select pg_get_viewdef(c.oid, true), array_to_string(c.reloptions, ', '), pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class') from pg_class c where c.oid = $1",
            x => (Def: x.S(0), Opts: x.Str(1), Owner: x.S(2), Comment: x.Str(3)), ct, o.Oid)).Single();
        var sb = new StringBuilder($"CREATE OR REPLACE VIEW {o.QualifiedName}");
        var opts = r.Opts;
        string? check = null;
        if (opts != null && opts.Contains("check_option="))
        {
            var parts = opts.Split(", ").ToList();
            check = parts.First(p => p.StartsWith("check_option="))["check_option=".Length..].ToUpperInvariant();
            parts.RemoveAll(p => p.StartsWith("check_option="));
            opts = parts.Count > 0 ? string.Join(", ", parts) : null;
        }
        if (!string.IsNullOrEmpty(opts)) sb.Append($"\n    WITH ({opts})");
        sb.Append(" AS\n").Append(r.Def.TrimEnd().TrimEnd(';'));
        if (check != null) sb.Append($"\n    WITH {check} CHECK OPTION");
        sb.Append(";\n");
        if (opt.IncludeOwner) sb.Append($"\nALTER VIEW {o.QualifiedName} OWNER TO {Ident.Quote(r.Owner)};\n");
        if (opt.IncludeComments)
        {
            if (r.Comment != null) sb.Append($"\nCOMMENT ON VIEW {o.QualifiedName} IS {Ident.Literal(r.Comment)};\n");
            foreach (var col in (await _cat.ListColumnsAsync(o.Oid, ct)).Where(x => x.Comment != null))
                sb.Append($"COMMENT ON COLUMN {o.QualifiedName}.{Ident.Quote(col.Name)} IS {Ident.Literal(col.Comment)};\n");
        }
        if (opt.IncludeTriggers)
            foreach (var t in await _cat.ListTriggersAsync(o.Oid, ct)) sb.Append('\n').Append(t.Definition).Append(";\n");
        if (opt.IncludePrivileges) sb.Append(await GrantsAsync(c, "TABLE", o.QualifiedName, $"select relacl, relowner from pg_class where oid = {o.Oid}", ct));
        return sb.ToString();
    }

    private async Task<string> MatViewAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, "select pg_get_viewdef(c.oid, true), array_to_string(c.reloptions, ', '), pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class'), c.relispopulated, t.spcname from pg_class c left join pg_tablespace t on t.oid = c.reltablespace where c.oid = $1",
            x => (Def: x.S(0), Opts: x.Str(1), Owner: x.S(2), Comment: x.Str(3), Populated: x.B(4), Tablespace: x.Str(5)), ct, o.Oid)).Single();
        var sb = new StringBuilder($"CREATE MATERIALIZED VIEW {o.QualifiedName}");
        if (!string.IsNullOrEmpty(r.Opts)) sb.Append($"\n    WITH ({r.Opts})");
        if (r.Tablespace != null) sb.Append($"\n    TABLESPACE {Ident.Quote(r.Tablespace)}");
        sb.Append(" AS\n").Append(r.Def.TrimEnd().TrimEnd(';')).Append(r.Populated ? "\nWITH DATA;\n" : "\nWITH NO DATA;\n");
        if (opt.IncludeOwner) sb.Append($"\nALTER MATERIALIZED VIEW {o.QualifiedName} OWNER TO {Ident.Quote(r.Owner)};\n");
        if (opt.IncludeComments && r.Comment != null) sb.Append($"\nCOMMENT ON MATERIALIZED VIEW {o.QualifiedName} IS {Ident.Literal(r.Comment)};\n");
        if (opt.IncludeIndexes)
        {
            var idx = await _cat.ListIndexesAsync(o.Oid, ct);
            if (idx.Count > 0) sb.Append('\n');
            foreach (var i in idx) sb.Append(i.Definition).Append(";\n");
        }
        if (opt.IncludePrivileges) sb.Append(await GrantsAsync(c, "TABLE", o.QualifiedName, $"select relacl, relowner from pg_class where oid = {o.Oid}", ct));
        return sb.ToString();
    }

    // --------------------------------------------------------------------------------- routines

    private async Task<string> RoutineAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, "select pg_get_functiondef(p.oid), pg_get_userbyid(p.proowner), obj_description(p.oid, 'pg_proc'), p.prokind::text from pg_proc p where p.oid = $1",
            x => (Def: x.S(0), Owner: x.S(1), Comment: x.Str(2), Kind: x.S(3)), ct, o.Oid)).Single();
        var kw = r.Kind == "p" ? "PROCEDURE" : "FUNCTION";
        var sb = new StringBuilder(r.Def.TrimEnd());
        if (!r.Def.TrimEnd().EndsWith(';')) sb.Append(';');
        sb.Append('\n');
        if (opt.IncludeOwner) sb.Append($"\nALTER {kw} {o.Signature} OWNER TO {Ident.Quote(r.Owner)};\n");
        if (opt.IncludeComments && r.Comment != null) sb.Append($"\nCOMMENT ON {kw} {o.Signature} IS {Ident.Literal(r.Comment)};\n");
        if (opt.IncludePrivileges) sb.Append(await GrantsAsync(c, kw, o.Signature, $"select proacl as relacl, proowner as relowner from pg_proc where oid = {o.Oid}", ct));
        return sb.ToString();
    }

    private async Task<string> AggregateAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, @"
select a.aggtransfn::regproc::text, format_type(a.aggtranstype, null), nullif(a.aggfinalfn::text, '-'), a.agginitval,
       nullif(a.aggcombinefn::text, '-'), nullif(a.aggsortop, 0)::regoperator::text, pg_get_userbyid(p.proowner), a.aggkind::text
from pg_aggregate a join pg_proc p on p.oid = a.aggfnoid where a.aggfnoid = $1",
            x => (Sfunc: x.S(0), Stype: x.S(1), Final: x.Str(2), Init: x.Str(3), Combine: x.Str(4), SortOp: x.Str(5), Owner: x.S(6), Kind: x.S(7)), ct, o.Oid)).Single();
        var parts = new List<string> { $"SFUNC = {r.Sfunc}", $"STYPE = {r.Stype}" };
        if (r.Final != null) parts.Add($"FINALFUNC = {r.Final}");
        if (r.Combine != null) parts.Add($"COMBINEFUNC = {r.Combine}");
        if (r.Init != null) parts.Add($"INITCOND = {Ident.Literal(r.Init)}");
        if (r.SortOp != null) parts.Add($"SORTOP = OPERATOR({r.SortOp.Split('(')[0]})");
        var sb = new StringBuilder($"CREATE AGGREGATE {o.QualifiedName}({(string.IsNullOrEmpty(o.Arguments) ? "*" : o.Arguments)}) (\n    {string.Join(",\n    ", parts)}\n);\n");
        if (opt.IncludeOwner) sb.Append($"\nALTER AGGREGATE {o.QualifiedName}({(string.IsNullOrEmpty(o.Arguments) ? "*" : o.Arguments)}) OWNER TO {Ident.Quote(r.Owner)};\n");
        return sb.ToString();
    }

    private async Task<string> SequenceAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, @"
select format_type(s.seqtypid, null), s.seqincrement, s.seqmin, s.seqmax, s.seqstart, s.seqcache, s.seqcycle,
       pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class'),
       (select quote_ident(dn.nspname) || '.' || quote_ident(dc.relname) || '.' || quote_ident(a.attname)
          from pg_depend d join pg_class dc on dc.oid = d.refobjid join pg_namespace dn on dn.oid = dc.relnamespace
          join pg_attribute a on a.attrelid = d.refobjid and a.attnum = d.refobjsubid
         where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype in ('a', 'i') limit 1),
       exists (select 1 from pg_depend d where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.deptype = 'i')
from pg_sequence s join pg_class c on c.oid = s.seqrelid where c.oid = $1",
            x => (Type: x.S(0), Inc: x.L(1), Min: x.L(2), Max: x.L(3), Start: x.L(4), Cache: x.L(5), Cycle: x.B(6), Owner: x.S(7), Comment: x.Str(8), OwnedBy: x.Str(9), Identity: x.B(10)), ct, o.Oid)).Single();
        var sb = new StringBuilder();
        if (r.Identity) sb.Append("-- This sequence backs an identity column; it is managed through the column definition.\n");
        var inv = CultureInfo.InvariantCulture;
        sb.Append($"CREATE SEQUENCE {(opt.IfNotExists ? "IF NOT EXISTS " : "")}{o.QualifiedName}\n    AS {r.Type}\n    INCREMENT BY {r.Inc.ToString(inv)}\n    MINVALUE {r.Min.ToString(inv)}\n    MAXVALUE {r.Max.ToString(inv)}\n    START WITH {r.Start.ToString(inv)}\n    CACHE {r.Cache.ToString(inv)}\n    {(r.Cycle ? "CYCLE" : "NO CYCLE")};\n");
        if (r.OwnedBy != null && !r.Identity) sb.Append($"\nALTER SEQUENCE {o.QualifiedName} OWNED BY {r.OwnedBy};\n");
        if (opt.IncludeOwner) sb.Append($"\nALTER SEQUENCE {o.QualifiedName} OWNER TO {Ident.Quote(r.Owner)};\n");
        if (opt.IncludeComments && r.Comment != null) sb.Append($"\nCOMMENT ON SEQUENCE {o.QualifiedName} IS {Ident.Literal(r.Comment)};\n");
        if (opt.IncludePrivileges) sb.Append(await GrantsAsync(c, "SEQUENCE", o.QualifiedName, $"select relacl, relowner from pg_class where oid = {o.Oid}", ct));
        // reading the current value needs SELECT on the sequence; without it the DDL is still useful
        var last = await Db.ScalarAsync<bool>(c, "select has_sequence_privilege($1, 'SELECT')", ct, o.Oid)
            ? await Db.ScalarAsync<long?>(c, $"select last_value from {o.QualifiedName} where is_called", ct)
            : null;
        if (last != null) sb.Append($"\nSELECT setval('{o.QualifiedName.Replace("'", "''")}', {last.Value.ToString(CultureInfo.InvariantCulture)}, true);\n");
        return sb.ToString();
    }

    // --------------------------------------------------------------------------------- types

    private async Task<string> TypeAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var t = (await Db.QueryAsync(c, "select typtype::text, typrelid, pg_get_userbyid(typowner), obj_description(oid, 'pg_type') from pg_type where oid = $1",
            x => (Type: x.S(0), RelId: x.U(1), Owner: x.S(2), Comment: x.Str(3)), ct, o.Oid)).Single();
        var sb = new StringBuilder();
        switch (t.Type)
        {
            case "e":
                var labels = await Db.QueryAsync(c, "select enumlabel from pg_enum where enumtypid = $1 order by enumsortorder", x => Ident.Literal(x.S(0)), ct, o.Oid);
                sb.Append($"CREATE TYPE {o.QualifiedName} AS ENUM (\n    {string.Join(",\n    ", labels)}\n);\n");
                break;
            case "c":
                var attrs = await Db.QueryAsync(c, "select quote_ident(attname) || ' ' || format_type(atttypid, atttypmod) from pg_attribute where attrelid = $1 and attnum > 0 and not attisdropped order by attnum", x => x.S(0), ct, t.RelId);
                sb.Append($"CREATE TYPE {o.QualifiedName} AS (\n    {string.Join(",\n    ", attrs)}\n);\n");
                break;
            case "r":
                var rng = (await Db.QueryAsync(c, "select format_type(rngsubtype, null), nullif(rngsubdiff::text, '-'), nullif(rngcanonical::text, '-') from pg_range where rngtypid = $1",
                    x => (Sub: x.S(0), Diff: x.Str(1), Canon: x.Str(2)), ct, o.Oid)).Single();
                var parts = new List<string> { $"SUBTYPE = {rng.Sub}" };
                if (rng.Diff != null) parts.Add($"SUBTYPE_DIFF = {rng.Diff}");
                if (rng.Canon != null) parts.Add($"CANONICAL = {rng.Canon}");
                sb.Append($"CREATE TYPE {o.QualifiedName} AS RANGE (\n    {string.Join(",\n    ", parts)}\n);\n");
                break;
            default:
                var b = (await Db.QueryAsync(c, "select typinput::text, typoutput::text, typreceive::text, typsend::text, typlen, typalign::text, typstorage::text, typcategory::text from pg_type where oid = $1",
                    x => (In: x.S(0), Out: x.S(1), Recv: x.S(2), Send: x.S(3), Len: x.GetInt16(4), Align: x.S(5), Storage: x.S(6), Cat: x.S(7)), ct, o.Oid)).Single();
                sb.Append($"CREATE TYPE {o.QualifiedName} (\n    INPUT = {b.In},\n    OUTPUT = {b.Out},\n");
                if (b.Recv != "-") sb.Append($"    RECEIVE = {b.Recv},\n");
                if (b.Send != "-") sb.Append($"    SEND = {b.Send},\n");
                sb.Append($"    INTERNALLENGTH = {(b.Len < 0 ? "VARIABLE" : b.Len.ToString())},\n    CATEGORY = {Ident.Literal(b.Cat)}\n);\n");
                break;
        }
        if (opt.IncludeOwner) sb.Append($"\nALTER TYPE {o.QualifiedName} OWNER TO {Ident.Quote(t.Owner)};\n");
        if (opt.IncludeComments && t.Comment != null) sb.Append($"\nCOMMENT ON TYPE {o.QualifiedName} IS {Ident.Literal(t.Comment)};\n");
        return sb.ToString();
    }

    private async Task<string> DomainAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var d = (await Db.QueryAsync(c, @"select format_type(t.typbasetype, t.typtypmod), t.typdefault, t.typnotnull, pg_get_userbyid(t.typowner), obj_description(t.oid, 'pg_type'),
                case when t.typcollation <> bt.typcollation then t.typcollation::regcollation::text end
                from pg_type t join pg_type bt on bt.oid = t.typbasetype where t.oid = $1",
            x => (Base: x.S(0), Default: x.Str(1), NotNull: x.B(2), Owner: x.S(3), Comment: x.Str(4), Coll: x.Str(5)), ct, o.Oid)).Single();
        var checks = await Db.QueryAsync(c, "select quote_ident(conname), pg_get_constraintdef(oid, true) from pg_constraint where contypid = $1 and contype = 'c' order by conname", x => $"CONSTRAINT {x.S(0)} {x.S(1)}", ct, o.Oid);
        var sb = new StringBuilder($"CREATE DOMAIN {o.QualifiedName}\n    AS {d.Base}");
        if (d.Coll != null) sb.Append($"\n    COLLATE {d.Coll}");
        if (d.Default != null) sb.Append($"\n    DEFAULT {d.Default}");
        if (d.NotNull) sb.Append("\n    NOT NULL");
        foreach (var k in checks) sb.Append("\n    ").Append(k);
        sb.Append(";\n");
        if (opt.IncludeOwner) sb.Append($"\nALTER DOMAIN {o.QualifiedName} OWNER TO {Ident.Quote(d.Owner)};\n");
        if (opt.IncludeComments && d.Comment != null) sb.Append($"\nCOMMENT ON DOMAIN {o.QualifiedName} IS {Ident.Literal(d.Comment)};\n");
        return sb.ToString();
    }

    // --------------------------------------------------------------------------------- database objects

    private async Task<string> SchemaAsync(NpgsqlConnection c, DbObject o, DdlOptions opt, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, "select pg_get_userbyid(nspowner), obj_description(oid, 'pg_namespace') from pg_namespace where oid = $1", x => (Owner: x.S(0), Comment: x.Str(1)), ct, o.Oid)).Single();
        var sb = new StringBuilder($"CREATE SCHEMA {(opt.IfNotExists ? "IF NOT EXISTS " : "")}{Ident.Quote(o.Name)}");
        if (opt.IncludeOwner) sb.Append($" AUTHORIZATION {Ident.Quote(r.Owner)}");
        sb.Append(";\n");
        if (opt.IncludeComments && r.Comment != null) sb.Append($"\nCOMMENT ON SCHEMA {Ident.Quote(o.Name)} IS {Ident.Literal(r.Comment)};\n");
        if (opt.IncludePrivileges) sb.Append(await GrantsAsync(c, "SCHEMA", Ident.Quote(o.Name), $"select nspacl as relacl, nspowner as relowner from pg_namespace where oid = {o.Oid}", ct));
        return sb.ToString();
    }

    private async Task<string> DatabaseAsync(NpgsqlConnection c, DbObject o, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, @"select pg_get_userbyid(d.datdba), pg_encoding_to_char(d.encoding), d.datcollate, d.datctype, t.spcname, d.datconnlimit, shobj_description(d.oid, 'pg_database'), d.datallowconn, d.datistemplate
            from pg_database d join pg_tablespace t on t.oid = d.dattablespace where d.datname = $1",
            x => (Owner: x.S(0), Enc: x.S(1), Coll: x.S(2), Ctype: x.S(3), Ts: x.S(4), Limit: x.GetInt32(5), Comment: x.Str(6), Allow: x.B(7), Tmpl: x.B(8)), ct, o.Name)).Single();
        var sb = new StringBuilder($"CREATE DATABASE {Ident.Quote(o.Name)}\n    WITH\n    OWNER = {Ident.Quote(r.Owner)}\n    ENCODING = {Ident.Literal(r.Enc)}\n    LC_COLLATE = {Ident.Literal(r.Coll)}\n    LC_CTYPE = {Ident.Literal(r.Ctype)}\n    TABLESPACE = {Ident.Quote(r.Ts)}\n    CONNECTION LIMIT = {r.Limit}\n    TEMPLATE = template0");
        if (!r.Allow) sb.Append("\n    ALLOW_CONNECTIONS = false");
        if (r.Tmpl) sb.Append("\n    IS_TEMPLATE = true");
        sb.Append(";\n");
        if (r.Comment != null) sb.Append($"\nCOMMENT ON DATABASE {Ident.Quote(o.Name)} IS {Ident.Literal(r.Comment)};\n");
        var settings = await Db.QueryAsync(c, "select unnest(s.setconfig) from pg_db_role_setting s join pg_database d on d.oid = s.setdatabase where d.datname = $1 and s.setrole = 0", x => x.S(0), ct, o.Name);
        foreach (var s in settings)
        {
            var i = s.IndexOf('=');
            sb.Append($"\nALTER DATABASE {Ident.Quote(o.Name)} SET {s[..i]} = {Ident.Literal(s[(i + 1)..])};");
        }
        return sb.ToString().TrimEnd() + "\n";
    }

    private async Task<string> RoleAsync(NpgsqlConnection c, DbObject o, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, @"select rolsuper, rolinherit, rolcreaterole, rolcreatedb, rolcanlogin, rolreplication, rolbypassrls, rolconnlimit, rolvaliduntil::text, shobj_description(oid, 'pg_authid')
            from pg_roles where rolname = $1",
            x => (Super: x.B(0), Inherit: x.B(1), CreateRole: x.B(2), CreateDb: x.B(3), Login: x.B(4), Repl: x.B(5), Bypass: x.B(6), Limit: x.GetInt32(7), Until: x.Str(8), Comment: x.Str(9)), ct, o.Name)).Single();
        var attrs = new List<string>
        {
            r.Login ? "LOGIN" : "NOLOGIN", r.Super ? "SUPERUSER" : "NOSUPERUSER", r.CreateDb ? "CREATEDB" : "NOCREATEDB",
            r.CreateRole ? "CREATEROLE" : "NOCREATEROLE", r.Inherit ? "INHERIT" : "NOINHERIT", r.Repl ? "REPLICATION" : "NOREPLICATION",
            r.Bypass ? "BYPASSRLS" : "NOBYPASSRLS",
        };
        if (r.Limit >= 0) attrs.Add($"CONNECTION LIMIT {r.Limit}");
        if (r.Until != null && r.Until != "infinity") attrs.Add($"VALID UNTIL {Ident.Literal(r.Until)}");
        var sb = new StringBuilder($"CREATE ROLE {Ident.Quote(o.Name)} WITH\n    {string.Join("\n    ", attrs)};\n");
        var member = await Db.QueryAsync(c, "select quote_ident(g.rolname), m.admin_option from pg_auth_members m join pg_roles g on g.oid = m.roleid join pg_roles u on u.oid = m.member where u.rolname = $1 order by 1",
            x => (x.S(0), x.B(1)), ct, o.Name);
        foreach (var (g, admin) in member) sb.Append($"\nGRANT {g} TO {Ident.Quote(o.Name)}{(admin ? " WITH ADMIN OPTION" : "")};");
        var settings = await Db.QueryAsync(c, "select coalesce(d.datname, ''), unnest(s.setconfig) from pg_db_role_setting s join pg_roles r on r.oid = s.setrole left join pg_database d on d.oid = s.setdatabase where r.rolname = $1",
            x => (x.S(0), x.S(1)), ct, o.Name);
        foreach (var (db, s) in settings)
        {
            var i = s.IndexOf('=');
            sb.Append($"\nALTER ROLE {Ident.Quote(o.Name)}{(db != "" ? $" IN DATABASE {Ident.Quote(db)}" : "")} SET {s[..i]} = {Ident.Literal(s[(i + 1)..])};");
        }
        if (r.Comment != null) sb.Append($"\n\nCOMMENT ON ROLE {Ident.Quote(o.Name)} IS {Ident.Literal(r.Comment)};");
        return sb.ToString().TrimEnd() + "\n";
    }

    private async Task<string> ExtensionAsync(NpgsqlConnection c, DbObject o, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, "select n.nspname, e.extversion from pg_extension e join pg_namespace n on n.oid = e.extnamespace where e.oid = $1",
            x => (Schema: x.S(0), Version: x.S(1)), ct, o.Oid)).Single();
        return $"CREATE EXTENSION IF NOT EXISTS {Ident.Quote(o.Name)}\n    SCHEMA {Ident.Quote(r.Schema)}\n    VERSION {Ident.Literal(r.Version)};\n";
    }

    private async Task<string> PublicationAsync(NpgsqlConnection c, DbObject o, CancellationToken ct)
    {
        var r = (await Db.QueryAsync(c, "select puballtables, pubinsert, pubupdate, pubdelete, pubtruncate from pg_publication where oid = $1",
            x => (All: x.B(0), I: x.B(1), U: x.B(2), D: x.B(3), T: x.B(4)), ct, o.Oid)).Single();
        var tables = await Db.QueryAsync(c, "select quote_ident(schemaname) || '.' || quote_ident(tablename) from pg_publication_tables where pubname = $1 order by 1", x => x.S(0), ct, o.Name);
        var ops = new List<string>();
        if (r.I) ops.Add("insert"); if (r.U) ops.Add("update"); if (r.D) ops.Add("delete"); if (r.T) ops.Add("truncate");
        var target = r.All ? " FOR ALL TABLES" : tables.Count > 0 ? $" FOR TABLE {string.Join(", ", tables)}" : "";
        return $"CREATE PUBLICATION {Ident.Quote(o.Name)}{target}\n    WITH (publish = '{string.Join(", ", ops)}');\n";
    }
}
