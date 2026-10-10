using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using Material.Icons;

namespace DbMaster.App.ViewModels;

/// <summary>Builds the children of each explorer level from the catalog. Every loader runs on pooled connections.</summary>
public static class ExplorerLoaders
{
    private static ExplorerNode Obj(ExplorerNode parent, DbObject o, string? database = null, string? detail = null, bool expandable = false, Func<ExplorerNode, Task<List<ExplorerNode>>>? loader = null) =>
        new(parent.Owner, parent, NodeType.Object, parent.Profile, o.DisplayName, Icons.For(o.Kind), Icons.Tint(o.Kind))
        {
            Object = o,
            Database = database ?? parent.Database,
            SchemaName = string.IsNullOrEmpty(o.Schema) ? parent.SchemaName : o.Schema,
            Detail = detail,
            CanExpand = expandable,
            Loader = loader,
        };

    private static ExplorerNode Folder(ExplorerNode parent, string label, string kind, MaterialIconKind icon, int? count, Func<ExplorerNode, Task<List<ExplorerNode>>> loader, List<ExplorerNode>? preloaded = null, string? database = null) =>
        new(parent.Owner, parent, NodeType.Folder, parent.Profile, label, icon, Icons.Brush("#8A93A3"))
        {
            FolderKind = kind,
            Database = database ?? parent.Database,
            SchemaName = parent.SchemaName ?? (parent.Object?.Kind == ObjectKind.Schema ? parent.Object.Name : null),
            Detail = count?.ToString(),
            Loader = loader,
            Children = preloaded,
            IsDim = count == 0,
        };

    // ---------------------------------------------------------------- server

    public static async Task<List<ExplorerNode>> LoadServerAsync(ExplorerNode node)
    {
        var server = await AppServices.Servers.OpenAsync(node.Profile);
        if (server == null) return null!;
        node.IsConnected = true;
        node.Detail = $"PostgreSQL {server.ServerVersion.Major}.{server.ServerVersion.Minor}";
        var cat = new CatalogService(server, node.Profile.Database);
        var dbs = await cat.ListDatabasesAsync();
        var list = new List<ExplorerNode>();
        foreach (var d in dbs.Where(d => !d.IsTemplate && d.AllowConnections))
        {
            if (!node.Profile.ShowAllDatabases && d.Name != node.Profile.Database) continue;
            list.Add(new ExplorerNode(node.Owner, node, NodeType.Database, node.Profile, d.Name, MaterialIconKind.Database,
                d.Name == node.Profile.Database ? Icons.Brush("#4F8CFF") : Icons.Brush("#6B8BC9"))
            {
                Database = d.Name,
                Object = new DbObject(ObjectKind.Database, "", d.Name, d.Oid) { Owner = d.Owner, Comment = d.Comment },
                Loader = LoadDatabaseAsync,
                Detail = d.Name == node.Profile.Database ? "default" : null,
            });
        }
        list.Add(Folder(node, "Roles", "roles", MaterialIconKind.AccountMultiple, null, async n =>
            (await n.Catalog!.ListRolesAsync()).Where(r => n.Profile.ShowSystemObjects || !r.Name.StartsWith("pg_"))
                .Select(r => Obj(n, r, n.Profile.Database, r.Detail)).ToList(), database: node.Profile.Database));
        list.Add(Folder(node, "Tablespaces", "tablespaces", MaterialIconKind.Harddisk, null, async n =>
            (await n.Catalog!.ListTablespacesAsync()).Select(t => Obj(n, t, n.Profile.Database, t.Owner)).ToList(), database: node.Profile.Database));
        return list;
    }

    // ---------------------------------------------------------------- database

    public static async Task<List<ExplorerNode>> LoadDatabaseAsync(ExplorerNode node)
    {
        var cat = node.Catalog!;
        var schemasTask = cat.ListSchemasAsync(node.Profile.ShowSystemObjects);
        var extTask = cat.ListExtensionsAsync();
        await Task.WhenAll(schemasTask, extTask);
        _ = AppServices.Caches.GetAsync(node.Server!, node.Database!); // warm autocomplete in the background
        var list = new List<ExplorerNode>();
        foreach (var s in schemasTask.Result)
        {
            var n = Obj(node, s, detail: s.Name == "public" ? null : null, expandable: true, loader: LoadSchemaAsync);
            if (s.Name is "pg_catalog" or "information_schema") n.IsDim = true;
            list.Add(n);
        }
        list.Add(Folder(node, "Extensions", "extensions", MaterialIconKind.PuzzleOutline, extTask.Result.Count, n => Task.FromResult(extTask.Result.Select(e => Obj(n, e, detail: e.Detail)).ToList()),
            extTask.Result.Select(e => Obj(node, e, detail: e.Detail)).ToList()));
        list.Add(Folder(node, "Event triggers", "eventtriggers", MaterialIconKind.Bell, null, async n => (await n.Catalog!.ListEventTriggersAsync()).Select(e => Obj(n, e, detail: e.Detail)).ToList()));
        list.Add(Folder(node, "Publications", "publications", MaterialIconKind.Upload, null, async n => (await n.Catalog!.ListPublicationsAsync()).Select(e => Obj(n, e, detail: e.Detail)).ToList()));
        list.Add(Folder(node, "Subscriptions", "subscriptions", MaterialIconKind.Download, null, async n => (await n.Catalog!.ListSubscriptionsAsync()).Select(e => Obj(n, e, detail: e.Detail)).ToList()));
        list.Add(Folder(node, "Foreign servers", "fservers", MaterialIconKind.Lan, null, async n => (await n.Catalog!.ListForeignServersAsync()).Select(e => Obj(n, e, detail: e.Detail)).ToList()));
        list.Add(Folder(node, "Foreign data wrappers", "fdws", MaterialIconKind.Web, null, async n => (await n.Catalog!.ListForeignDataWrappersAsync()).Select(e => Obj(n, e)).ToList()));
        list.Add(Folder(node, "Languages", "languages", MaterialIconKind.Translate, null, async n => (await n.Catalog!.ListLanguagesAsync()).Select(e => Obj(n, e, detail: e.Detail)).ToList()));
        list.Add(Folder(node, "Casts", "casts", MaterialIconKind.SwapHorizontal, null, async n => (await n.Catalog!.ListCastsAsync()).Select(e => Obj(n, e, detail: e.Detail)).ToList()));
        // Fix up children's parent links for preloaded extension nodes.
        var extFolder = list.Single(x => x.FolderKind == "extensions");
        extFolder.Children = extTask.Result.Select(e => Obj(extFolder, e, detail: e.Detail)).ToList();
        return list;
    }

    // ---------------------------------------------------------------- schema

    public static async Task<List<ExplorerNode>> LoadSchemaAsync(ExplorerNode node)
    {
        var cat = node.Catalog!;
        var schema = node.Object!.Name;
        var relTask = cat.ListRelationsAsync(schema);
        var fnTask = cat.ListRoutinesAsync(schema);
        var seqTask = cat.ListSequencesAsync(schema);
        var typeTask = cat.ListTypesAsync(schema);
        await Task.WhenAll(relTask, fnTask, seqTask, typeTask);
        var list = new List<ExplorerNode>();

        void Add(string label, string kind, MaterialIconKind icon, IEnumerable<DbObject> items, bool always, Func<ExplorerNode, DbObject, ExplorerNode> make)
        {
            var arr = items.ToList();
            if (arr.Count == 0 && !always) return;
            var f = Folder(node, label, kind, icon, arr.Count, n => Task.FromResult(arr.Select(o => make(n, o)).ToList()));
            f.Children = arr.Select(o => make(f, o)).ToList();
            list.Add(f);
        }

        var rels = relTask.Result;
        Add("Tables", "tables", MaterialIconKind.TableLarge, rels.Where(r => r.Kind is ObjectKind.Table or ObjectKind.PartitionedTable), true, (p, o) => RelationNode(p, o));
        Add("Views", "views", MaterialIconKind.TableEye, rels.Where(r => r.Kind == ObjectKind.View), true, (p, o) => RelationNode(p, o));
        Add("Materialized views", "matviews", MaterialIconKind.TableRefresh, rels.Where(r => r.Kind == ObjectKind.MaterializedView), false, (p, o) => RelationNode(p, o));
        Add("Foreign tables", "foreign", MaterialIconKind.TableArrowRight, rels.Where(r => r.Kind == ObjectKind.ForeignTable), false, (p, o) => RelationNode(p, o));
        var fns = fnTask.Result;
        Add("Functions", "functions", MaterialIconKind.FunctionVariant, fns.Where(f => f.Kind is ObjectKind.Function or ObjectKind.WindowFunction), true, (p, o) => Obj(p, o, detail: Short(o.Detail)));
        Add("Procedures", "procedures", MaterialIconKind.CodeBraces, fns.Where(f => f.Kind == ObjectKind.Procedure), false, (p, o) => Obj(p, o));
        Add("Trigger functions", "triggerfunctions", MaterialIconKind.LightningBolt, fns.Where(f => f.Kind == ObjectKind.TriggerFunction), false, (p, o) => Obj(p, o));
        Add("Aggregates", "aggregates", MaterialIconKind.Sigma, fns.Where(f => f.Kind == ObjectKind.Aggregate), false, (p, o) => Obj(p, o));
        Add("Sequences", "sequences", MaterialIconKind.FormatListNumbered, seqTask.Result, false, (p, o) => Obj(p, o, detail: o.Detail));
        Add("Types", "types", MaterialIconKind.Shape, typeTask.Result, false, (p, o) => Obj(p, o, detail: o.Kind == ObjectKind.Domain ? o.Detail : o.Kind.ToString().ToLowerInvariant()));
        return list;
    }

    private static string? Short(string? s) => s == null ? null : s.Length > 40 ? s[..40] + "…" : s;

    public static ExplorerNode RelationNode(ExplorerNode parent, DbObject o)
    {
        string? detail = o.EstimatedRows is double r && o.Kind is ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.MaterializedView ? FormatCount(r) : null;
        if (o.Kind == ObjectKind.PartitionedTable) detail = "partitioned" + (detail != null ? " · " + detail : "");
        return Obj(parent, o, detail: detail, expandable: true, loader: LoadRelationAsync);
    }

    public static string FormatCount(double r) => r switch
    {
        >= 1_000_000_000 => $"{r / 1_000_000_000:0.#}B",
        >= 1_000_000 => $"{r / 1_000_000:0.#}M",
        >= 10_000 => $"{r / 1_000:0}K",
        _ => ((long)r).ToString("N0"),
    };

    // ---------------------------------------------------------------- relation

    public static async Task<List<ExplorerNode>> LoadRelationAsync(ExplorerNode node)
    {
        var cat = node.Catalog!;
        var o = node.Object!;
        var colsTask = cat.ListColumnsAsync(o.Oid);
        var idxTask = cat.ListIndexesAsync(o.Oid);
        var conTask = o.IsTableLike ? cat.ListConstraintsAsync(o.Oid) : Task.FromResult(new List<ConstraintInfo>());
        var trgTask = cat.ListTriggersAsync(o.Oid);
        var partTask = o.Kind == ObjectKind.PartitionedTable ? cat.ListPartitionsAsync(o.Oid) : Task.FromResult(new List<DbObject>());
        var polTask = o.IsTableLike ? cat.ListPoliciesAsync(o.Oid) : Task.FromResult(new List<PolicyInfo>());
        await Task.WhenAll(colsTask, idxTask, conTask, trgTask, partTask, polTask);
        var list = new List<ExplorerNode>();
        bool partitioned = partTask.Result.Count > 0;

        ExplorerNode F(string label, string kind, MaterialIconKind icon, Func<ExplorerNode, List<ExplorerNode>> Make)
        {
            var f = Folder(node, label, kind, icon, null, n => Task.FromResult(Make(n)));
            f.Children = Make(f);
            f.Detail = f.Children.Count.ToString();
            return f;
        }

        // partitions first on a partitioned table: they are what you usually come for. Sub-partitioned
        // partitions expand to their own Partitions folder, so the whole hierarchy is browsable.
        if (partitioned)
            list.Add(F("Partitions", "partitions", MaterialIconKind.Layers, f => partTask.Result.Select(p =>
                RelationNode(f, p).WithDetail(p.Detail + (p.Kind == ObjectKind.PartitionedTable ? " · sub-partitioned" : ""))).ToList()));
        list.Add(F("Columns", "columns", MaterialIconKind.TableColumn, f => colsTask.Result.Select(c =>
        {
            var n = new ExplorerNode(f.Owner, f, NodeType.Object, f.Profile, c.Name, c.IsPrimaryKey ? MaterialIconKind.Key : c.IsForeignKey ? MaterialIconKind.KeyLink : MaterialIconKind.TableColumn,
                c.IsPrimaryKey ? Icons.Brush("#E5B53A") : c.IsForeignKey ? Icons.Brush("#4F8CFF") : Icons.Brush("#8B7CF6"))
            {
                Object = new DbObject(ObjectKind.Column, o.Schema, c.Name, 0) { ParentName = o.Name, ParentOid = o.Oid, Comment = c.Comment },
                Database = f.Database, SchemaName = o.Schema,
                Detail = c.DataType + (c.NotNull ? " · not null" : "") + (c.Identity != "" ? " · identity" : c.Generated != "" ? " · generated" : ""),
                CanExpand = false,
            };
            return n;
        }).ToList()));
        if (idxTask.Result.Count > 0)
            list.Add(F("Indexes", "indexes", MaterialIconKind.SortAscending, f => idxTask.Result.Select(i => Obj(f, new DbObject(ObjectKind.Index, o.Schema, i.Name, i.Oid) { ParentName = o.Name, ParentOid = o.Oid, Detail = i.Definition, Comment = i.Comment },
                detail: (i.IsPrimary ? "primary · " : i.IsUnique ? "unique · " : "") + i.Method + (i.IsValid ? "" : " · INVALID"))).ToList()));
        if (conTask.Result.Count > 0)
            list.Add(F("Constraints", "constraints", MaterialIconKind.KeyLink, f => conTask.Result.Select(k => Obj(f, new DbObject(ObjectKind.Constraint, o.Schema, k.Name, k.Oid) { ParentName = o.Name, ParentOid = o.Oid, Detail = k.Definition, Comment = k.Comment },
                detail: k.TypeName.ToLowerInvariant() + (k.Type == 'f' ? " → " + k.RefTable : ""))).ToList()));
        if (trgTask.Result.Count > 0)
            list.Add(F("Triggers", "triggers", MaterialIconKind.LightningBolt, f => trgTask.Result.Select(t => Obj(f, new DbObject(ObjectKind.Trigger, o.Schema, t.Name, t.Oid) { ParentName = o.Name, ParentOid = o.Oid, Detail = t.Definition },
                detail: $"{t.Timing.ToLowerInvariant()} {t.Events.ToLowerInvariant()}" + (t.Enabled ? "" : " · disabled"))).ToList()));
        if (polTask.Result.Count > 0)
            list.Add(F("Policies", "policies", MaterialIconKind.ShieldLock, f => polTask.Result.Select(p => Obj(f, new DbObject(ObjectKind.Policy, o.Schema, p.Name, 0) { ParentName = o.Name, ParentOid = o.Oid },
                detail: p.Command.ToLowerInvariant() + (p.Permissive ? "" : " · restrictive"))).ToList()));
        return list;
    }

    private static ExplorerNode WithDetail(this ExplorerNode n, string? d) { n.Detail = d; return n; }
}
