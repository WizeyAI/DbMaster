using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using DbMaster.App.Admin;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class TabCloseUiTests
{
    // Regression: closing the active query tab (e.g. one opened from the monitor) threw a NullReferenceException
    // from the closed tab's view, and the tab's connection was not released.
    [AvaloniaFact]
    public async Task Closing_Active_Query_Tab_Opened_From_Monitor()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Dark);
        try
        {
            var server = await AppServices.Servers.OpenAsync(profile!);
            await AdminActions.OpenMonitorAsync(vm, new DbTarget(profile!, server!, profile!.Database));
            var mon = Assert.IsType<MonitorViewModel>(vm.ActiveDocument);
            await WaitFor(() => true);

            for (int round = 0; round < 2; round++)
            {
                var q = vm.OpenQuery(profile, profile.Database, "select pid, state, query from pg_stat_activity;");
                await WaitFor(() => q.HasConnection && q.Host != null);
                Assert.Same(q, vm.ActiveDocument);
                await vm.CloseDocumentCommand.ExecuteAsync(q);
                Dispatcher.UIThread.RunJobs();
                Assert.DoesNotContain(q, vm.Documents);
                Assert.Same(mon, vm.ActiveDocument);
                Assert.Null(q.Host);
            }

            // switching between the monitor and a query tab afterwards still works
            var q2 = vm.OpenQuery(profile, profile.Database, "select 1;");
            await WaitFor(() => q2.Host != null);
            vm.ActiveDocument = mon;
            vm.ActiveDocument = q2;
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }
}
