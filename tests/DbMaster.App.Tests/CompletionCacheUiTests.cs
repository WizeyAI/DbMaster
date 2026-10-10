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
using DbMaster.Core.Transfer;
using Npgsql;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class CompletionCacheUiTests
{
    [AvaloniaFact]
    public async Task CtrlSpace_Lists_Objects_And_Cache_Follows_Outside_Ddl()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Dark);
        NpgsqlConnection? outside = null;
        try
        {
            var q = vm.OpenQuery(profile, profile!.Database, "select * from shop.cust", "Completion");
            await WaitFor(() => q.HasConnection && q.Host != null);
            var editor = w.GetVisualDescendants().OfType<SqlEditor>().First(e => e.IsEffectivelyVisible);
            editor.CaretOffset = editor.Text.Length;
            editor.FocusEditor();

            // Ctrl+Space right after connecting: waits for the first snapshot instead of showing only keywords
            w.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.Control);
            await WaitFor(() => editor.CompletionLabels.Count > 0);
            Assert.Equal("customers", editor.CompletionLabels[0]);
            Shots.Save(w, "completion-ctrl-space.png");
            w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

            // a table created by someone else is picked up by the periodic check, without blanking completion
            var server = q.Server!;
            var before = AppServices.Caches.TryGet(server, profile.Database)!;
            Assert.False(await AppServices.Caches.CheckForChangesAsync(server, profile.Database));
            outside = await server.OpenConnectionAsync(profile.Database);
            await using (var cmd = new NpgsqlCommand("create table shop.customer_notes(id int, customer_id bigint, note text)", outside))
                await cmd.ExecuteNonQueryAsync();
            Assert.True(await AppServices.Caches.CheckForChangesAsync(server, profile.Database));
            Assert.NotNull(AppServices.Caches.TryGet(server, profile.Database)); // old snapshot stays usable meanwhile
            var after = await AppServices.Caches.GetAsync(server, profile.Database);
            Assert.NotSame(before, after);
            Assert.Contains(after.Relations, r => r.Name == "customer_notes");
            Assert.Same(after, AppServices.Caches.TryGet(server, profile.Database));
            Assert.False(await AppServices.Caches.CheckForChangesAsync(server, profile.Database));

            editor.Text = "select * from shop.customer_n";
            editor.CaretOffset = editor.Text.Length;
            editor.FocusEditor();
            w.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.Control);
            await WaitFor(() => editor.CompletionLabels.Count > 0);
            Assert.Contains("customer_notes", editor.CompletionLabels);
        }
        finally
        {
            if (outside != null)
            {
                await using (var cmd = new NpgsqlCommand("drop table if exists shop.customer_notes", outside)) await cmd.ExecuteNonQueryAsync();
                await outside.DisposeAsync();
            }
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Ctrl_Click_Picks_Non_Adjacent_Columns_For_Copy_With_Headers()
    {
        var src = GridTests.BigSource(50);
        var grid = new DataGridView { Source = src };
        var w = new Window { Width = 1000, Height = 500, Content = grid };
        w.Show();
        w.CaptureRenderedFrame();

        // Ctrl+click the headers of "email" and "created_at" (columns 1 and 4)
        grid.SelectCell(0, 1);
        grid.ToggleColumn(1);
        grid.ToggleColumn(4);
        Assert.Equal(new[] { 1, 4 }, grid.SelectedColumns);
        var (cols, rows) = grid.GetSelectionData();
        Assert.Equal(new[] { "email", "created_at" }, cols.Select(c => c.Name));
        Assert.Equal(50, rows.Count);
        Assert.Equal(new[] { "user0@example.com", "2026-10-10 12:00:00+00" }, rows[0]);
        var tsv = TextFormats.Format(TextFormat.Tsv, cols, rows, true, "t", "");
        Assert.StartsWith("email\tcreated_at\nuser0@example.com\t2026-10-10 12:00:00+00\n", tsv.Replace("\r\n", "\n"));
        Shots.Save(w, "grid-pick-columns.png");

        // Ctrl+click again removes a column; a plain click starts over
        grid.ToggleColumn(1);
        Assert.Equal(new[] { 4 }, grid.SelectedColumns);
        grid.SelectCell(3, 2);
        Assert.Equal(new[] { 2 }, grid.SelectedColumns);

        // real mouse: drag-free path through the pointer handlers. Ctrl+click a cell keeps the selected rows.
        var surface = grid.GetVisualDescendants().OfType<GridSurface>().Single();
        var origin = surface.TranslatePoint(new Point(0, 0), w)!.Value;
        double y = surface.HeaderHeight + surface.RowHeight * 3 + surface.RowHeight / 2;
        w.MouseDown(origin + new Point(surface.GutterWidth + 5, y), MouseButton.Left, RawInputModifiers.None);
        w.MouseUp(origin + new Point(surface.GutterWidth + 5, y), MouseButton.Left, RawInputModifiers.None);
        Assert.Equal(0, grid.CurrentColumn);
        double far = surface.GutterWidth + src.Columns.Take(3).Sum(c => c.Width) + 5; // inside column 3
        w.MouseDown(origin + new Point(far, y), MouseButton.Left, RawInputModifiers.Control);
        w.MouseUp(origin + new Point(far, y), MouseButton.Left, RawInputModifiers.Control);
        Assert.Equal(new[] { 0, 3 }, grid.SelectedColumns);
        Assert.Equal((3, 3), (grid.Selection.r0, grid.Selection.r1));
        // header Ctrl+click takes whole columns
        w.MouseDown(origin + new Point(far, surface.HeaderHeight / 2), MouseButton.Left, RawInputModifiers.Control);
        w.MouseUp(origin + new Point(far, surface.HeaderHeight / 2), MouseButton.Left, RawInputModifiers.Control);
        Assert.Equal(new[] { 0 }, grid.SelectedColumns);
        double amount = surface.GutterWidth + src.Columns.Take(2).Sum(c => c.Width) + 5;
        w.MouseDown(origin + new Point(amount, surface.HeaderHeight / 2), MouseButton.Left, RawInputModifiers.Control);
        w.MouseUp(origin + new Point(amount, surface.HeaderHeight / 2), MouseButton.Left, RawInputModifiers.Control);
        Assert.Equal(new[] { 0, 2 }, grid.SelectedColumns);
        Assert.Equal((0, 49), (grid.Selection.r0, grid.Selection.r1));

        // Ctrl+Shift+C copies just those columns with their headers
        surface.Focus();
        w.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift);
        var cb = TopLevel.GetTopLevel(grid)!.Clipboard!;
        string? text = null;
        await WaitFor(() => { text = Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(cb).GetAwaiter().GetResult(); return text != null; }, 3000);
        Assert.StartsWith("id\tamount\n1\t0.00\n", text!.Replace("\r\n", "\n"));
        w.Close();
    }
}
