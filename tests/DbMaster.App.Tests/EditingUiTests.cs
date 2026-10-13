using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using DbMaster.App.Controls.Data;
using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class EditingUiTests
{
    private static async Task<T?> Scalar<T>(string sql)
    {
        var p = UiFixture.Profile()!;
        var s = AppServices.Servers.Get(p.Id) ?? await AppServices.Servers.OpenAsync(p);
        await using var c = await s!.OpenConnectionAsync(p.Database);
        await using var cmd = new NpgsqlCommand(sql, c);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, typeof(T));
    }

    private static async Task<(MainViewModel vm, Avalonia.Controls.Window w, ExplorerNode shop, DbTarget target)> Boot(ThemeVariant theme)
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
        await vm.Explorer.ExpandAsync(shop);
        return (vm, w, shop, shop.Target!);
    }

    [AvaloniaFact]
    public async Task Edit_Table_Data_And_Save()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, shop, target) = await Boot(ThemeVariant.Dark);
            var customers = await new CatalogService(target.Server, target.Database).ResolveRelationAsync("shop", "customers");
            // earlier tests' updates move rows in heap order, so the customers used here may not be on the first page
            await vm.OpenTableAsync(target, customers!, "id <= 10");
            var doc = Assert.IsAssignableFrom<TableDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => doc.DataSource != null && !doc.IsLoading);
            Assert.True(doc.CanEdit);
            var src = Assert.IsType<EditableGridSource>(doc.DataSource);
            int nameCol = src.Columns.ToList().FindIndex(c => c.Name == "name");
            int emailCol = src.Columns.ToList().FindIndex(c => c.Name == "email");
            int idCol = src.Columns.ToList().FindIndex(c => c.Name == "id");
            // find customers by id, not by position
            int RowOf(string id) => Enumerable.Range(0, src.RowCount).First(i => src.GetCell(i, idCol) == id);
            src.SetCell(RowOf("1"), nameCol, "Edited Name");
            var added = doc.AddRow(0);
            src.SetCell(added, emailCol, "new@example.com");
            src.SetCell(added, nameCol, "New Customer");
            int row3 = RowOf("3");
            doc.DeleteRows(new[] { row3 });
            Assert.Equal(3, doc.PendingChanges);
            Shots.Save(w, "editing-pending.png");
            // customer 3 has orders: the FK blocks the delete and the whole change set rolls back
            await doc.SaveChangesAsync();
            Assert.Contains("foreign key", doc.Error);
            Assert.Equal(3, doc.PendingChanges);
            Assert.NotEqual("Edited Name", await Scalar<string>("select name from shop.customers where id = 1"));
            doc.DeleteRows(new[] { row3 }); // undelete
            await doc.SaveChangesAsync();
            Assert.Null(doc.Error);
            Assert.Equal(0, doc.PendingChanges);
            Assert.Equal("Edited Name", await Scalar<string>("select name from shop.customers where id = 1"));
            Assert.Equal(1L, await Scalar<long>("select count(*) from shop.customers where email = 'new@example.com'"));
            // the new row got its generated id back from RETURNING; delete it again
            var newRow = Enumerable.Range(0, src.RowCount).First(i => src.GetCell(i, emailCol) == "new@example.com");
            Assert.NotNull(src.GetCell(newRow, src.Columns.ToList().FindIndex(c => c.Name == "id")));
            doc.DeleteRows(new[] { newRow });
            await doc.SaveChangesAsync();
            Assert.Null(doc.Error);
            Assert.Equal(0L, await Scalar<long>("select count(*) from shop.customers where email = 'new@example.com'"));
            await vm.ShutdownAsync();
            w.Close();
        }
        finally { Dialogs.TestConfirmHandler = null; }
    }

    [AvaloniaFact]
    public async Task Designer_Creates_And_Alters_Table()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, shop, target) = await Boot(ThemeVariant.Light);
            await TableDesignerViewModel.OpenAsync(vm, target, "shop", null);
            var d = Assert.IsType<TableDesignerViewModel>(vm.ActiveDocument);
            d.TableName = "invoices";
            d.Comment = "Customer invoices";
            d.AddColumnCommand.Execute(null);
            d.Columns.SetCell(3, 0, "amount");
            d.Columns.SetCell(3, 1, "numeric(12,2)");
            d.Columns.SetCell(3, 2, "true");
            d.Columns.SetCell(3, 3, "0");
            d.Checks = "amount >= 0";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("CREATE TABLE shop.invoices", d.Sql);
            Shots.Save(w, "designer-light.png");
            await d.ApplyCommand.ExecuteAsync(null);
            Assert.Null(d.Error);
            Assert.True(await Scalar<bool>("select to_regclass('shop.invoices') is not null"));

            var inv = await new CatalogService(target.Server, target.Database).ResolveRelationAsync("shop", "invoices");
            await TableDesignerViewModel.OpenAsync(vm, target, "shop", inv);
            var d2 = Assert.IsType<TableDesignerViewModel>(vm.ActiveDocument);
            d2.Columns.SetCell(1, 0, "title");
            d2.RemoveColumns(new[] { 2 });
            Assert.Contains("RENAME COLUMN name TO title", d2.Sql);
            Assert.Contains("DROP COLUMN created_at", d2.Sql);
            await d2.ApplyCommand.ExecuteAsync(null);
            Assert.Null(d2.Error);
            Assert.Equal(1L, await Scalar<long>("select count(*) from information_schema.columns where table_schema='shop' and table_name='invoices' and column_name='title'"));
            await vm.ShutdownAsync();
            w.Close();
        }
        finally { Dialogs.TestConfirmHandler = null; }
    }

    [AvaloniaFact]
    public async Task Forms_Run_Ddl_From_Explorer()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, shop, target) = await Boot(ThemeVariant.Dark);
            var tables = shop.Children!.First(c => c.FolderKind == "tables");
            await vm.Explorer.ExpandAsync(tables);
            var orders = tables.Children!.First(c => c.Object?.Name == "orders");

            // menu contains Phase 2 actions
            var menu = ExplorerActions.Build(orders, vm);
            Assert.Contains(menu, m => m.Header == "Edit structure…");
            Assert.Contains(menu, m => m.Header == "Truncate…");

            FormDialog.HeadlessValues = (form, v) =>
            {
                if (form.Title == "Create index") { v["cols"] = new List<string> { "status" }; v["concurrently"] = false; v["name"] = "orders_status_idx"; }
                if (form.Title.StartsWith("Rename")) v["name"] = "orders_status_idx2";
                if (form.Title == "Comment") v["comment"] = "All orders";
            };
            Assert.True(await DdlActions.CreateIndexAsync(vm, orders, target, orders.Object!));
            Assert.Contains("CREATE INDEX orders_status_idx ON shop.orders (status)", FormDialog.LastHeadlessSql);
            Assert.True(await Scalar<bool>("select to_regclass('shop.orders_status_idx') is not null"));
            Assert.True(await DdlActions.RenameAsync(vm, orders, target, new DbObject(ObjectKind.Index, "shop", "orders_status_idx", 0)));
            Assert.True(await Scalar<bool>("select to_regclass('shop.orders_status_idx2') is not null"));
            Assert.True(await DdlActions.CommentAsync(vm, orders, target, orders.Object!));
            Assert.Equal("All orders", await Scalar<string>("select obj_description('shop.orders'::regclass, 'pg_class')"));
            Assert.True(await DdlActions.DropAsync(vm, orders, target, new DbObject(ObjectKind.Index, "shop", "orders_status_idx2", 0)));
            Assert.False(await Scalar<bool>("select to_regclass('shop.orders_status_idx2') is not null"));
            FormDialog.HeadlessValues = null;
            await vm.ShutdownAsync();
            w.Close();
        }
        finally { Dialogs.TestConfirmHandler = null; FormDialog.HeadlessValues = null; }
    }

    [AvaloniaFact]
    public async Task Edit_Function_And_Query_Result()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, shop, target) = await Boot(ThemeVariant.Dark);
            var fn = (await new CatalogService(target.Server, target.Database).ListRoutinesAsync("shop")).First(f => f.Name == "add");
            await vm.OpenObjectAsync(target, fn);
            var od = Assert.IsAssignableFrom<ObjectDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => od.Ddl.Length > 0);
            Assert.True(od.IsEditable);
            od.EditorText = () => od.Ddl.Replace("select a + b", "select a + b + 0");
            await od.ApplyCommand.ExecuteAsync(null);
            Assert.Null(od.Error);
            Assert.Contains("a + b + 0", await Scalar<string>("select pg_get_functiondef('shop.add'::regproc)"));

            var q = vm.OpenQuery(target.Profile, target.Database, "select id, name from shop.customers order by id limit 5");
            await WaitFor(() => q.HasConnection && q.Host != null);
            await q.RunAsync(all: true);
            await WaitFor(() => !q.IsRunning && q.Results.Count == 1 && q.Results[0].CanEdit, 10000);
            var r = q.Results[0];
            r.IsEditing = true;
            var es = Assert.IsType<EditableGridSource>(r.GridSource);
            es.SetCell(1, 1, "From result grid");
            Assert.Equal(1, r.PendingChanges);
            Shots.Save(w, "result-editing.png");
            await r.SaveEditsCommand.ExecuteAsync(null);
            Assert.Null(r.EditError);
            Assert.Equal("From result grid", await Scalar<string>("select name from shop.customers where id = 2"));
            await vm.ShutdownAsync();
            w.Close();
        }
        finally { Dialogs.TestConfirmHandler = null; }
    }

    [AvaloniaFact]
    public async Task Form_Dialog_Renders()
    {
        var (vm, w, shop, target) = await Boot(ThemeVariant.Dark);
        var tables = shop.Children!.First(c => c.FolderKind == "tables");
        await vm.Explorer.ExpandAsync(tables);
        var orders = tables.Children!.First(c => c.Object?.Name == "orders");
        var task = DdlActions.AddForeignKeyAsync(vm, orders, target, orders.Object!);
        await WaitFor(() => w.OwnedWindows.Count > 0);
        var dlg = w.OwnedWindows[0];
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
        Shots.Save(dlg, "form-foreign-key.png");
        dlg.Close();
        await task;
        await vm.ShutdownAsync();
        w.Close();
    }
}
