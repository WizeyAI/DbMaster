using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.Tools;
using DbMaster.App.ViewModels;
using DbMaster.Core.Admin;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class AdvancedUiTests
{
    private static async Task<(MainViewModel vm, Avalonia.Controls.Window w, ExplorerNode shop, DbTarget t)> Boot(ThemeVariant theme)
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(theme);
        var root = vm.Explorer.Roots.Single(r => r.Profile.Id == profile!.Id);
        await vm.Explorer.ExpandAsync(root);
        var db = root.Children!.First(c => c.Type == NodeType.Database && c.Database == profile!.Database);
        await vm.Explorer.ExpandAsync(db);
        var shop = db.Children!.First(c => c.Object?.Name == "shop");
        return (vm, w, shop, shop.Target!);
    }

    private static async Task Exec(DbTarget t, string sql, string? database = null)
    {
        await using var c = await t.Server.OpenConnectionAsync(database ?? t.Database);
        foreach (var st in DbMaster.Core.Sql.SqlSplitter.Split(sql))
            await new NpgsqlCommand(st.Text, c).ExecuteNonQueryAsync();
    }

    private static async Task<T> Scalar<T>(DbTarget t, string sql)
    {
        await using var c = await t.Server.OpenConnectionAsync(t.Database);
        return (T)Convert.ChangeType((await new NpgsqlCommand(sql, c).ExecuteScalarAsync())!, typeof(T));
    }

    private static async Task Close(MainViewModel vm, Avalonia.Controls.Window w)
    {
        await vm.ShutdownAsync();
        w.Close();
    }

    [AvaloniaFact]
    public async Task Visual_Explain_Tree_Graph_And_Compare()
    {
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var tag = theme == ThemeVariant.Dark ? "dark" : "light";
            var (vm, w, _, t) = await Boot(theme);
            var sql = "select c.name, count(*), sum(o.total) from shop.customers c join shop.orders o on o.customer_id = c.id where o.note like '%7%' group by c.name order by 3 desc limit 50";
            var q = vm.OpenQuery(t.Profile, t.Database, sql);
            await WaitFor(() => q.HasConnection);
            await AdvancedActions.OpenExplainAsync(vm, q, sql, analyze: true);
            var ex = Assert.IsType<ExplainDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => ex.Plan != null || ex.Error != null);
            Assert.Null(ex.Error);
            Assert.True(ex.Plan!.Analyzed);
            Assert.Contains(ex.Plan.Nodes, n => n.Relation == "orders");
            Assert.NotNull(ex.SelectedNode);
            await WaitFor(() => true);
            Shots.Save(w, $"explain-tree-{tag}.png");
            if (tag == "dark")
            {
                ex.View = "Graph";
                await Task.Delay(100);
                await WaitFor(() => true);
                Shots.Save(w, "explain-graph.png");
                ex.View = "Text";
                await WaitFor(() => true);
                Assert.Contains("Execution Time", ex.Plan.ToText());
                await Exec(t, "create index if not exists orders_note_trgm_like on shop.orders (customer_id) include (total, note)");
                await ex.RunAsync(analyze: true);
                Assert.Equal(2, ex.Runs.Count);
                Assert.NotNull(ex.CompareRun);
                ex.View = "Compare";
                await WaitFor(() => true);
                Assert.True(ex.CompareSource().RowCount > 1);
                Shots.Save(w, "explain-compare.png");
                await Exec(t, "drop index shop.orders_note_trgm_like");

                // estimate-only plan through the hook used by the editor's Explain button
                await MainViewModel.ExplainHandler(vm, q, "select * from shop.orders where id = 42", false);
                var est = Assert.IsType<ExplainDocumentViewModel>(vm.ActiveDocument);
                await WaitFor(() => est.Plan != null);
                Assert.False(est.Plan!.Analyzed);
            }
            await Close(vm, w);
        }
    }

    [AvaloniaFact]
    public async Task Er_Diagram_Renders_And_Exports()
    {
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var tag = theme == ThemeVariant.Dark ? "dark" : "light";
            var (vm, w, _, t) = await Boot(theme);
            await AdvancedActions.OpenErAsync(vm, t, "shop");
            var er = Assert.IsType<ErDiagramViewModel>(vm.ActiveDocument);
            await WaitFor(() => er.Model != null);
            Assert.Contains(er.Model!.Tables, x => x.Name == "orders");
            Assert.Single(er.Model.Relations);
            await Task.Delay(50);
            await WaitFor(() => true);
            Shots.Save(w, $"er-diagram-{tag}.png");
            if (tag == "dark")
            {
                var view = w.GetVisualDescendantsOf<ErDiagramView>().Single();
                var dir = Path.Combine(Path.GetTempPath(), "dbm-er-" + Guid.NewGuid().ToString("N")[..6]);
                Directory.CreateDirectory(dir);
                view.Canvas.ExportPng(Path.Combine(dir, "er.png"));
                Assert.True(new FileInfo(Path.Combine(dir, "er.png")).Length > 1000);
                var svg = view.Canvas.ToSvg();
                Assert.Contains("shop.customers", svg);
                Assert.Contains("<path", svg);
                Directory.Delete(dir, true);
            }
            await Close(vm, w);
        }
    }

    [AvaloniaFact]
    public async Task Schema_Compare_Shows_Differences_And_Script()
    {
        var (vm, w, _, t) = await Boot(ThemeVariant.Dark);
        var other = t.Database + "_cmp";
        await Exec(t, $"drop database if exists {other} with (force)", "postgres");
        await Exec(t, $"create database {other}", "postgres");
        try
        {
            await Exec(t, """
                create schema shop;
                create type shop.order_status as enum ('new', 'paid');
                create table shop.customers (id bigint generated always as identity primary key, email text not null, name text, legacy_code int);
                create table shop.audit_log (id bigint primary key, at timestamptz);
                create function shop.add(a int, b int) returns int language sql immutable as $$ select a + b + 0 $$;
                """, other);
            vm.Add(new SchemaCompareViewModel(t));
            var sc = Assert.IsType<SchemaCompareViewModel>(vm.ActiveDocument);
            sc.Target.Init(t with { Database = other }, "shop");
            sc.Source.Init(t, "shop");
            await WaitFor(() => sc.Source.Schema == "shop" && sc.Target.Database == other && sc.Target.Schema == "shop" && sc.Source.Server != null);
            await sc.CompareAsync();
            Assert.Null(sc.Error);
            Assert.Contains(sc.Items, i => i.Name == "shop.orders" && i.StatusText == "Create");
            Assert.Contains(sc.Items, i => i.Name == "shop.audit_log" && i.StatusText == "Drop");
            Assert.Contains(sc.Items, i => i.Name == "shop.customers" && i.StatusText == "Alter");
            Assert.Contains("ADD VALUE IF NOT EXISTS 'shipped'", sc.Script);
            sc.Selected = sc.Items.First(i => i.Name == "shop.customers");
            await WaitFor(() => true);
            Shots.Save(w, "schema-compare.png");
            sc.Items.First(i => i.Name == "shop.audit_log").IsChecked = false;
            Assert.DoesNotContain("audit_log", sc.Script);
            await Close(vm, w);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await Exec(t, $"drop database if exists {other} with (force)", "postgres");
        }
    }

    [AvaloniaFact]
    public async Task Data_Compare_And_Sync()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, _, t) = await Boot(ThemeVariant.Dark);
            await Exec(t, """
                drop table if exists shop.orders_dc;
                create table shop.orders_dc (like shop.orders including all);
                insert into shop.orders_dc select * from shop.orders where id <= 5000;
                update shop.orders_dc set total = total + 1 where id % 500 = 0;
                delete from shop.orders_dc where id between 100 and 119;
                """);
            var orders = (await new CatalogService(t.Server, t.Database).ResolveRelationAsync("shop", "orders"))!;
            vm.Add(new DataCompareViewModel(t, "shop", "orders"));
            var dc = Assert.IsType<DataCompareViewModel>(vm.ActiveDocument);
            dc.Target.Init(t, "shop", "orders_dc");
            await WaitFor(() => dc.Source.Table == "orders" && dc.Target.Table == "orders_dc");
            dc.DoDelete = false;
            await dc.CompareAsync();
            Assert.Null(dc.Error);
            var r = dc.Result!;
            Assert.Equal(10, r.Different.Count);
            Assert.Equal(20 + 15000, r.OnlyInSource.Count);
            Assert.Empty(r.OnlyInTarget);
            dc.Show = "Different";
            await WaitFor(() => dc.Rows is { RowCount: 10 });
            Shots.Save(w, "data-compare.png");
            var n = TaskCenter.Tasks.Count;
            await dc.ApplyAsync();
            await WaitFor(() => TaskCenter.Tasks.Count > n && !TaskCenter.Tasks[0].IsRunning, 60000);
            Assert.Equal(BgState.Succeeded, TaskCenter.Tasks[0].State);
            await WaitFor(() => dc.Result is { } res && res != r && !dc.IsBusy, 30000);
            Assert.Equal(20000, dc.Result!.Identical);
            await Exec(t, "drop table shop.orders_dc");
            await Close(vm, w);
        }
        finally { Dialogs.TestConfirmHandler = null; }
    }

    [AvaloniaFact]
    public async Task Query_Builder_Joins_And_Runs()
    {
        var (vm, w, _, t) = await Boot(ThemeVariant.Dark);
        await AdvancedActions.OpenQueryBuilderAsync(vm, t, "shop");
        var qb = Assert.IsType<QueryBuilderViewModel>(vm.ActiveDocument);
        await WaitFor(() => qb.Available.Count > 0);
        await qb.AddTableAsync(qb.Available.First(o => o.Name == "customers"));
        await qb.AddTableAsync(qb.Available.First(o => o.Name == "orders"));
        Assert.Single(qb.Model.Joins);
        var c = qb.Model.Tables[0];
        var o = qb.Model.Tables[1];
        qb.Model.Columns.RemoveAll(x => x.Column is not ("name" or "email"));
        qb.Model.Columns.Add(new QbColumn { Table = o, Column = "total", Aggregate = "SUM", Alias = "revenue", Sort = "DESC" });
        qb.Model.Filters.Add(new QbFilter { Table = o, Column = "status", Operator = "IN", Value = "paid, shipped" });
        qb.Model.Limit = 20;
        qb.Changed(structure: true);
        Assert.Contains("JOIN shop.orders o ON c.id = o.customer_id", qb.Sql);
        Assert.Contains("GROUP BY c.email, c.name", qb.Sql);
        await WaitFor(() => true);
        Shots.Save(w, "query-builder.png");
        qb.OpenInQuery(run: true);
        var q = Assert.IsType<QueryDocumentViewModel>(vm.ActiveDocument);
        await WaitFor(() => q.Results.Count > 0 && !q.IsRunning, 20000);
        Assert.Equal(20, q.Results[0].Source.RowCount);
        await Close(vm, w);
    }

    [AvaloniaFact]
    public async Task Notify_Mock_Data_And_Large_Objects()
    {
        var (vm, w, shop, t) = await Boot(ThemeVariant.Dark);

        await AdvancedActions.OpenNotifyAsync(vm, t);
        var nc = Assert.IsType<NotifyConsoleViewModel>(vm.ActiveDocument);
        nc.Channel = "jobs";
        await nc.ListenAsync();
        Assert.Equal(new[] { "jobs" }, nc.Channels);
        nc.Payload = "{\"job\": 42, \"state\": \"done\"}";
        await nc.SendAsync();
        await Exec(t, "select pg_notify('jobs', 'from another session')");
        await WaitFor(() => nc.Log.RowCount >= 2, 10000);
        Shots.Save(w, "notify-console.png");
        await vm.CloseDocumentAsync(nc);

        await Exec(t, "drop table if exists shop.people; create table shop.people (id int generated always as identity primary key, first_name text not null, last_name text, email text unique, phone varchar(20), city text, born date, customer_id bigint references shop.customers(id), score numeric(5,2), active boolean)");
        var people = (await new CatalogService(t.Server, t.Database).ResolveRelationAsync("shop", "people"))!;
        await AdvancedActions.OpenMockDataAsync(vm, t, people);
        var md = Assert.IsType<MockDataViewModel>(vm.ActiveDocument);
        await WaitFor(() => md.Plan.Count > 0 && md.Preview != null);
        Assert.Equal(MockKind.ForeignKey, md.Plan.Single(c => c.Name == "customer_id").Kind);
        md.Rows = 3000;
        await WaitFor(() => true);
        Shots.Save(w, "mock-data.png");
        var n = TaskCenter.Tasks.Count;
        md.Generate();
        await WaitFor(() => TaskCenter.Tasks.Count > n && !TaskCenter.Tasks[0].IsRunning, 30000);
        Assert.Equal(BgState.Succeeded, TaskCenter.Tasks[0].State);
        Assert.Equal(3000L, await Scalar<long>(t, "select count(*) from shop.people"));
        await Exec(t, "drop table shop.people");

        var file = Path.Combine(Path.GetTempPath(), "dbm-lo-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
        await File.WriteAllTextAsync(file, string.Concat(Enumerable.Repeat("large object payload ", 500)));
        var oid = await LargeObjects.ImportAsync(t.Server, t.Database, file, "invoice.pdf");
        await AdvancedActions.OpenLargeObjectsAsync(vm, t);
        var lo = Assert.IsType<LargeObjectsViewModel>(vm.ActiveDocument);
        await WaitFor(() => lo.List is { RowCount: > 0 });
        Shots.Save(w, "large-objects.png");
        await LargeObjects.UnlinkAsync(t.Server, t.Database, new[] { oid });
        File.Delete(file);
        await Close(vm, w);
    }

    [AvaloniaFact]
    public async Task Partition_Forms_Create_Detach()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, shop, t) = await Boot(ThemeVariant.Dark);
            await Exec(t, "drop table if exists shop.metrics; create table shop.metrics (at timestamptz not null, value double precision) partition by range (at)");
            var cat = new CatalogService(t.Server, t.Database);
            var metrics = (await cat.ResolveRelationAsync("shop", "metrics"))!;
            FormDialog.HeadlessValues = (form, v) =>
            {
                if (form.Title == "Create monthly partitions") { v["start"] = "2026-01"; v["months"] = "3"; v["base"] = "metrics"; }
                if (form.Title == "Create partition") { v["name"] = "metrics_rest"; v["kind"] = "Default"; }
            };
            Assert.True(await AdvancedActions.MonthlyPartitionsAsync(vm, shop, t, metrics));
            Assert.Contains("CREATE TABLE shop.metrics_2026_03", FormDialog.LastHeadlessSql);
            Assert.True(await AdvancedActions.CreatePartitionAsync(vm, shop, t, metrics));
            Assert.Contains("DEFAULT", FormDialog.LastHeadlessSql);
            Assert.Equal(4, (await cat.ListPartitionsAsync(metrics.Oid)).Count);
            var jan = (await cat.ListPartitionsAsync(metrics.Oid)).First(p => p.Name == "metrics_2026_01");
            Assert.True(await AdvancedActions.DetachAsync(vm, shop, t, jan));
            Assert.Equal(3, (await cat.ListPartitionsAsync(metrics.Oid)).Count);

            // menus are contributed for partitioned tables and partitions
            var menu = AdvancedActionsMenu(vm, shop, metrics);
            Assert.Contains(menu, m => m.Header == "Partitions");
            await Exec(t, "drop table shop.metrics; drop table shop.metrics_2026_01");
            await Close(vm, w);
        }
        finally { Dialogs.TestConfirmHandler = null; FormDialog.HeadlessValues = null; }
    }

    private static List<MenuAction> AdvancedActionsMenu(MainViewModel vm, ExplorerNode shop, DbObject obj)
    {
        var node = new ExplorerNode(shop.Owner, shop, NodeType.Object, shop.Profile, obj.Name, Material.Icons.MaterialIconKind.Table) { Database = shop.Database, Object = obj };
        return ExplorerActions.Extensions.SelectMany(e => e(node, vm)).ToList();
    }
}

internal static class VisualExt
{
    public static IEnumerable<T> GetVisualDescendantsOf<T>(this Avalonia.Visual v) where T : Avalonia.Visual =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v).OfType<T>();
}
