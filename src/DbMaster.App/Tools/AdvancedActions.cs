using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Sql;
using Material.Icons;

namespace DbMaster.App.Tools;

/// <summary>Phase 5 registration: visual EXPLAIN, ER diagrams, compare tools, query builder, notifications, mock data,
/// large objects, partitions and foreign data.</summary>
public static class AdvancedActions
{
    public static void Register()
    {
        ViewLocator.Register<ExplainDocumentViewModel>(() => new ExplainView());
        ViewLocator.Register<ErDiagramViewModel>(() => new ErDiagramView());
        ViewLocator.Register<SchemaCompareViewModel>(() => new SchemaCompareView());
        ViewLocator.Register<DataCompareViewModel>(() => new DataCompareView());
        ViewLocator.Register<QueryBuilderViewModel>(() => new QueryBuilderView());
        ViewLocator.Register<NotifyConsoleViewModel>(() => new NotifyConsoleView());
        ViewLocator.Register<MockDataViewModel>(() => new MockDataView());
        ViewLocator.Register<LargeObjectsViewModel>(() => new LargeObjectsView());

        MainViewModel.ExplainHandler = OpenExplainAsync;
        ExplorerActions.Extensions.Add(Build);

        Views.MainWindow.ToolbarExtensions.Add(new ToolbarItem { Icon = MaterialIconKind.Graph, Tip = "ER diagram", Click = m => _ = OpenErAsync(m, m.CurrentTarget(), SchemaFor(m)) });
        Views.MainWindow.ToolbarExtensions.Add(new ToolbarItem { Icon = MaterialIconKind.VectorLink, Tip = "Query builder", Click = m => _ = OpenQueryBuilderAsync(m, m.CurrentTarget(), SchemaFor(m)) });
        CommandPaletteViewModel.CommandProviders.Add(main => new[]
        {
            new PaletteItem("ER diagram", "Entity relationship diagram of the current schema", MaterialIconKind.Graph, () => OpenErAsync(main, main.CurrentTarget(), SchemaFor(main))) with { Menu = "Tools" },
            new PaletteItem("Query builder", "Build a SELECT visually", MaterialIconKind.VectorLink, () => OpenQueryBuilderAsync(main, main.CurrentTarget(), SchemaFor(main))) with { Menu = "Tools" },
            new PaletteItem("Schema compare", "Diff two databases and generate a migration", MaterialIconKind.CompareHorizontal, () => { OpenSchemaCompare(main, main.CurrentTarget()); return Task.CompletedTask; }) with { Menu = "Tools" },
            new PaletteItem("Data compare", "Diff the rows of two tables and synchronize them", MaterialIconKind.TableEye, () => { OpenDataCompare(main, main.CurrentTarget(), null); return Task.CompletedTask; }) with { Menu = "Tools" },
            new PaletteItem("Notifications console", "LISTEN / NOTIFY", MaterialIconKind.BellRingOutline, () => OpenNotifyAsync(main, main.CurrentTarget())) with { Menu = "Tools" },
            new PaletteItem("Large objects", "Browse, import and export large objects", MaterialIconKind.FileCabinet, () => OpenLargeObjectsAsync(main, main.CurrentTarget())) with { Menu = "Tools" },
        });
    }

    private static string SchemaFor(MainViewModel m)
    {
        var n = m.Explorer.Selected;
        var schema = n?.SchemaName ?? (n?.Object is { Kind: ObjectKind.Schema } s ? s.Name : n?.Object?.Schema);
        return string.IsNullOrEmpty(schema) ? "public" : schema;
    }

    private static async Task<bool> NeedTarget(DbTarget? t, string title)
    {
        if (t != null) return true;
        await Dialogs.InfoAsync(title, "Select a connected database first.");
        return false;
    }

    // ------------------------------------------------------------------ openers

    public static async Task OpenExplainAsync(MainViewModel main, QueryDocumentViewModel q, string sql, bool analyze)
    {
        DbTarget? t = q.Profile != null && q.Server != null && q.Database != null ? new DbTarget(q.Profile, q.Server, q.Database) : null;
        var doc = main.Add(new ExplainDocumentViewModel(q, t, sql));
        await doc.RunAsync(analyze);
    }

    public static async Task OpenErAsync(MainViewModel main, DbTarget? t, string schema, DbObject? focus = null)
    {
        if (!await NeedTarget(t, "ER diagram")) return;
        var vm = main.Add(new ErDiagramViewModel(t!, focus?.Schema ?? schema, focus != null ? new[] { focus.Oid } : null, focus?.Name));
        await vm.LoadAsync();
    }

    public static async Task OpenQueryBuilderAsync(MainViewModel main, DbTarget? t, string schema, DbObject? start = null)
    {
        if (!await NeedTarget(t, "Query builder")) return;
        var vm = main.Add(new QueryBuilderViewModel(t!, start?.Schema ?? schema));
        await vm.InitAsync();
        if (start != null) await vm.AddTableAsync(start);
    }

    public static void OpenSchemaCompare(MainViewModel main, DbTarget? t) => main.Add(new SchemaCompareViewModel(t));

    public static void OpenDataCompare(MainViewModel main, DbTarget? t, DbObject? table) => main.Add(new DataCompareViewModel(t, table?.Schema, table?.Name));

    public static async Task OpenNotifyAsync(MainViewModel main, DbTarget? t)
    {
        if (!await NeedTarget(t, "Notifications")) return;
        var vm = main.Add(new NotifyConsoleViewModel(t!));
        await vm.StartAsync();
    }

    public static async Task OpenLargeObjectsAsync(MainViewModel main, DbTarget? t)
    {
        if (!await NeedTarget(t, "Large objects")) return;
        var vm = main.Add(new LargeObjectsViewModel(t!));
        await vm.LoadAsync();
    }

    public static async Task OpenMockDataAsync(MainViewModel main, DbTarget t, DbObject table)
    {
        var vm = main.Add(new MockDataViewModel(t, table));
        await vm.LoadAsync();
    }

    // ------------------------------------------------------------------ explorer menus

    private static IEnumerable<MenuAction> Build(ExplorerNode node, MainViewModel main)
    {
        var t = node.Target;
        if (t == null) yield break;
        var o = node.Object;
        if (node.Type == NodeType.Database)
        {
            yield return MenuAction.Sub("Tools", MaterialIconKind.Toolbox,
                new("ER diagram", () => OpenErAsync(main, t, "public"), MaterialIconKind.Graph),
                new("Query builder", () => OpenQueryBuilderAsync(main, t, "public"), MaterialIconKind.VectorLink),
                new("Schema compare…", () => { OpenSchemaCompare(main, t); return Task.CompletedTask; }, MaterialIconKind.CompareHorizontal),
                new("Data compare…", () => { OpenDataCompare(main, t, null); return Task.CompletedTask; }, MaterialIconKind.TableEye),
                new("Notifications (LISTEN / NOTIFY)", () => OpenNotifyAsync(main, t), MaterialIconKind.BellRingOutline),
                new("Large objects", () => OpenLargeObjectsAsync(main, t), MaterialIconKind.FileCabinet));
            yield return MenuAction.Sub("Foreign data", MaterialIconKind.Web,
                new("Create foreign server…", () => CreateServerAsync(main, node, t), MaterialIconKind.ServerPlus),
                new("Create user mapping…", () => UserMappingAsync(main, node, t), MaterialIconKind.AccountKey),
                new("Import foreign schema…", () => ImportForeignSchemaAsync(main, node, t), MaterialIconKind.DatabaseImport));
            yield break;
        }
        if (o == null) yield break;
        if (o.Kind == ObjectKind.Schema)
        {
            yield return MenuAction.Sub("Tools", MaterialIconKind.Toolbox,
                new("ER diagram", () => OpenErAsync(main, t, o.Name), MaterialIconKind.Graph),
                new("Query builder", () => OpenQueryBuilderAsync(main, t, o.Name), MaterialIconKind.VectorLink),
                new("Schema compare…", () => { OpenSchemaCompare(main, t); return Task.CompletedTask; }, MaterialIconKind.CompareHorizontal),
                new("Import foreign schema here…", () => ImportForeignSchemaAsync(main, node, t, o.Name), MaterialIconKind.DatabaseImport));
            yield break;
        }
        if (o.IsRelation)
        {
            var items = new List<MenuAction>
            {
                new("ER diagram (with neighbours)", () => OpenErAsync(main, t, o.Schema, o), MaterialIconKind.Graph),
                new("Query builder", () => OpenQueryBuilderAsync(main, t, o.Schema, o), MaterialIconKind.VectorLink),
            };
            if (o.IsTableLike || o.Kind is ObjectKind.View or ObjectKind.MaterializedView)
                items.Add(new("Compare data with…", () => { OpenDataCompare(main, t, o); return Task.CompletedTask; }, MaterialIconKind.TableEye));
            if (o.Kind is ObjectKind.Table or ObjectKind.ForeignTable)
                items.Add(new("Generate mock data…", () => OpenMockDataAsync(main, t, o), MaterialIconKind.Creation));
            yield return MenuAction.Sub("Tools", MaterialIconKind.Toolbox, items.ToArray());

            if (o.Kind == ObjectKind.PartitionedTable)
                yield return MenuAction.Sub("Partitions", MaterialIconKind.Layers,
                    new("Create partition…", () => CreatePartitionAsync(main, node, t, o), MaterialIconKind.LayersPlus),
                    new("Create monthly partitions…", () => MonthlyPartitionsAsync(main, node, t, o), MaterialIconKind.CalendarRange),
                    new("Attach existing table…", () => AttachAsync(main, node, t, o), MaterialIconKind.LinkVariantPlus));
            if (o.IsPartition)
                yield return new("Detach partition…", () => DetachAsync(main, node, t, o), MaterialIconKind.LinkVariantOff);
        }
    }

    // ------------------------------------------------------------------ partition forms

    private static async Task<string> PartKeyAsync(DbTarget t, uint oid) =>
        await new CatalogService(t.Server, t.Database).WithConnAsync(c => Db.ScalarAsync<string>(c, "select pg_get_partkeydef($1)", default, oid)) ?? "";

    private static string BoundOf(FormValues v) => PartitionSql.Bound(
        Enum.TryParse<PartitionBoundKind>(v.S("kind"), out var k) ? k : PartitionBoundKind.Range,
        v.S("from"), v.S("to"), v.S("in"), v.Int("modulus", 4), v.Int("remainder", 0));

    private static List<FormField> BoundFields(string key)
    {
        var strategy = key.Split(' ')[0].ToUpperInvariant();
        var initial = strategy switch { "LIST" => "List", "HASH" => "Hash", _ => "Range" };
        return new List<FormField>
        {
            new InfoField("key", $"Partition key: {key}"),
            new ChoiceField("kind", "Bound", new[] { "Range", "List", "Hash", "Default" }, initial),
            new TextField("from", "From (inclusive)") { Placeholder = "'2026-01-01' or 100 or MINVALUE", VisibleWhen = v => v.S("kind") == "Range" },
            new TextField("to", "To (exclusive)") { Placeholder = "'2026-02-01' or 200 or MAXVALUE", VisibleWhen = v => v.S("kind") == "Range" },
            new TextField("in", "Values") { Placeholder = "'north', 'south'", VisibleWhen = v => v.S("kind") == "List" },
            new TextField("modulus", "Modulus", "4") { VisibleWhen = v => v.S("kind") == "Hash" },
            new TextField("remainder", "Remainder", "0") { VisibleWhen = v => v.S("kind") == "Hash" },
        };
    }

    public static async Task<bool> CreatePartitionAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject parent)
    {
        var key = await PartKeyAsync(t, parent.Oid);
        var count = (await new CatalogService(t.Server, t.Database).ListPartitionsAsync(parent.Oid)).Count;
        var fields = new List<FormField> { new TextField("name", "Name", $"{parent.Name}_p{count + 1}") { Required = true } };
        fields.AddRange(BoundFields(key));
        fields.Add(new TextField("sub", "Sub-partition by") { Placeholder = "optional, e.g. HASH (id)" });
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create partition", Subtitle = parent.QualifiedName, Target = t, Fields = fields,
            BuildSql = v => PartitionSql.CreatePartition(parent.QualifiedName, parent.Schema, v.S("name"), BoundOf(v), v.N("sub")),
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node),
        });
    }

    public static async Task<bool> MonthlyPartitionsAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject parent)
    {
        var key = await PartKeyAsync(t, parent.Oid);
        var start = DateTime.Today;
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create monthly partitions", Subtitle = parent.QualifiedName, Target = t,
            Fields =
            {
                new InfoField("key", $"Partition key: {key}. Works for RANGE partitioning on a date or timestamp column."),
                new TextField("start", "First month", start.ToString("yyyy-MM")) { Placeholder = "yyyy-mm", Required = true },
                new TextField("months", "Number of months", "12") { Required = true },
                new TextField("base", "Name prefix", parent.Name) { Required = true },
            },
            Validate = v => DateOnly.TryParseExact(v.S("start") + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) ? null : "First month must look like 2026-01.",
            BuildSql = v =>
            {
                if (!DateOnly.TryParseExact(v.S("start") + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) return "-- Enter the first month as yyyy-mm";
                return string.Join("\n\n", PartitionSql.MonthlyPartitions(parent.QualifiedName, parent.Schema, v.S("base"), d, Math.Clamp(v.Int("months", 12), 1, 240)));
            },
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node),
        });
    }

    public static async Task<bool> AttachAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject parent)
    {
        var key = await PartKeyAsync(t, parent.Oid);
        var cache = await AppServices.Caches.GetAsync(t.Server, t.Database);
        var tables = cache.Relations.Where(r => r.Kind is 'r' && r.Schema is not ("pg_catalog" or "information_schema")).Select(r => Ident.Qualified(r.Schema, r.Name)).Where(n => n != parent.QualifiedName).OrderBy(x => x).ToList();
        var fields = new List<FormField> { new ChoiceField("table", "Table to attach", tables) { Editable = true } };
        fields.AddRange(BoundFields(key));
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Attach partition", Subtitle = parent.QualifiedName, Target = t, Fields = fields,
            BuildSql = v => PartitionSql.Attach(parent.QualifiedName, v.S("table"), BoundOf(v)),
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node),
        });
    }

    public static async Task<bool> DetachAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject part)
    {
        var parent = await new CatalogService(t.Server, t.Database).WithConnAsync(c => Db.ScalarAsync<string>(c, "select inhparent::regclass::text from pg_inherits where inhrelid = $1", default, part.Oid));
        if (parent == null) { await Dialogs.InfoAsync("Detach partition", "This table is not attached to a partitioned table."); return false; }
        var canConcurrent = t.Server.ServerVersionNum >= 140000;
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Detach partition", Subtitle = part.QualifiedName, Target = t, Danger = true, ExecuteText = "Detach",
            Fields =
            {
                new InfoField("info", $"The table stays in place with its data; it just stops being part of {parent}."),
                new CheckField("concurrently", "Concurrently (no exclusive lock on the parent; cannot run in a transaction)") { VisibleWhen = _ => canConcurrent },
            },
            BuildSql = v => PartitionSql.Detach(parent, part.QualifiedName, v.B("concurrently")),
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node.Parent ?? node),
        });
    }

    // ------------------------------------------------------------------ foreign data forms

    public static async Task<bool> CreateServerAsync(MainViewModel main, ExplorerNode node, DbTarget t)
    {
        var cat = new CatalogService(t.Server, t.Database);
        var wrappers = (await cat.ListForeignDataWrappersAsync()).Select(w => w.Name).ToList();
        var available = await cat.WithConnAsync(c => Db.QueryAsync(c, "select name from pg_available_extensions where name in ('postgres_fdw','file_fdw') and installed_version is null", r => r.S(0), default));
        var choices = wrappers.Concat(available).Distinct().ToList();
        if (choices.Count == 0) choices.Add("postgres_fdw");
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create foreign server", Target = t,
            Fields =
            {
                new TextField("name", "Server name", "remote_pg") { Required = true },
                new ChoiceField("fdw", "Wrapper", choices, choices.Contains("postgres_fdw") ? "postgres_fdw" : choices[0]) { Editable = true },
                new InfoField("ext", "The wrapper extension is not installed yet; it will be created first.", true) { VisibleWhen = v => !wrappers.Contains(v.S("fdw")) },
                new TextField("host", "Host") { VisibleWhen = v => v.S("fdw") == "postgres_fdw" },
                new TextField("port", "Port", "5432") { VisibleWhen = v => v.S("fdw") == "postgres_fdw" },
                new TextField("dbname", "Database") { VisibleWhen = v => v.S("fdw") == "postgres_fdw" },
                new TextField("options", "Other options") { Placeholder = "key=value, key2=value2" },
            },
            BuildSql = v =>
            {
                var opts = new List<KeyValuePair<string, string>> { new("host", v.S("host")), new("port", v.S("port")), new("dbname", v.S("dbname")) };
                if (v.S("fdw") != "postgres_fdw") opts.Clear();
                opts.AddRange(ParseOptions(v.S("options")));
                var sql = PartitionSql.CreateServer(v.S("name"), v.S("fdw"), opts);
                return wrappers.Contains(v.S("fdw")) ? sql : $"CREATE EXTENSION IF NOT EXISTS {Ident.Quote(v.S("fdw"))};\n\n{sql}";
            },
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node),
        });
    }

    public static async Task<bool> UserMappingAsync(MainViewModel main, ExplorerNode node, DbTarget t)
    {
        var cat = new CatalogService(t.Server, t.Database);
        var servers = (await cat.ListForeignServersAsync()).Select(s => s.Name).ToList();
        if (servers.Count == 0) { await Dialogs.InfoAsync("User mapping", "Create a foreign server first."); return false; }
        var roles = new[] { "CURRENT_USER", "PUBLIC" }.Concat((await cat.ListRolesAsync()).Select(r => r.Name).Where(n => !n.StartsWith("pg_"))).ToList();
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create user mapping", Target = t,
            Fields =
            {
                new ChoiceField("server", "Server", servers),
                new ChoiceField("user", "Local user", roles, "CURRENT_USER") { Editable = true },
                new TextField("ruser", "Remote user"),
                new TextField("rpass", "Remote password") { Password = true },
                new TextField("options", "Other options") { Placeholder = "key=value, …" },
            },
            BuildSql = v =>
            {
                var opts = new List<KeyValuePair<string, string>> { new("user", v.S("ruser")), new("password", v.S("rpass")) };
                opts.AddRange(ParseOptions(v.S("options")));
                return PartitionSql.CreateUserMapping(v.S("user"), v.S("server"), opts);
            },
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node),
        });
    }

    public static async Task<bool> ImportForeignSchemaAsync(MainViewModel main, ExplorerNode node, DbTarget t, string? localSchema = null)
    {
        var cat = new CatalogService(t.Server, t.Database);
        var servers = (await cat.ListForeignServersAsync()).Select(s => s.Name).ToList();
        if (servers.Count == 0) { await Dialogs.InfoAsync("Import foreign schema", "Create a foreign server and a user mapping first."); return false; }
        var schemas = (await cat.ListSchemasAsync(false)).Select(s => s.Name).ToList();
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Import foreign schema", Target = t,
            Fields =
            {
                new ChoiceField("server", "Server", servers),
                new TextField("remote", "Remote schema", "public") { Required = true },
                new ChoiceField("local", "Into local schema", schemas, localSchema ?? "public") { Editable = true },
                new ChoiceField("mode", "Tables", new[] { "All", "Only these", "All except" }, "All"),
                new TextField("list", "Table names") { Placeholder = "orders, customers", VisibleWhen = v => v.S("mode") != "All" },
            },
            BuildSql = v =>
            {
                var list = v.S("mode") == "All" ? null : v.S("list").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                return PartitionSql.ImportForeignSchema(v.S("remote"), v.S("server"), v.S("local"), list, v.S("mode") == "All except");
            },
            AfterSuccess = _ => DdlActions.RefreshOwnerAsync(main, node),
        });
    }

    private static IEnumerable<KeyValuePair<string, string>> ParseOptions(string s) =>
        s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Select(p => p.Split('=', 2, StringSplitOptions.TrimEntries))
         .Where(p => p.Length == 2 && p[0].Length > 0)
         .Select(p => new KeyValuePair<string, string>(p[0], p[1]));
}
