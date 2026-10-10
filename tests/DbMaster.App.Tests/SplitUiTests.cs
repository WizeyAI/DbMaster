using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.App.Views;
using DbMaster.Core.Storage;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class SplitUiTests
{
    private static Control ViewOf(MainWindow w, DocumentViewModel d) =>
        w.HostOf(d)!.Children.OfType<Border>().Single(b => b.Child?.DataContext == d).Child!;

    [AvaloniaFact]
    public async Task Split_Move_Focus_And_Merge_Keep_Views_Alive()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Dark);

        var q1 = vm.OpenQuery(profile, profile!.Database, "select id, name, email from shop.customers order by id limit 200;", "Customers");
        await WaitFor(() => q1.Host != null);
        var q2 = vm.OpenQuery(profile, profile.Database, "select status, count(*), sum(total) from shop.orders group by status order by 1;", "Orders by status");
        await WaitFor(() => q1.HasConnection && q2.HasConnection && q1.Host != null && q2.Host != null);
        vm.ActiveDocument = q1;
        await q1.RunAsync(true);
        vm.ActiveDocument = q2;
        await q2.RunAsync(true);
        await WaitFor(() => q1.Results.Count > 0 && q2.Results.Count > 0 && !q1.IsRunning && !q2.IsRunning);
        q2.Host!.Insert("\n-- edited before the split");
        var viewBefore = ViewOf(w, q2);
        var textBefore = q2.Host.Text;

        // split right: the active tab moves to the second pane, both stay visible
        vm.SplitRightCommand.Execute(null);
        await WaitFor(() => true);
        Assert.True(vm.IsSplit);
        Assert.Equal(new[] { q1 }, vm.PrimaryDocuments);
        Assert.Equal(new[] { q2 }, vm.SecondaryDocuments);
        Assert.True(q1.IsShown && q2.IsShown);
        Assert.Same(q2, vm.ActiveDocument);
        Assert.Equal(1, vm.FocusedPane);
        Assert.Same(w.FindControl<Panel>("PaneBHost"), w.HostOf(q2));
        Assert.Same(viewBefore, ViewOf(w, q2));
        Assert.Equal(textBefore, q2.Host.Text);
        Assert.Single(q2.Results);
        Assert.Equal(3, w.FindControl<Grid>("EditorArea")!.ColumnDefinitions.Count);
        Assert.True(w.FindControl<Avalonia.Controls.Shapes.Rectangle>("PaneBFocus")!.IsVisible);
        Shots.Save(w, "split-right.png");

        // focus moves with clicks / F6; new tabs open in the focused pane
        vm.FocusOtherPaneCommand.Execute(null);
        Assert.Same(q1, vm.ActiveDocument);
        Assert.Equal(0, vm.FocusedPane);
        var q3 = vm.OpenQuery(profile, profile.Database, "select now();", "Third");
        Assert.Equal(0, q3.Pane);
        Assert.Contains(q3, vm.PrimaryDocuments);
        Assert.True(q2.IsShown, "the other pane keeps showing its tab");
        Assert.False(q1.IsShown);

        // tab switching stays inside the focused pane
        vm.NextDocumentCommand.Execute("1");
        Assert.Contains(vm.ActiveDocument, vm.PrimaryDocuments);

        // move a tab across; its view instance travels with it
        var q1View = ViewOf(w, q1);
        vm.MoveToOtherPaneCommand.Execute(q1);
        Assert.Equal(1, q1.Pane);
        Assert.Same(q1View, ViewOf(w, q1));
        Assert.Equal(new[] { q1, q2 }, vm.SecondaryDocuments);
        Assert.Same(q1, vm.ActiveDocument);

        // closing the last tab of a pane merges back to one pane
        await vm.CloseDocumentAsync(q3);
        Assert.False(vm.IsSplit);
        Assert.Equal(new[] { q1, q2 }, vm.PrimaryDocuments);
        Assert.Empty(vm.SecondaryDocuments);
        Assert.Same(w.FindControl<Panel>("PaneAHost"), w.HostOf(q1));
        Assert.Single(vm.Documents, d => d.IsShown);

        // split down stacks the panes
        vm.ActiveDocument = q2;
        vm.SplitDownwardCommand.Execute(null);
        await WaitFor(() => true);
        Assert.True(vm.IsSplit && vm.SplitDown);
        Assert.Equal(3, w.FindControl<Grid>("EditorArea")!.RowDefinitions.Count);
        Assert.Empty(w.FindControl<Grid>("EditorArea")!.ColumnDefinitions);
        Assert.Same(viewBefore, ViewOf(w, q2));
        Shots.Save(w, "split-down.png");

        // shortcuts are registered
        Assert.Contains(w.KeyBindings, k => k.Gesture.ToString() == "F6");
        Assert.Contains(w.KeyBindings, k => k.Command == vm.SplitRightCommand);

        vm.Unsplit();
        Assert.False(vm.IsSplit);
        Assert.All(vm.Documents, d => Assert.Equal(0, d.Pane));
        await vm.ShutdownAsync();
        w.Close();
    }

    [AvaloniaFact]
    public async Task Split_Is_Restored_With_The_Session()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        Features.Register();
        AppServices.Settings.RestoreSession = false;
        var (vm, w) = StartApp(ThemeVariant.Light);
        try
        {
            var a = vm.OpenQuery(profile, profile!.Database, "select 1;", "Left");
            await WaitFor(() => a.Host != null);
            var b = vm.OpenQuery(profile, profile.Database, "select 2;", "Right");
            vm.SplitRightCommand.Execute(null);
            vm.SplitRatio = 0.62;
            await WaitFor(() => a.Host != null && b.Host != null);
            var st = vm.CaptureSession();
            await vm.ShutdownAsync();
            w.Close();

            (vm, w) = StartApp(ThemeVariant.Light);
            vm.RestoreSession(st);
            await WaitFor(() => vm.Documents.Count == 2);
            Assert.True(vm.IsSplit);
            Assert.False(vm.SplitDown);
            Assert.Equal(0.62, vm.SplitRatio, 3);
            Assert.Equal("Left", Assert.Single(vm.PrimaryDocuments).Title);
            Assert.Equal("Right", Assert.Single(vm.SecondaryDocuments).Title);
            Assert.True(vm.Documents.All(d => d.IsShown));
            await WaitFor(() => true);
            Shots.Save(w, "split-restored-light.png");
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }
}
