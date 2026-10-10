using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Sql;
using Material.Icons;

namespace DbMaster.App.Admin;

/// <summary>Phase 4 registration: monitor documents, maintenance menus, toolbar and palette entries.</summary>
public static class AdminActions
{
    public static void Register()
    {
        ViewLocator.Register<MonitorViewModel>(() => new MonitorView());
        ExplorerActions.Extensions.Add(Build);
        Views.MainWindow.ToolbarExtensions.Insert(0, new ToolbarItem { Icon = MaterialIconKind.MonitorDashboard, Tip = "Server monitor", Click = m => _ = OpenMonitorAsync(m, m.CurrentTarget()) });
        CommandPaletteViewModel.CommandProviders.Add(main => new[]
        {
            new PaletteItem("Server monitor", "Dashboard, activity, locks, statements, configuration", MaterialIconKind.MonitorDashboard, () => OpenMonitorAsync(main, main.CurrentTarget())) with { Menu = "Tools" },
        });
    }

    public static async Task OpenMonitorAsync(MainViewModel main, DbTarget? t, string? page = null)
    {
        if (t == null) { await Dialogs.InfoAsync("Server monitor", "Select a connected server or database first."); return; }
        var existing = main.Documents.OfType<MonitorViewModel>().FirstOrDefault(d => d.Target.Profile.Id == t.Profile.Id);
        var vm = existing ?? main.Add(new MonitorViewModel(t));
        main.ActiveDocument = vm;
        if (existing == null) await vm.StartAsync();
        if (page != null) vm.SelectedPage = vm.Pages.First(p => p.Key == page);
    }

    private static IEnumerable<MenuAction> Build(ExplorerNode node, MainViewModel main)
    {
        var t = node.Target;
        if (t == null) yield break;
        var o = node.Object;
        if (node.Type is NodeType.Connection or NodeType.Database)
        {
            yield return MenuAction.Sub("Monitor", MaterialIconKind.MonitorDashboard,
                new("Dashboard", () => OpenMonitorAsync(main, t), MaterialIconKind.MonitorDashboard),
                new("Activity", () => OpenMonitorAsync(main, t, "activity"), MaterialIconKind.Pulse),
                new("Locks", () => OpenMonitorAsync(main, t, "locks"), MaterialIconKind.LockOutline),
                new("Top statements", () => OpenMonitorAsync(main, t, "statements"), MaterialIconKind.ChartBar),
                new("Configuration", () => OpenMonitorAsync(main, t, "settings"), MaterialIconKind.Cog),
                new("Roles and privileges", () => OpenMonitorAsync(main, t, "roles"), MaterialIconKind.AccountGroup));
            if (node.Type == NodeType.Database)
                yield return MenuAction.Sub("Maintenance", MaterialIconKind.Broom,
                    new("Vacuum database…", () => MaintenanceForm.ShowAsync(main, t, new(), "VACUUM", null), MaterialIconKind.Broom),
                    new("Analyze database…", () => MaintenanceForm.ShowAsync(main, t, new(), "ANALYZE", null), MaterialIconKind.ChartBar),
                    new("Reindex database…", () => MaintenanceForm.ShowAsync(main, t, new(), "REINDEX", null), MaterialIconKind.SortAscending));
            yield break;
        }
        if (o == null) yield break;
        if (o.Kind is ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.MaterializedView)
        {
            yield return MenuAction.Sub("Maintenance", MaterialIconKind.Broom,
                new("Vacuum…", () => MaintenanceForm.ShowAsync(main, t, new() { o.QualifiedName }, "VACUUM", null), MaterialIconKind.Broom),
                new("Analyze…", () => MaintenanceForm.ShowAsync(main, t, new() { o.QualifiedName }, "ANALYZE", null), MaterialIconKind.ChartBar),
                new("Reindex…", () => MaintenanceForm.ShowAsync(main, t, new() { o.QualifiedName }, "REINDEX", "TABLE"), MaterialIconKind.SortAscending),
                new("Cluster…", () => MaintenanceForm.ShowAsync(main, t, new() { o.QualifiedName }, "CLUSTER", null), MaterialIconKind.SortAscending));
        }
        else if (o.Kind == ObjectKind.Index)
            yield return new("Reindex…", () => MaintenanceForm.ShowAsync(main, t, new() { Ident.Qualified(o.Schema, o.Name) }, "REINDEX", "INDEX"), MaterialIconKind.SortAscending);
        else if (o.Kind == ObjectKind.Schema)
            yield return new("Reindex schema…", () => MaintenanceForm.ShowAsync(main, t, new() { Ident.Quote(o.Name) }, "REINDEX", "SCHEMA"), MaterialIconKind.SortAscending);
    }
}
