using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DbMaster.App.Controls;
using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.App.Views;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class ObjectFormsUiTests
{
    private static async Task<(MainViewModel vm, Window w, ExplorerNode db, ExplorerNode shop)> Boot(double width = 1360)
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Dark, width);
        var root = vm.Explorer.Roots.Single(r => r.Profile.Id == profile!.Id);
        await vm.Explorer.ExpandAsync(root);
        var db = root.Children!.First(c => c.Type == NodeType.Database && c.Database == profile!.Database);
        await vm.Explorer.ExpandAsync(db);
        var shop = db.Children!.First(c => c.Object?.Name == "shop");
        await vm.Explorer.ExpandAsync(shop);
        return (vm, w, db, shop);
    }

    private static async Task ExecAsync(DbTarget t, string sql)
    {
        var r = await DdlExecutor.ExecuteAsync(t.Server, t.Database, sql);
        Assert.True(r.Success, r.Error);
    }

    private static void Drag(Window w, Control c, Vector by)
    {
        var start = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
        w.MouseDown(start, MouseButton.Left);
        w.MouseMove(start + by / 2);
        w.MouseMove(start + by);
        w.MouseUp(start + by, MouseButton.Left);
    }

    [AvaloniaFact]
    public async Task Database_Page_Resizes_And_Edits_Properties()
    {
        var (vm, w, dbNode, _) = await Boot();
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        var t = dbNode.Target!;
        try
        {
            await vm.OpenObjectAsync(t, dbNode.Object!);
            var doc = Assert.IsType<ObjectDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => doc.Ddl.StartsWith("CREATE DATABASE") && doc.Tables.Count > 0);
            Assert.True(doc.CanEditProperties);
            await WaitFor(() => true);

            // the details below the definition can be made bigger by dragging the divider up
            var view = w.GetVisualDescendants().OfType<ObjectDocumentView>().First(v => v.IsEffectivelyVisible);
            var editor = view.FindControl<SqlEditor>("DdlEditor")!;
            var splitter = view.FindControl<Grid>("Split")!.Children.OfType<GridSplitter>().Single();
            Assert.True(splitter.Bounds.Height >= 6, "splitter is easy to grab");
            double before = editor.Bounds.Height;
            Drag(w, splitter, new Vector(0, -160));
            w.CaptureRenderedFrame();
            Assert.True(editor.Bounds.Height < before - 120, $"editor {before} -> {editor.Bounds.Height}");
            Shots.Save(w, "object-database-resized.png");

            if (Environment.GetEnvironmentVariable("DBMASTER_SCREENSHOTS") != null)
            {
                // the real dialog, for the screenshot
                Window? dlg = null;
                var prev = Dialogs.DialogOpened;
                Dialogs.DialogOpened = d => { prev?.Invoke(d); dlg = d; };
                Dialogs.TestConfirmHandler = null;
                var shown = DdlActions.EditDatabaseAsync(vm, dbNode, t, t.Database);
                await WaitFor(() => dlg != null);
                await WaitFor(() => true);
                Shots.Save(dlg!, "form-database-properties.png");
                dlg!.Close();
                await shown;
                Dialogs.DialogOpened = prev;
                Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
            }

            // Edit: properties form with the SQL inside; only changed properties are altered
            FormDialog.HeadlessValues = (f, v) => { if (f.Title == "Database properties") { v["comment"] = "Shop test database"; v["limit"] = "50"; } };
            await doc.EditPropertiesCommand.ExecuteAsync(null);
            Assert.Equal($"ALTER DATABASE {dbNode.Database} WITH CONNECTION LIMIT 50;\nCOMMENT ON DATABASE {dbNode.Database} IS 'Shop test database';", FormDialog.LastHeadlessSql);
            var now = await PropertiesSql.LoadDatabaseAsync(t.Server, "postgres", t.Database);
            Assert.Equal((50, "Shop test database"), (now.ConnectionLimit, now.Comment));
            await WaitFor(() => doc.Ddl.Contains("CONNECTION LIMIT = 50"));

            FormDialog.HeadlessValues = (f, v) => { v["comment"] = ""; v["limit"] = "-1"; };
            await DdlActions.EditDatabaseAsync(vm, dbNode, t, t.Database);
            Assert.Equal(-1, (await PropertiesSql.LoadDatabaseAsync(t.Server, "postgres", t.Database)).ConnectionLimit);
        }
        finally
        {
            FormDialog.HeadlessValues = null;
            Dialogs.TestConfirmHandler = null;
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Partitions_Of_Partitions_And_Tablespace_Forms()
    {
        var (vm, w, dbNode, shop) = await Boot();
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        var t = shop.Target!;
        string? tsDir = null;
        try
        {
            await ExecAsync(t, @"
drop table if exists shop.events;
create table shop.events (id bigint, at date not null, region text not null) partition by range (at);
create table shop.events_2025 partition of shop.events for values from ('2025-01-01') to ('2026-01-01');
create table shop.events_2026 partition of shop.events for values from ('2026-01-01') to ('2027-01-01') partition by list (region);
create table shop.events_2026_eu partition of shop.events_2026 for values in ('eu');
create table shop.events_2026_us partition of shop.events_2026 for values in ('us');
insert into shop.events select g, date '2025-01-01' + (g % 700), (array['eu','us'])[1 + g % 2] from generate_series(1, 5000) g;
analyze shop.events;");
            await vm.Explorer.ExpandAsync(shop, reload: true);
            var tables = shop.Children!.First(c => c.FolderKind == "tables");
            await vm.Explorer.ExpandAsync(tables);
            var events = tables.Children!.Single(c => c.Object?.Name == "events");
            Assert.StartsWith("partitioned", events.Detail);
            Assert.DoesNotContain(tables.Children!, c => c.Object?.Name.StartsWith("events_") == true);
            await vm.Explorer.ExpandAsync(events);
            var parts = events.Children![0];
            Assert.Equal("partitions", parts.FolderKind);
            await vm.Explorer.ExpandAsync(parts);
            var sub = parts.Children!.Single(c => c.Object?.Name == "events_2026");
            Assert.Contains("sub-partitioned", sub.Detail);
            await vm.Explorer.ExpandAsync(sub);
            await vm.Explorer.ExpandAsync(sub.Children![0]);
            Assert.Equal(new[] { "events_2026_eu", "events_2026_us" }, sub.Children![0].Children!.Select(c => c.Object!.Name));
            vm.Explorer.Selected = sub.Children![0].Children![0];

            await vm.OpenTableAsync(t, events.Object!);
            var doc = Assert.IsAssignableFrom<TableDocumentViewModel>(vm.ActiveDocument);
            await doc.LoadStructureAsync();
            doc.SelectedTab = 1;
            Assert.Equal("Partitions (4)", doc.StructureTables[0].Header);
            Assert.Same(doc.StructureTables[0], doc.SelectedStructure);
            var src = doc.SelectedStructure!.Source;
            Assert.Equal(4, src.RowCount);
            Assert.Equal("events_2025", src.GetCell(0, 0));
            Assert.Equal("    └ events_2026_eu", src.GetCell(2, 0));
            Assert.Equal("LIST (region)", src.GetCell(1, 4));
            Assert.Equal("events_2026", src.GetCell(2, 2));
            await WaitFor(() => true);
            Shots.Save(w, "partitions-tree.png");

            // tablespaces: create one, edit it, and move an index into it (needs a server-side directory)
            if (OperatingSystem.IsLinux() && Environment.UserName == "root" && t.Profile.Host is "127.0.0.1" or "localhost")
            {
                tsDir = Path.Combine(Path.GetTempPath(), "dbm_ts_" + Environment.ProcessId);
                Directory.CreateDirectory(tsDir);
                Process.Start("chown", new[] { "postgres", tsDir })!.WaitForExit();
                var root = dbNode.Parent!;
                FormDialog.HeadlessValues = (f, v) => { v["name"] = "dbm_fast"; v["location"] = tsDir; v["opt_random_page_cost"] = "1.1"; };
                Assert.True(await DdlActions.CreateTablespaceAsync(vm, root, t));
                Assert.Contains("WITH (random_page_cost = 1.1)", FormDialog.LastHeadlessSql);
                Assert.Contains("dbm_fast", await PropertiesSql.ListTablespaceNamesAsync(t.Server, t.Database));

                FormDialog.HeadlessValues = (f, v) => { v["name"] = "dbm_fast2"; v["opt_random_page_cost"] = ""; v["comment"] = "SSD"; };
                Assert.Equal("dbm_fast2", await DdlActions.EditTablespaceAsync(vm, root, t, "dbm_fast"));
                var ts = await PropertiesSql.LoadTablespaceAsync(t.Server, t.Database, "dbm_fast2");
                Assert.Equal(("SSD", 0), (ts.Comment, ts.Options.Count));

                // a new database can be created straight into the tablespace
                FormDialog.HeadlessValues = (f, v) => { v["name"] = "dbm_in_fast"; v["tablespace"] = "dbm_fast2"; };
                Assert.True(await DdlActions.CreateDatabaseAsync(vm, root, t));
                Assert.Contains("TABLESPACE = dbm_fast2", FormDialog.LastHeadlessSql);
                Assert.Equal("dbm_fast2", (await PropertiesSql.LoadDatabaseAsync(t.Server, t.Database, "dbm_in_fast")).Tablespace);
                await ExecAsync(t with { Database = "postgres" }, "drop database dbm_in_fast;");

                var idx = (await new CatalogService(t.Server, t.Database).ListIndexesAsync((await new CatalogService(t.Server, t.Database).ResolveRelationAsync("shop", "orders"))!.Oid))
                    .Single(i => i.Name == "orders_customer_idx");
                var io = new DbObject(ObjectKind.Index, "shop", idx.Name, idx.Oid) { ParentName = "orders" };
                FormDialog.HeadlessValues = (f, v) => v["tablespace"] = "dbm_fast2";
                var moved = await DdlActions.EditFromDocumentAsync(vm, t, io);
                Assert.NotNull(moved);
                Assert.Equal("ALTER INDEX shop.orders_customer_idx SET TABLESPACE dbm_fast2;", FormDialog.LastHeadlessSql);
                Assert.Equal("dbm_fast2", (await PropertiesSql.LoadObjectAsync(new CatalogService(t.Server, t.Database), io)).Tablespace);
                FormDialog.HeadlessValues = (f, v) => v["tablespace"] = "(database default)";
                await DdlActions.EditFromDocumentAsync(vm, t, io);
                Assert.Equal("", (await PropertiesSql.LoadObjectAsync(new CatalogService(t.Server, t.Database), io)).Tablespace);
            }
        }
        finally
        {
            FormDialog.HeadlessValues = null;
            Dialogs.TestConfirmHandler = null;
            await DdlExecutor.ExecuteAsync(t.Server, t.Database, "drop table if exists shop.events;");
            if (tsDir != null)
            {
                await DdlExecutor.ExecuteAsync(t.Server, t.Database, "alter index if exists shop.orders_customer_idx set tablespace pg_default;");
                await DdlExecutor.ExecuteAsync(t.Server, t.Database, "drop tablespace if exists dbm_fast; drop tablespace if exists dbm_fast2;");
            }
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Tab_Strip_Scrollbar_Sits_Below_Tabs_Or_Tabs_Wrap()
    {
        var (vm, w, dbNode, _) = await Boot(1100);
        var p = dbNode.Profile;
        try
        {
            var docs = Enumerable.Range(1, 14).Select(i => vm.OpenQuery(p, p.Database, "select " + i + ";", "Query number " + i)).ToList();
            await WaitFor(() => true);
            w.CaptureRenderedFrame();
            var (scroll, bar, items) = w is MainWindow mw ? mw.TabStrip(0) : default;
            Assert.True(bar.IsVisible, "tabs overflow, so the slim bar shows");
            Assert.True(bar.Bounds.Height <= 6);
            var barTop = bar.TranslatePoint(new Point(0, 0), w)!.Value.Y;
            var tabsBottom = scroll.TranslatePoint(new Point(0, scroll.Bounds.Height), w)!.Value.Y;
            Assert.True(barTop >= tabsBottom - 0.5, $"bar at {barTop}, tabs end at {tabsBottom}: no overlap");
            Assert.Same(docs[^1], vm.ActiveDocument);
            Assert.True(scroll.Offset.X > 0, "the active (last) tab was scrolled into view");
            Assert.Equal(scroll.Offset.X, bar.Value, 1);
            Shots.Save(w, "tabs-scroll.png");

            vm.ActiveDocument = docs[0];
            await WaitFor(() => scroll.Offset.X == 0);

            AppServices.Settings.WrapTabs = true;
            AppServices.ApplySettings(save: false);
            await WaitFor(() => true);
            w.CaptureRenderedFrame();
            Assert.False(bar.IsVisible);
            var tabHeight = ((Control)items.ContainerFromIndex(0)!).Bounds.Height;
            Assert.True(items.Bounds.Height > tabHeight * 1.8, $"wrapped onto rows: {items.Bounds.Height} vs tab {tabHeight}");
            Shots.Save(w, "tabs-wrap.png");
        }
        finally
        {
            AppServices.Settings.WrapTabs = false;
            AppServices.ApplySettings(save: false);
            await vm.ShutdownAsync();
            w.Close();
        }
    }
}
