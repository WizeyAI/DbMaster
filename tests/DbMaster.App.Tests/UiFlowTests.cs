using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.App.Views;
using DbMaster.Core.Catalog;

namespace DbMaster.App.Tests;

public class UiFlowTests
{
    internal static async Task WaitFor(Func<bool> cond, int timeoutMs = 15000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("condition not met");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }
        Dispatcher.UIThread.RunJobs();
    }

    internal static (MainViewModel vm, MainWindow w) StartApp(ThemeVariant theme, double width = 1360, double height = 820)
    {
        Application.Current!.RequestedThemeVariant = theme;
        var vm = new MainViewModel();
        var w = new MainWindow { DataContext = vm, Width = width, Height = height };
        Dialogs.CurrentOwnerOverride = w;
        w.Show();
        vm.Start();
        Application.Current!.RequestedThemeVariant = theme;
        return (vm, w);
    }

    [AvaloniaFact]
    public async Task Browse_Query_And_Palette()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var tag = theme == ThemeVariant.Dark ? "dark" : "light";
            var (vm, w) = StartApp(theme);

            // Explorer: connect and drill down to shop.orders
            var root = vm.Explorer.Roots.Single();
            await vm.Explorer.ExpandAsync(root);
            var db = root.Children!.First(c => c.Type == NodeType.Database && c.Database == profile!.Database);
            await vm.Explorer.ExpandAsync(db);
            var shop = db.Children!.First(c => c.Object?.Name == "shop");
            await vm.Explorer.ExpandAsync(shop);
            var tables = shop.Children!.First(c => c.FolderKind == "tables");
            await vm.Explorer.ExpandAsync(tables);
            var orders = tables.Children!.First(c => c.Object?.Name == "orders");
            await vm.Explorer.ExpandAsync(orders);
            var cols = orders.Children!.First(c => c.FolderKind == "columns");
            await vm.Explorer.ExpandAsync(cols);
            vm.Explorer.Selected = orders;
            Assert.Contains(vm.Explorer.Visible, n => n.Label == "customer_id");

            // Open table data
            await ExplorerActions.DefaultAsync(orders, vm);
            var tableDoc = Assert.IsType<TableDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => tableDoc.DataSource != null && !tableDoc.IsLoading);
            Assert.Equal(1000, tableDoc.DataSource!.RowCount);
            Assert.True(tableDoc.HasMore);
            await tableDoc.SortByAsync("total", false);
            await tableDoc.SortByAsync("total", false);
            await WaitFor(() => !tableDoc.IsLoading);
            Assert.Contains("ORDER BY total DESC", tableDoc.LastSql);
            Shots.Save(w, $"table-{tag}.png");

            tableDoc.SelectedTab = 1;
            await WaitFor(() => tableDoc.StructureTables.Count > 0);
            Shots.Save(w, $"structure-{tag}.png");
            tableDoc.SelectedTab = 2;
            await WaitFor(() => tableDoc.Ddl.Length > 0);
            Assert.Contains("CREATE TABLE shop.orders", tableDoc.Ddl);
            Shots.Save(w, $"ddl-{tag}.png");

            // Query editor
            var q = vm.OpenQuery(profile, profile!.Database, "select c.name, o.status, count(*) as orders, sum(o.total) as total\nfrom shop.orders o\njoin shop.customers c on c.id = o.customer_id\ngroup by 1, 2\norder by total desc;\n\nselect 1/0;");
            await WaitFor(() => q.HasConnection && q.Host != null);
            await q.RunAsync(all: true);
            await WaitFor(() => !q.IsRunning);
            Assert.Single(q.Results);
            Assert.True(q.HasErrors);
            q.SelectedResult = q.Results[0];
            Shots.Save(w, $"query-{tag}.png");
            var nameWidth = q.Results[0].Source.Columns[0].Width;
            Assert.True(nameWidth > 100, $"name column width {nameWidth}");
            q.ShowMessagesTabCommand.Execute(null);
            Shots.Save(w, $"messages-{tag}.png");

            // Function document
            var fnNode = shop.Children!.First(c => c.FolderKind == "functions").Children!.First();
            await ExplorerActions.DefaultAsync(fnNode, vm);
            var objDoc = Assert.IsType<ObjectDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => objDoc.Ddl.Length > 0);
            Assert.Contains("CREATE OR REPLACE FUNCTION shop.add", objDoc.Ddl);

            // Command palette
            await WaitFor(() => AppServices.Caches.TryGet(q.Server!, profile.Database) != null);
            vm.Palette.Open("");
            vm.Palette.Query = "ordsum";
            Assert.Equal("order_summary", vm.Palette.Items.First().Title);
            Shots.Save(w, $"palette-{tag}.png");
            vm.Palette.Close();

            // History
            vm.OpenHistory();
            Shots.Save(w, $"history-{tag}.png");

            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public void Connection_Dialog_Renders()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var vm = new ConnectionEditorViewModel(null) { Host = "db.example.com", Name = "Production EU", Environment = DbMaster.Core.Connections.EnvironmentTag.Production };
        var w = new ConnectionDialog { DataContext = vm };
        w.Show();
        vm.Url = "postgresql://app:secret@db.example.com:6432/sales?sslmode=require";
        Assert.Equal("6432", vm.Port);
        Assert.Equal("sales", vm.Database);
        Assert.Equal(DbMaster.Core.Connections.SslModeOption.Require, vm.SslMode);
        Shots.Save(w, "connection-dialog.png");
        w.Close();
    }

    [AvaloniaFact]
    public void Welcome_Screen_Renders()
    {
        UiFixture.Profile(); // make sure the fixture folder exists first, so it can be restored afterwards
        try
        {
            AppServices.InitForTests(Path.Combine(Path.GetTempPath(), "dbmaster-ui-empty-" + Environment.ProcessId));
            AppServices.Settings.RestoreSession = false;
            var (vm, w) = StartApp(ThemeVariant.Dark, 1200, 700);
            Shots.Save(w, "welcome.png");
            w.Close();
        }
        finally
        {
            // Re-point services (data folder, key file, profiles) to the fixture for the other tests.
            UiFixture.Reset();
        }
    }
}
