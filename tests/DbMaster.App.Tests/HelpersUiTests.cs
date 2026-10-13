using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DbMaster.App.Controls;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.App.Views;
using DbMaster.Core.Catalog;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class HelpersUiTests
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

    [AvaloniaFact]
    public async Task Date_Helpers_In_Grid_And_Sql_Editor_And_Explorer_Menu()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Light, width: 900);
        Dialogs.TestConfirmHandler = (_, _) => Task.FromResult(true);
        try
        {
            // right-click on a tree item opens its menu again
            var root = vm.Explorer.Roots.Single(r => r.Profile.Id == profile!.Id);
            await vm.Explorer.ExpandAsync(root);
            await WaitFor(() => true);
            var explorer = w.GetVisualDescendants().OfType<ExplorerView>().Single();
            var item = explorer.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ExplorerNode { Type: NodeType.Database });
            var at = item.TranslatePoint(new Point(40, item.Bounds.Height / 2), w)!.Value;
            w.MouseDown(at, MouseButton.Right);
            w.MouseUp(at, MouseButton.Right);
            await WaitFor(() => explorer.LastMenu is { IsOpen: true });
            Assert.Contains(explorer.LastMenu!.Items.OfType<MenuItem>(), m => (m.Header as string)?.Contains("Properties") == true);
            explorer.LastMenu.Close();

            // the table filter bar keeps its labels inside the boxes, so nothing overlaps in a narrow window
            var t = new DbTarget(profile!, (await AppServices.Servers.OpenAsync(profile!))!, profile!.Database);
            var customers = (await new CatalogService(t.Server, t.Database).ResolveRelationAsync("shop", "customers"))!;
            await vm.OpenTableAsync(t, customers, "id = 1");
            var doc = Assert.IsAssignableFrom<TableDocumentViewModel>(vm.ActiveDocument);
            await WaitFor(() => doc.DataSource != null && !doc.IsLoading);
            await WaitFor(() => true);
            var view = w.GetVisualDescendants().OfType<TableDocumentView>().First(v => v.IsEffectivelyVisible);
            var boxes = view.GetVisualDescendants().OfType<TextBox>().Where(b => b.InnerLeftContent is TextBlock).ToList();
            Assert.Equal(2, boxes.Count);
            // in a narrow window the filter row moves under the buttons instead of being squeezed out
            Assert.All(boxes, b => Assert.True(b.Bounds.Width >= 150, $"filter box {b.Bounds.Width}"));
            var where = boxes[0].TranslatePoint(new Point(0, 0), w)!.Value;
            var firstButton = view.FindControl<StackPanel>("DataToolbarLeft")!.TranslatePoint(new Point(0, 0), w)!.Value;
            Assert.True(where.Y > firstButton.Y + 20, $"filter row below the buttons ({where.Y} vs {firstButton.Y})");
            Shots.Save(w, "filter-bar-narrow.png");

            // value helper on a timestamptz cell: pick a date and time, apply, save
            var grid = view.GetVisualDescendants().OfType<DataGridView>().First(g => g.IsEffectivelyVisible);
            int col = doc.DataSource!.Columns.ToList().FindIndex(c => c.Name == "created_at");
            grid.SelectCell(0, col);
            var surface = grid.GetVisualDescendants().OfType<GridSurface>().Single();
            surface.Focus();
            w.KeyPressQwerty(PhysicalKey.F4, RawInputModifiers.None);
            await WaitFor(() => surface.OpenHelper != null);
            var helper = surface.OpenHelper!;
            Assert.Equal(ValueHelperPanel.HelperKind.Temporal, helper.Kind);
            helper.SetDateTime(new DateTime(2026, 10, 11, 8, 30, 0), "+03:00");
            Assert.Equal("2026-10-11 08:30:00+03:00", helper.Result);
            helper.SetUnix("1700000000");
            Assert.Equal("2023-11-15 01:13:20+03:00", helper.Result); // Unix time shown in the chosen offset
            await WaitFor(() => true);
            Shots.Save(w, "value-helper-timestamp.png");
            // calendar and fields side by side, none of them cut off by the flyout or the window
            var presenter = helper.FindAncestorOfType<FlyoutPresenter>()!;
            foreach (var box in helper.GetVisualDescendants().OfType<TextBox>())
            {
                var right = box.TranslatePoint(new Point(box.Bounds.Width, 0), presenter)!.Value.X;
                Assert.True(right <= presenter.Bounds.Width, $"a helper field ends at {right}, outside the flyout ({presenter.Bounds.Width})");
            }
            Assert.True(helper.Bounds.Height < 480, $"helper is {helper.Bounds.Height}px tall");
            helper.SetDateTime(new DateTime(2026, 10, 11, 8, 30, 0), "+03:00");
            helper.ApplyResult();
            Assert.Equal("2026-10-11 08:30:00+03:00", doc.DataSource!.GetCell(0, col));
            await doc.SaveChangesAsync();
            Assert.Equal(0, doc.PendingChanges);
            Assert.Equal(new DateTime(2026, 10, 11, 5, 30, 0, DateTimeKind.Utc), (await Scalar<DateTime>("select created_at from shop.customers where id = 1")).ToUniversalTime());

            // SQL editor: created_at >= | offers the calendar first; picking inserts a literal
            var q = vm.OpenQuery(profile, profile.Database, "select * from shop.customers where created_at >= ", "Dates");
            await WaitFor(() => q.Host != null && q.HasConnection && q.Schema != null);
            var editor = w.GetVisualDescendants().OfType<SqlEditor>().First(e => e.IsEffectivelyVisible);
            editor.CaretOffset = editor.Text.Length;
            editor.FocusEditor();
            w.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.Control);
            await WaitFor(() => editor.CompletionLabels.Count > 0);
            Assert.Equal("Pick date and time…", editor.CompletionLabels[0]);
            Assert.Contains("now() - interval '7 days'", editor.CompletionLabels);
            w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            editor.OpenPicker(unixFirst: false);
            await WaitFor(() => editor.PickerPanel != null);
            editor.PickerPanel!.SetDateTime(new DateTime(2026, 10, 1), "+03:00");
            await WaitFor(() => true);
            Shots.Save(w, "sql-date-picker.png");
            editor.PickerPanel.ApplyResult();
            Assert.EndsWith(">= '2026-10-01 00:00:00+03:00'", editor.Text);
            await q.RunAsync(true);
            await WaitFor(() => !q.IsRunning && q.Results.Count > 0);

            // View menu: no Mica item
            var view2 = w.FindControl<Menu>("MainMenu")!.Items.OfType<MenuItem>().Single(m => (string)m.Header! == "_View");
            Assert.DoesNotContain(view2.Items.OfType<MenuItem>(), m => ((string)m.Header!).Contains("Mica"));
        }
        finally
        {
            Dialogs.TestConfirmHandler = null;
            await vm.ShutdownAsync();
            w.Close();
        }
    }
}
