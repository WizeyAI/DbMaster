using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class TransferUiTests
{
    private static string Tmp(string name) { var d = Path.Combine(Path.GetTempPath(), "dbm-ui-transfer-" + Environment.ProcessId); Directory.CreateDirectory(d); return Path.Combine(d, name); }

    private static async Task<T?> Scalar<T>(DbTarget t, string sql)
    {
        await using var c = await t.Server.OpenConnectionAsync(t.Database);
        await using var cmd = new NpgsqlCommand(sql, c);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? default : (T)Convert.ChangeType(v, typeof(T));
    }

    private static async Task<(MainViewModel, Avalonia.Controls.Window, DbTarget)> Boot()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Dark);
        var server = await AppServices.Servers.OpenAsync(profile!);
        return (vm, w, new DbTarget(profile!, server!, profile!.Database));
    }

    private static async Task WaitTask(BackgroundTask task)
    {
        await WaitFor(() => !task.IsRunning, 30000);
        Assert.True(task.State == BgState.Succeeded, task.Status + "\n" + string.Join("\n", task.Log));
    }

    [AvaloniaFact]
    public async Task Import_Csv_Wizard_Creates_Table()
    {
        var (vm, w, t) = await Boot();
        var csv = Tmp("products.csv");
        File.WriteAllText(csv, "SKU;Product Name;Price;In Stock;Added\n" + string.Join("\n", Enumerable.Range(1, 3000).Select(i => $"P{i:0000};\"Item; {i}\";{i * 0.99:0.00};{(i % 3 == 0 ? "true" : "false")};2026-0{1 + i % 9}-1{i % 9}")));
        await TransferActions.OpenImport(vm, t, "public", null);
        var doc = Assert.IsType<ImportDocumentViewModel>(vm.ActiveDocument);
        doc.FilePath = csv;
        await WaitFor(() => doc.Mapping.Rows.Count == 5);
        Assert.Equal("product_name", doc.Mapping.Rows[1].Target);
        Assert.Equal("numeric", doc.Mapping.Rows[2].Type);
        Assert.Equal("boolean", doc.Mapping.Rows[3].Type);
        Assert.Equal("date", doc.Mapping.Rows[4].Type);
        Assert.Equal("products", doc.NewTableName);
        Dispatcher.UIThread.RunJobs();
        Shots.Save(w, "import-wizard.png");
        var before = TaskCenter.Tasks.Count;
        doc.ImportCommand.Execute(null);
        await WaitFor(() => TaskCenter.Tasks.Count > before);
        await WaitTask(TaskCenter.Tasks[0]);
        Assert.Equal(3000L, await Scalar<long>(t, "select count(*) from public.products"));
        Assert.Equal("Item; 7", await Scalar<string>(t, "select product_name from public.products where sku = 'P0007'"));
        Shots.Save(w, "tasks.png");
        await vm.ShutdownAsync();
        w.Close();
    }

    [AvaloniaFact]
    public async Task Export_Backup_And_Run_Script_From_Forms()
    {
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w, t) = await Boot();
            var orders = (await new CatalogService(t.Server, t.Database).ResolveRelationAsync("shop", "orders"))!;
            var xlsx = Tmp("orders.xlsx");
            FormDialog.HeadlessValues = (form, v) =>
            {
                if (form.Title.StartsWith("Export")) { v["format"] = "Excel (.xlsx)"; v["path"] = xlsx; v["where"] = "status = 'paid'"; }
                if (form.Title.StartsWith("Backup")) v["file"] = Tmp("shop.dump");
                if (form.Title == "Run SQL file") v["file"] = Tmp("script.sql");
            };
            var n = TaskCenter.Tasks.Count;
            Assert.True(await TransferActions.ExportAsync(vm, t, new List<DbObject> { orders }));
            await WaitFor(() => TaskCenter.Tasks.Count > n);
            await WaitTask(TaskCenter.Tasks[0]);
            var paid = await Scalar<long>(t, "select count(*) from shop.orders where status = 'paid'");
            Assert.Equal((int)paid, new DbMaster.Core.Transfer.XlsxSource(xlsx).Rows().Count());

            if (DbMaster.Core.Transfer.PgTools.Find("pg_dump", t.Server.ServerVersion.Major, null) != null)
            {
                n = TaskCenter.Tasks.Count;
                Assert.True(await TransferActions.BackupAsync(vm, t, "shop", null));
                await WaitFor(() => TaskCenter.Tasks.Count > n);
                await WaitTask(TaskCenter.Tasks[0]);
                Assert.True(new FileInfo(Tmp("shop.dump")).Length > 1000);
            }

            File.WriteAllText(Tmp("script.sql"), "create table public.from_script(a int);\ninsert into public.from_script select generate_series(1, 10);\n");
            n = TaskCenter.Tasks.Count;
            Assert.True(await TransferActions.RunSqlFileAsync(vm, t, null));
            await WaitFor(() => TaskCenter.Tasks.Count > n);
            await WaitTask(TaskCenter.Tasks[0]);
            Assert.Equal(10L, await Scalar<long>(t, "select count(*) from public.from_script"));
            await vm.ShutdownAsync();
            w.Close();
        }
        finally { Dialogs.TestConfirmHandler = null; FormDialog.HeadlessValues = null; }
    }
}
