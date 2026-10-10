using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using DbMaster.App.Admin;
using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class AdminUiTests
{
    [AvaloniaFact]
    public async Task Monitor_Dashboard_Activity_And_Pages()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        foreach (var theme in new[] { ThemeVariant.Dark, ThemeVariant.Light })
        {
            var tag = theme == ThemeVariant.Dark ? "dark" : "light";
            var (vm, w) = StartApp(theme);
            var server = await AppServices.Servers.OpenAsync(profile!);
            var t = new DbTarget(profile!, server!, profile!.Database);
            await AdminActions.OpenMonitorAsync(vm, t);
            var mon = Assert.IsType<MonitorViewModel>(vm.ActiveDocument);
            mon.Interval = 1;

            // background load so the charts move
            using var cts = new CancellationTokenSource();
            var load = Task.Run(async () =>
            {
                await using var c = await server!.OpenConnectionAsync(profile.Database);
                var rnd = new Random(1);
                while (!cts.IsCancellationRequested)
                {
                    await new NpgsqlCommand($"update shop.orders set note = 'n{rnd.Next()}' where id = {rnd.Next(1, 20000)}", c).ExecuteNonQueryAsync();
                    await new NpgsqlCommand("select count(*) from shop.orders where total > 100", c).ExecuteScalarAsync();
                    await Task.Delay(rnd.Next(5, 40));
                }
            });
            await Task.Delay(200);
            await using var sleeper = await server!.OpenConnectionAsync(profile.Database);
            var sleeping = new NpgsqlCommand("select pg_sleep(30) /* long report */", sleeper).ExecuteScalarAsync();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 9000) { Dispatcher.UIThread.RunJobs(); await Task.Delay(50); }
            Assert.NotEqual("–", mon.Tiles[0].Value);
            Shots.Save(w, $"monitor-dashboard-{tag}.png");

            mon.SelectedPage = mon.Pages.First(p => p.Key == "activity");
            await WaitFor(() => mon.PageSource != null && mon.CellOf(0, "pid") != null);
            int row = Enumerable.Range(0, mon.PageSource!.RowCount).First(i => mon.CellOf(i, "query")?.Contains("long report") == true);
            Shots.Save(w, $"monitor-activity-{tag}.png");
            await mon.CancelAsync(int.Parse(mon.CellOf(row, "pid")!), terminate: false);
            await Assert.ThrowsAsync<PostgresException>(() => sleeping);

            foreach (var key in new[] { "locks", "statements", "progress", "tables", "indexes", "settings", "roles", "privileges", "replication", "server", "hba", "logs" })
            {
                if (key == "privileges") mon.PrivilegeSchema = "shop";
                mon.SelectedPage = mon.Pages.First(p => p.Key == key);
                await Task.Delay(150);
                await WaitFor(() => mon.PageSource is { RowCount: > 0 } || mon.PageError != null || mon.StatementsMissing || key is "logs" or "replication" or "locks" or "progress", 8000);
                if (key is "settings" or "tables" or "privileges" or "server") Assert.True(mon.PageSource is { RowCount: > 0 }, key + ": " + mon.PageError);
                if (key == "settings" && tag == "dark") Shots.Save(w, "monitor-settings.png");
                if (key == "privileges" && tag == "dark") Shots.Save(w, "monitor-privileges.png");
            }
            cts.Cancel();
            await load;
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Maintenance_Runs_As_Background_Task()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        Features.Register();
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            var (vm, w) = StartApp(ThemeVariant.Dark);
            var server = await AppServices.Servers.OpenAsync(profile!);
            var t = new DbTarget(profile!, server!, profile!.Database);
            var n = TaskCenter.Tasks.Count;
            Assert.True(await MaintenanceForm.ShowAsync(vm, t, new() { "shop.orders", "shop.customers" }, "VACUUM", null));
            Assert.Contains("VACUUM (ANALYZE, VERBOSE) shop.orders;", FormDialog.LastHeadlessSql);
            await WaitFor(() => TaskCenter.Tasks.Count > n && !TaskCenter.Tasks[0].IsRunning, 30000);
            Assert.Equal(BgState.Succeeded, TaskCenter.Tasks[0].State);
            Assert.Contains(TaskCenter.Tasks[0].Log, l => l.Contains("vacuuming", StringComparison.OrdinalIgnoreCase));
            await vm.ShutdownAsync();
            w.Close();
        }
        finally { Dialogs.TestConfirmHandler = null; }
    }
}
