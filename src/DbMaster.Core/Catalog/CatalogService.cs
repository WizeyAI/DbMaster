using Npgsql;
using DbMaster.Core.Connections;

namespace DbMaster.Core.Catalog;

/// <summary>
/// Reads PostgreSQL system catalogs for one database. Each call borrows a pooled connection, so the explorer never
/// competes with query tabs. Queries target PostgreSQL 12+ and degrade gracefully on older/newer catalogs.
/// </summary>
public sealed class CatalogService
{
    public ServerSession Server { get; }
    public string Database { get; }
    private int V => Server.ServerVersionNum;

    public CatalogService(ServerSession server, string database)
    {
        Server = server;
        Database = database;
    }

    public async Task<T> WithConnAsync<T>(Func<NpgsqlConnection, Task<T>> f, CancellationToken ct = default)
    {
        await using var conn = await Server.OpenConnectionAsync(Database, ct).ConfigureAwait(false);
        return await f(conn).ConfigureAwait(false);
    }

    private Task<List<T>> Q<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args) =>
        WithConnAsync(c => Db.QueryAsync(c, sql, map, ct, args), ct);

    private string SysSchemaFilter(string col, bool showSystem) => showSystem
        ? $"{col} not like 'pg_toast%' and {col} not like 'pg_temp%'"
        : $"{col} not in ('pg_catalog','information_schema') and {col} not like 'pg_toast%' and {col} not like 'pg_temp%'";

    // ---------------------------------------------------------------- server level

    public Task<List<DatabaseInfo>> ListDatabasesAsync(CancellationToken ct = default) => Q(@"
select d.datname, d.oid, pg_get_userbyid(d.datdba), pg_encoding_to_char(d.encoding), d.datcollate, d.datctype,
       d.datallowconn, d.datistemplate, shobj_description(d.oid, 'pg_database'), d.datconnlimit, t.spcname
from pg_database d join pg_tablespace t on t.oid = d.dattablespace
order by d.datistemplate, d.datname", r => new DatabaseInfo(r.S(0), r.U(1), r.S(2), r.S(3), r.S(4), r.S(5), r.B(6), r.B(7), r.Str(8), r.GetInt32(9), r.S(10)), ct);

    public Task<List<DbObject>> ListRolesAsync(CancellationToken ct = default) => Q(@"
select r.rolname, r.oid, r.rolcanlogin, r.rolsuper, shobj_description(r.oid, 'pg_authid')
from pg_roles r order by r.rolname like 'pg\_%', r.rolname",
        r => new DbObject(ObjectKind.Role, "", r.S(0), r.U(1))
        {
            Detail = (r.B(3) ? "superuser" : r.B(2) ? "login" : "group") , Comment = r.Str(4),
        }, ct);

    public Task<List<DbObject>> ListTablespacesAsync(CancellationToken ct = default) => Q(@"
select spcname, oid, pg_get_userbyid(spcowner), pg_tablespace_location(oid), shobj_description(oid, 'pg_tablespace')
from pg_tablespace order by spcname",
        r => new DbObject(ObjectKind.Tablespace, "", r.S(0), r.U(1)) { Owner = r.S(2), Detail = r.Str(3), Comment = r.Str(4) }, ct);

    // ---------------------------------------------------------------- database level

    public Task<List<DbObject>> ListSchemasAsync(bool showSystem, CancellationToken ct = default) => Q($@"
select n.nspname, n.oid, pg_get_userbyid(n.nspowner), obj_description(n.oid, 'pg_namespace')
from pg_namespace n
where {SysSchemaFilter("n.nspname", showSystem)}
order by n.nspname in ('pg_catalog','information_schema'), n.nspname <> 'public', n.nspname",
        r => new DbObject(ObjectKind.Schema, "", r.S(0), r.U(1)) { Owner = r.S(2), Comment = r.Str(3) }, ct);

    public Task<List<DbObject>> ListExtensionsAsync(CancellationToken ct = default) => Q(@"
select e.extname, e.oid, e.extversion, n.nspname, obj_description(e.oid, 'pg_extension')
from pg_extension e join pg_namespace n on n.oid = e.extnamespace order by e.extname",
        r => new DbObject(ObjectKind.Extension, "", r.S(0), r.U(1)) { Detail = $"{r.S(2)} · {r.S(3)}", Comment = r.Str(4) }, ct);

    public Task<List<DbObject>> ListEventTriggersAsync(CancellationToken ct = default) => Q(@"
select evtname, oid, evtevent, evtfoid::regproc::text, obj_description(oid, 'pg_event_trigger') from pg_event_trigger order by evtname",
        r => new DbObject(ObjectKind.EventTrigger, "", r.S(0), r.U(1)) { Detail = $"{r.S(2)} → {r.S(3)}", Comment = r.Str(4) }, ct);

    public Task<List<DbObject>> ListPublicationsAsync(CancellationToken ct = default) => Q(@"
select pubname, oid, pg_get_userbyid(pubowner), puballtables from pg_publication order by pubname",
        r => new DbObject(ObjectKind.Publication, "", r.S(0), r.U(1)) { Owner = r.S(2), Detail = r.B(3) ? "all tables" : null }, ct);

    public async Task<List<DbObject>> ListSubscriptionsAsync(CancellationToken ct = default)
    {
        try
        {
            return await Q(@"select subname, oid, subenabled from pg_subscription where subdbid = (select oid from pg_database where datname = current_database()) order by subname",
                r => new DbObject(ObjectKind.Subscription, "", r.S(0), r.U(1)) { Detail = r.B(2) ? "enabled" : "disabled" }, ct);
        }
        catch (PostgresException) { return new(); } // needs superuser / pg_read_all_settings on some versions
    }

    public Task<List<DbObject>> ListForeignServersAsync(CancellationToken ct = default) => Q(@"
select s.srvname, s.oid, w.fdwname, pg_get_userbyid(s.srvowner) from pg_foreign_server s join pg_foreign_data_wrapper w on w.oid = s.srvfdw order by s.srvname",
        r => new DbObject(ObjectKind.ForeignServer, "", r.S(0), r.U(1)) { Detail = r.S(2), Owner = r.S(3) }, ct);

    public Task<List<DbObject>> ListForeignDataWrappersAsync(CancellationToken ct = default) => Q(@"
select fdwname, oid, pg_get_userbyid(fdwowner) from pg_foreign_data_wrapper order by fdwname",
        r => new DbObject(ObjectKind.ForeignDataWrapper, "", r.S(0), r.U(1)) { Owner = r.S(2) }, ct);

    public Task<List<DbObject>> ListLanguagesAsync(CancellationToken ct = default) => Q(@"
select lanname, oid, lanpltrusted from pg_language order by lanname",
        r => new DbObject(ObjectKind.Language, "", r.S(0), r.U(1)) { Detail = r.B(2) ? "trusted" : "untrusted" }, ct);

    public Task<List<DbObject>> ListCastsAsync(CancellationToken ct = default) => Q(@"
select format_type(castsource, null) || ' → ' || format_type(casttarget, null), c.oid,
       case castcontext when 'i' then 'implicit' when 'a' then 'assignment' else 'explicit' end
from pg_cast c where c.oid >= 16384 order by 1",
        r => new DbObject(ObjectKind.Cast, "", r.S(0), r.U(1)) { Detail = r.S(2) }, ct);

    // ---------------------------------------------------------------- schema level

    /// <summary>Tables, partitioned tables, views, materialized views and foreign tables in one round trip.</summary>
    public Task<List<DbObject>> ListRelationsAsync(string schema, CancellationToken ct = default) => Q(@"
select c.relname, c.oid, c.relkind::text, pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class'),
       case when c.reltuples < 0 then null else c.reltuples end, c.relispartition
from pg_class c join pg_namespace n on n.oid = c.relnamespace
where n.nspname = $1 and c.relkind in ('r','p','v','m','f') and not c.relispartition
order by c.relname", r =>
    {
        var kind = r.S(2) switch
        {
            "p" => ObjectKind.PartitionedTable, "v" => ObjectKind.View, "m" => ObjectKind.MaterializedView,
            "f" => ObjectKind.ForeignTable, _ => ObjectKind.Table,
        };
        return new DbObject(kind, schema, r.S(0), r.U(1)) { Owner = r.S(3), Comment = r.Str(4), EstimatedRows = r.D(5), IsPartition = r.B(6) };
    }, ct, schema);

    public Task<List<DbObject>> ListRoutinesAsync(string schema, CancellationToken ct = default) => Q(@"
select p.proname, p.oid, p.prokind::text, pg_get_function_identity_arguments(p.oid), pg_get_userbyid(p.proowner),
       obj_description(p.oid, 'pg_proc'), p.prorettype = 'trigger'::regtype or p.prorettype = 'event_trigger'::regtype,
       pg_get_function_result(p.oid), l.lanname
from pg_proc p join pg_namespace n on n.oid = p.pronamespace join pg_language l on l.oid = p.prolang
where n.nspname = $1
  and not exists (select 1 from pg_depend d where d.classid = 'pg_proc'::regclass and d.objid = p.oid and d.deptype = 'e')
order by p.proname, 4", r =>
    {
        var kind = r.S(2) switch
        {
            "p" => ObjectKind.Procedure, "a" => ObjectKind.Aggregate, "w" => ObjectKind.WindowFunction,
            _ => r.B(6) ? ObjectKind.TriggerFunction : ObjectKind.Function,
        };
        return new DbObject(kind, schema, r.S(0), r.U(1)) { Arguments = r.S(3), Owner = r.S(4), Comment = r.Str(5), Detail = $"{r.S(7)} · {r.S(8)}" };
    }, ct, schema);

    public Task<List<DbObject>> ListSequencesAsync(string schema, CancellationToken ct = default) => Q(@"
select c.relname, c.oid, pg_get_userbyid(c.relowner), obj_description(c.oid, 'pg_class'), format_type(s.seqtypid, null)
from pg_class c join pg_namespace n on n.oid = c.relnamespace join pg_sequence s on s.seqrelid = c.oid
where n.nspname = $1 and c.relkind = 'S' order by c.relname",
        r => new DbObject(ObjectKind.Sequence, schema, r.S(0), r.U(1)) { Owner = r.S(2), Comment = r.Str(3), Detail = r.S(4) }, ct, schema);

    public Task<List<DbObject>> ListTypesAsync(string schema, CancellationToken ct = default) => Q(@"
select t.typname, t.oid, t.typtype::text, pg_get_userbyid(t.typowner), obj_description(t.oid, 'pg_type'),
       case when t.typtype = 'd' then format_type(t.typbasetype, t.typtypmod) end
from pg_type t join pg_namespace n on n.oid = t.typnamespace
where n.nspname = $1
  and t.typtype in ('e','c','d','r','b','m')
  and (t.typrelid = 0 or (select c.relkind from pg_class c where c.oid = t.typrelid) = 'c')
  and not exists (select 1 from pg_type el where el.oid = t.typelem and el.typarray = t.oid)
  and not exists (select 1 from pg_depend d where d.classid = 'pg_type'::regclass and d.objid = t.oid and d.deptype = 'e')
  and t.typtype <> 'm'
order by t.typname", r =>
    {
        var kind = r.S(2) switch { "e" => ObjectKind.Enum, "c" => ObjectKind.Composite, "d" => ObjectKind.Domain, "r" => ObjectKind.Range, _ => ObjectKind.Type };
        return new DbObject(kind, schema, r.S(0), r.U(1)) { Owner = r.S(3), Comment = r.Str(4), Detail = r.Str(5) };
    }, ct, schema);

    public Task<List<DbObject>> ListCollationsAsync(string schema, CancellationToken ct = default) => Q(@"
select c.collname, c.oid, c.collprovider::text from pg_collation c join pg_namespace n on n.oid = c.collnamespace where n.nspname = $1 order by 1",
        r => new DbObject(ObjectKind.Collation, schema, r.S(0), r.U(1)) { Detail = r.S(2) switch { "i" => "icu", "c" => "libc", "b" => "builtin", _ => "default" } }, ct, schema);

    // ---------------------------------------------------------------- relation level

    public Task<List<ColumnInfo>> ListColumnsAsync(uint relOid, CancellationToken ct = default) => Q($@"
select a.attnum, a.attname, format_type(a.atttypid, a.atttypmod), a.atttypid, a.attnotnull,
       pg_get_expr(ad.adbin, ad.adrelid), a.attidentity::text, {(V >= 120000 ? "a.attgenerated::text" : "''")},
       case when a.attcollation <> t.typcollation then co.collname end,
       col_description(a.attrelid, a.attnum),
       exists (select 1 from pg_constraint k where k.conrelid = a.attrelid and k.contype = 'p' and a.attnum = any(k.conkey)),
       exists (select 1 from pg_constraint k where k.conrelid = a.attrelid and k.contype = 'f' and a.attnum = any(k.conkey)),
       case when t.typtype = 'e' then (select string_agg(e.enumlabel, ', ' order by e.enumsortorder) from pg_enum e where e.enumtypid = t.oid) end,
       case a.attstorage when 'p' then 'plain' when 'e' then 'external' when 'm' then 'main' when 'x' then 'extended' end,
       nullif(a.attstattarget, -1)
from pg_attribute a
join pg_type t on t.oid = a.atttypid
left join pg_attrdef ad on ad.adrelid = a.attrelid and ad.adnum = a.attnum
left join pg_collation co on co.oid = a.attcollation
where a.attrelid = $1 and a.attnum > 0 and not a.attisdropped
order by a.attnum", r => new ColumnInfo
    {
        Attnum = r.GetInt16(0), Name = r.S(1), DataType = r.S(2), TypeOid = r.U(3), NotNull = r.B(4), Default = r.Str(5),
        Identity = r.S(6), Generated = r.S(7), Collation = r.Str(8), Comment = r.Str(9), IsPrimaryKey = r.B(10), IsForeignKey = r.B(11),
        EnumValues = r.Str(12), Storage = r.Str(13), StatsTarget = r.IsDBNull(14) ? null : Convert.ToInt32(r.GetValue(14)),
    }, ct, relOid);

    public Task<List<IndexInfo>> ListIndexesAsync(uint relOid, CancellationToken ct = default) => Q(@"
select ic.relname, i.indexrelid, pg_get_indexdef(i.indexrelid), i.indisunique, i.indisprimary, i.indisvalid, am.amname,
       pg_relation_size(i.indexrelid),
       (select string_agg(pg_get_indexdef(i.indexrelid, k, true), ', ' order by k) from generate_series(1, i.indnkeyatts) k),
       obj_description(i.indexrelid, 'pg_class'),
       exists (select 1 from pg_constraint c where c.conindid = i.indexrelid and c.conrelid = i.indrelid),
       coalesce(s.idx_scan, 0)
from pg_index i join pg_class ic on ic.oid = i.indexrelid join pg_am am on am.oid = ic.relam
left join pg_stat_all_indexes s on s.indexrelid = i.indexrelid
where i.indrelid = $1 order by i.indisprimary desc, ic.relname",
        r => new IndexInfo(r.S(0), r.U(1), r.S(2), r.B(3), r.B(4), r.B(5), r.S(6), r.L(7), r.S(8), r.Str(9), r.B(10), r.L(11)), ct, relOid);

    public Task<List<ConstraintInfo>> ListConstraintsAsync(uint relOid, CancellationToken ct = default) => Q(@"
select c.conname, c.oid, c.contype::text, pg_get_constraintdef(c.oid, true),
       (select string_agg(a.attname, ', ' order by k.ord) from unnest(c.conkey) with ordinality k(n, ord) join pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n),
       case when c.confrelid <> 0 then c.confrelid::regclass::text end,
       (select string_agg(a.attname, ', ' order by k.ord) from unnest(c.confkey) with ordinality k(n, ord) join pg_attribute a on a.attrelid = c.confrelid and a.attnum = k.n),
       obj_description(c.oid, 'pg_constraint'), c.convalidated, c.condeferrable
from pg_constraint c where c.conrelid = $1 and c.contype <> 'n'
order by case c.contype when 'p' then 0 when 'u' then 1 when 'f' then 2 when 'c' then 3 else 4 end, c.conname",
        r => new ConstraintInfo(r.S(0), r.U(1), r.S(2)[0], r.S(3), r.S(4), r.Str(5), r.Str(6), r.Str(7), r.B(8), r.B(9)), ct, relOid);

    public Task<List<ConstraintInfo>> ListReferencingForeignKeysAsync(uint relOid, CancellationToken ct = default) => Q(@"
select c.conname, c.oid, c.contype::text, pg_get_constraintdef(c.oid, true),
       (select string_agg(a.attname, ', ' order by k.ord) from unnest(c.conkey) with ordinality k(n, ord) join pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n),
       c.conrelid::regclass::text,
       (select string_agg(a.attname, ', ' order by k.ord) from unnest(c.confkey) with ordinality k(n, ord) join pg_attribute a on a.attrelid = c.confrelid and a.attnum = k.n),
       obj_description(c.oid, 'pg_constraint'), c.convalidated, c.condeferrable
from pg_constraint c where c.confrelid = $1 and c.contype = 'f' order by 6, 1",
        r => new ConstraintInfo(r.S(0), r.U(1), 'f', r.S(3), r.S(4), r.Str(5), r.Str(6), r.Str(7), r.B(8), r.B(9)), ct, relOid);

    public Task<List<TriggerInfo>> ListTriggersAsync(uint relOid, CancellationToken ct = default) => Q(@"
select t.tgname, t.oid, pg_get_triggerdef(t.oid, true), t.tgenabled <> 'D', t.tgfoid::regproc::text,
       case when t.tgtype & 2 = 2 then 'BEFORE' when t.tgtype & 64 = 64 then 'INSTEAD OF' else 'AFTER' end,
       concat_ws(' OR ', case when t.tgtype & 4 = 4 then 'INSERT' end, case when t.tgtype & 8 = 8 then 'DELETE' end,
                 case when t.tgtype & 16 = 16 then 'UPDATE' end, case when t.tgtype & 32 = 32 then 'TRUNCATE' end),
       obj_description(t.oid, 'pg_trigger')
from pg_trigger t where t.tgrelid = $1 and not t.tgisinternal order by t.tgname",
        r => new TriggerInfo(r.S(0), r.U(1), r.S(2), r.B(3), r.S(4), r.S(5), r.S(6), r.Str(7)), ct, relOid);

    public Task<List<PolicyInfo>> ListPoliciesAsync(uint relOid, CancellationToken ct = default) => Q(@"
select p.polname,
       case p.polcmd when 'r' then 'SELECT' when 'a' then 'INSERT' when 'w' then 'UPDATE' when 'd' then 'DELETE' else 'ALL' end,
       p.polpermissive,
       case when p.polroles = '{0}' then 'PUBLIC' else (select string_agg(quote_ident(r.rolname), ', ') from pg_roles r where r.oid = any(p.polroles)) end,
       pg_get_expr(p.polqual, p.polrelid), pg_get_expr(p.polwithcheck, p.polrelid)
from pg_policy p where p.polrelid = $1 order by p.polname",
        r => new PolicyInfo(r.S(0), r.S(1), r.B(2), r.S(3), r.Str(4), r.Str(5)), ct, relOid);

    public Task<List<DbObject>> ListPartitionsAsync(uint relOid, CancellationToken ct = default) => Q(@"
select c.relname, c.oid, n.nspname, pg_get_expr(c.relpartbound, c.oid), c.relkind::text, case when c.reltuples < 0 then null else c.reltuples end
from pg_inherits i join pg_class c on c.oid = i.inhrelid join pg_namespace n on n.oid = c.relnamespace
where i.inhparent = $1 order by c.relname",
        r => new DbObject(r.S(4) == "p" ? ObjectKind.PartitionedTable : ObjectKind.Table, r.S(2), r.S(0), r.U(1)) { Detail = r.S(3), IsPartition = true, EstimatedRows = r.D(5) }, ct, relOid);

    /// <summary>
    /// Every partition below a partitioned table, at any depth, in tree order (parents before their children).
    /// Sub-partitioned partitions carry their own partition key.
    /// </summary>
    public Task<List<PartitionInfo>> ListPartitionTreeAsync(uint relOid, CancellationToken ct = default) => Q(@"
with recursive tree as (
  select i.inhrelid as relid, i.inhparent as parent, 1 as level, array[c.relname::text] as path
  from pg_inherits i join pg_class c on c.oid = i.inhrelid where i.inhparent = $1
  union all
  select i.inhrelid, i.inhparent, t.level + 1, t.path || c.relname::text
  from tree t join pg_inherits i on i.inhparent = t.relid join pg_class c on c.oid = i.inhrelid
)
select c.relname, n.nspname, t.level, p.relname, pg_get_expr(c.relpartbound, c.oid), c.relkind::text,
       case when c.reltuples < 0 then null else c.reltuples end, pg_total_relation_size(c.oid),
       case when c.relkind = 'p' then pg_get_partkeydef(c.oid) end, c.oid
from tree t join pg_class c on c.oid = t.relid join pg_namespace n on n.oid = c.relnamespace join pg_class p on p.oid = t.parent
order by t.path",
        r => new PartitionInfo(r.S(0), r.S(1), r.GetInt32(2), r.S(3), r.Str(4), r.S(5) == "p", r.D(6), r.GetInt64(7), r.Str(8), r.U(9)), ct, relOid);

    public Task<string?> PartitionKeyAsync(uint relOid, CancellationToken ct = default) =>
        WithConnAsync(c => Db.ScalarAsync<string>(c, "select pg_get_partkeydef($1)", ct, relOid), ct);

    public Task<List<DbObject>> ListRulesAsync(uint relOid, CancellationToken ct = default) => Q(@"
select r.rulename, r.oid, pg_get_ruledef(r.oid, true) from pg_rewrite r where r.ev_class = $1 and r.rulename <> '_RETURN' order by 1",
        r => new DbObject(ObjectKind.Rule, "", r.S(0), r.U(1)) { Detail = r.S(2) }, ct, relOid);

    public Task<List<DependencyInfo>> ListDependenciesAsync(uint classOidOfCatalog, uint objOid, CancellationToken ct = default) => Q(@"
select 'Depends on', coalesce(o.type, ''), coalesce(o.identity, d.refobjid::text),
       case d.deptype when 'n' then 'normal' when 'a' then 'auto' when 'i' then 'internal' when 'e' then 'extension' when 'p' then 'pin' when 'x' then 'auto-ext' else d.deptype::text end
from pg_depend d left join lateral pg_identify_object(d.refclassid, d.refobjid, d.refobjsubid) o on true
where d.classid = $1 and d.objid = $2 and d.deptype <> 'p'
union all
select 'Used by', coalesce(o.type, ''), coalesce(o.identity, d.objid::text),
       case d.deptype when 'n' then 'normal' when 'a' then 'auto' when 'i' then 'internal' when 'e' then 'extension' else d.deptype::text end
from pg_depend d left join lateral pg_identify_object(d.classid, d.objid, d.objsubid) o on true
where d.refclassid = $1 and d.refobjid = $2 and d.deptype <> 'p'
order by 1, 2, 3",
        r => new DependencyInfo(r.S(0), r.S(1), r.S(2), r.S(3)), ct, classOidOfCatalog, objOid);

    /// <summary>Objects that would be dropped by DROP ... CASCADE (direct normal dependents, including through views' rewrite rules).</summary>
    public Task<List<string>> ListDependentObjectsAsync(uint classOid, uint objOid, CancellationToken ct = default) => Q(@"
with recursive deps(classid, objid, depth) as (
  select d.classid, d.objid, 1 from pg_depend d where d.refclassid = $1 and d.refobjid = $2 and d.deptype in ('n')
  union
  select d.classid, d.objid, deps.depth + 1 from pg_depend d join deps on d.refclassid = deps.classid and d.refobjid = deps.objid
  where d.deptype in ('n') and deps.depth < 6
)
select distinct coalesce(case when o.type = 'rule' then (select 'view ' || ev_class::regclass::text from pg_rewrite where oid = deps.objid) end, o.type || ' ' || o.identity)
from deps cross join lateral pg_identify_object(deps.classid, deps.objid, 0) o
where o.type is not null and o.type not in ('type', 'default value') order by 1",
        r => r.S(0), ct, classOid, objOid);

    public Task<List<PrivilegeInfo>> ListTablePrivilegesAsync(uint relOid, CancellationToken ct = default) => Q(@"
select case when a.grantee = 0 then 'PUBLIC' else pg_get_userbyid(a.grantee) end, pg_get_userbyid(a.grantor), a.privilege_type, a.is_grantable, null::text
from pg_class c, aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) a where c.oid = $1
union all
select case when a.grantee = 0 then 'PUBLIC' else pg_get_userbyid(a.grantee) end, pg_get_userbyid(a.grantor), a.privilege_type, a.is_grantable, att.attname
from pg_attribute att, aclexplode(att.attacl) a where att.attrelid = $1 and att.attacl is not null
order by 1, 5 nulls first, 3",
        r => new PrivilegeInfo(r.S(0), r.S(1), r.S(2), r.B(3), r.Str(4)), ct, relOid);

    public Task<List<KeyValueRow>> GetTableStatsAsync(uint relOid, CancellationToken ct = default) => WithConnAsync(async c =>
    {
        var rows = new List<KeyValueRow>();
        await using var cmd = new NpgsqlCommand(@"
select pg_size_pretty(pg_total_relation_size(c.oid)) as ""Total size"",
       pg_size_pretty(pg_relation_size(c.oid)) as ""Table size"",
       pg_size_pretty(pg_indexes_size(c.oid)) as ""Indexes size"",
       pg_size_pretty(coalesce(pg_total_relation_size(nullif(c.reltoastrelid, 0)), 0)) as ""TOAST size"",
       case when c.reltuples < 0 then 'never analyzed' else to_char(c.reltuples, 'FM999,999,999,999') end as ""Estimated rows"",
       c.relpages as ""Pages"",
       s.seq_scan as ""Sequential scans"", s.seq_tup_read as ""Rows read by seq scans"", s.idx_scan as ""Index scans"",
       s.n_tup_ins as ""Rows inserted"", s.n_tup_upd as ""Rows updated"", s.n_tup_del as ""Rows deleted"", s.n_tup_hot_upd as ""HOT updates"",
       s.n_live_tup as ""Live rows"", s.n_dead_tup as ""Dead rows"",
       case when s.n_live_tup + s.n_dead_tup > 0 then round(100.0 * s.n_dead_tup / (s.n_live_tup + s.n_dead_tup), 1) || ' %' end as ""Dead rows %"",
       s.last_vacuum as ""Last vacuum"", s.last_autovacuum as ""Last autovacuum"", s.last_analyze as ""Last analyze"", s.last_autoanalyze as ""Last autoanalyze"",
       s.vacuum_count as ""Vacuum count"", s.autovacuum_count as ""Autovacuum count"", s.analyze_count as ""Analyze count"", s.autoanalyze_count as ""Autoanalyze count"",
       array_to_string(c.reloptions, ', ') as ""Storage options"",
       c.relpersistence as ""Persistence"", c.relrowsecurity as ""Row level security"", c.relforcerowsecurity as ""RLS forced""
from pg_class c left join pg_stat_all_tables s on s.relid = c.oid where c.oid = $1", c);
        cmd.Parameters.Add(new NpgsqlParameter { Value = relOid, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Oid });
        cmd.AllResultTypesAreUnknown = true;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (await r.ReadAsync(ct))
            for (int i = 0; i < r.FieldCount; i++) rows.Add(new KeyValueRow(r.GetName(i), r.IsDBNull(i) ? null : r.GetString(i)));
        return rows;
    }, ct);

    public async Task<long> ExactCountAsync(string qualifiedName, string? where, CancellationToken ct = default)
    {
        var sql = $"select count(*) from {qualifiedName}" + (string.IsNullOrWhiteSpace(where) ? "" : " where " + where);
        return await WithConnAsync(c => Db.ScalarAsync<long>(c, sql, ct), ct);
    }

    public Task<List<ForeignKeyLink>> ListForeignKeysAsync(CancellationToken ct = default) => Q(@"
select c.conrelid, array(select a.attname::text from unnest(c.conkey) with ordinality k(n, o) join pg_attribute a on a.attrelid = c.conrelid and a.attnum = k.n order by k.o),
       c.confrelid, n.nspname, t.relname,
       array(select a.attname::text from unnest(c.confkey) with ordinality k(n, o) join pg_attribute a on a.attrelid = c.confrelid and a.attnum = k.n order by k.o),
       c.conname
from pg_constraint c join pg_class t on t.oid = c.confrelid join pg_namespace n on n.oid = t.relnamespace
where c.contype = 'f'",
        r => new ForeignKeyLink(r.U(0), r.Arr(1), r.U(2), r.S(3), r.S(4), r.Arr(5), r.S(6)), ct);

    public Task<List<string>> ListPrimaryKeyColumnsAsync(uint relOid, CancellationToken ct = default) => Q(@"
select a.attname from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = any(i.indkey)
where i.indrelid = $1 and i.indisprimary order by array_position(i.indkey::int2[], a.attnum)",
        r => r.S(0), ct, relOid);

    /// <summary>Best unique key for row identity: primary key, else the smallest unique index without NULL-able columns.</summary>
    public async Task<List<string>> FindRowKeyAsync(uint relOid, CancellationToken ct = default)
    {
        var pk = await ListPrimaryKeyColumnsAsync(relOid, ct);
        if (pk.Count > 0) return pk;
        return (await Q(@"
select array(select a.attname::text from unnest(i.indkey) with ordinality k(n, o) join pg_attribute a on a.attrelid = i.indrelid and a.attnum = k.n order by k.o)
from pg_index i
where i.indrelid = $1 and i.indisunique and i.indisvalid and i.indpred is null and i.indexprs is null
  and not exists (select 1 from pg_attribute a where a.attrelid = i.indrelid and a.attnum = any(i.indkey) and not a.attnotnull)
order by i.indnatts limit 1", r => r.Arr(0), ct, relOid)).FirstOrDefault()?.ToList() ?? new List<string>();
    }

    public async Task<DbObject?> ResolveRelationAsync(uint oid, CancellationToken ct = default) => (await Q(@"
select c.relname, n.nspname, c.relkind::text from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.oid = $1",
        r => new DbObject(r.S(2) switch { "p" => ObjectKind.PartitionedTable, "v" => ObjectKind.View, "m" => ObjectKind.MaterializedView, "f" => ObjectKind.ForeignTable, _ => ObjectKind.Table }, r.S(1), r.S(0), oid), ct, oid)).FirstOrDefault();

    public async Task<DbObject?> ResolveRelationAsync(string schema, string name, CancellationToken ct = default) => (await Q(@"
select c.relname, n.nspname, c.relkind::text, c.oid from pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname = $1 and c.relname = $2",
        r => new DbObject(r.S(2) switch { "p" => ObjectKind.PartitionedTable, "v" => ObjectKind.View, "m" => ObjectKind.MaterializedView, "f" => ObjectKind.ForeignTable, "S" => ObjectKind.Sequence, _ => ObjectKind.Table }, r.S(1), r.S(0), r.U(3)), ct, schema, name)).FirstOrDefault();

    public static uint CatalogClassOid(ObjectKind kind) => kind switch
    {
        ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.View or ObjectKind.MaterializedView or ObjectKind.ForeignTable
            or ObjectKind.Sequence or ObjectKind.Index => 1259, // pg_class
        ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate or ObjectKind.WindowFunction or ObjectKind.TriggerFunction => 1255, // pg_proc
        ObjectKind.Type or ObjectKind.Domain or ObjectKind.Enum or ObjectKind.Composite or ObjectKind.Range => 1247, // pg_type
        ObjectKind.Schema => 2615,
        ObjectKind.Extension => 3079,
        ObjectKind.Constraint => 2606,
        ObjectKind.Trigger => 2620,
        ObjectKind.Collation => 3456,
        _ => 0,
    };
}
