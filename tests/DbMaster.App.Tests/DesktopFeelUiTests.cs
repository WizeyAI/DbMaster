using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DbMaster.App.Controls;
using DbMaster.App.Forms;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.App.Views;
using DbMaster.Core.Storage;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

/// <summary>Context menus, popups, dialogs, density and responsiveness of the desktop UI.</summary>
public class DesktopFeelUiTests
{
    private static async Task<(MainViewModel vm, MainWindow w, ExplorerNode tables)> Boot(ThemeVariant theme)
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
        var tables = shop.Children!.First(c => c.FolderKind == "tables");
        await vm.Explorer.ExpandAsync(tables);
        await WaitFor(() => true);
        return (vm, w, tables);
    }

    private static ListBoxItem Row(Window w, Func<ExplorerNode, bool> match) =>
        w.GetVisualDescendants().OfType<ExplorerView>().Single().GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ExplorerNode n && match(n));

    private static void RightClick(Window w, Control c, double x)
    {
        var at = c.TranslatePoint(new Point(x, c.Bounds.Height / 2), w)!.Value;
        w.MouseDown(at, MouseButton.Right);
        w.MouseUp(at, MouseButton.Right);
    }

    [AvaloniaFact]
    public async Task Right_Click_On_Tree_Objects_Opens_Their_Menu()
    {
        var (vm, w, tables) = await Boot(ThemeVariant.Light);
        try
        {
            var explorer = w.GetVisualDescendants().OfType<ExplorerView>().Single();

            // a table row: its own actions, anchored to the tree (which outlives recycled rows)
            RightClick(w, Row(w, n => n.Object?.Name == "customers"), 60);
            await WaitFor(() => explorer.LastMenu is { IsOpen: true });
            var menu = explorer.LastMenu!;
            var headers = menu.Items.OfType<MenuItem>().Select(m => (m.Header as string)?.Replace("__", "_")).ToList();
            Assert.Contains("Open data", headers);
            Assert.Contains("Query this table", headers);
            Assert.Equal("customers", vm.Explorer.Selected?.Object?.Name);
            Assert.Same(explorer.FindControl<ListBox>("Tree"), menu.Parent?.Parent); // menu → popup → tree

            // its items work
            menu.Items.OfType<MenuItem>().Single(m => (m.Header as string) == "Query this table").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await WaitFor(() => vm.ActiveDocument is QueryDocumentViewModel { Host: not null });
            Assert.Contains("FROM shop.customers", ((QueryDocumentViewModel)vm.ActiveDocument!).Host!.Text);
            menu.Close();
            await Task.Delay(350);

            // a right-click on the expand arrow opens the menu instead of expanding the node
            var views = tables.Parent!.Children!.First(c => c.FolderKind == "views");
            Assert.False(views.IsExpanded);
            RightClick(w, Row(w, n => n == views), views.Indent + 10);
            await WaitFor(() => explorer.LastMenu is { IsOpen: true } m && m != menu);
            Assert.False(views.IsExpanded);
            Assert.Same(views, vm.Explorer.Selected);
            explorer.LastMenu!.Close();
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Expanding_And_Collapsing_Update_The_Tree_In_One_Step()
    {
        var (vm, w, tables) = await Boot(ThemeVariant.Light);
        try
        {
            vm.Explorer.Collapse(tables);
            var changes = new List<NotifyCollectionChangedEventArgs>();
            void Track(object? s, NotifyCollectionChangedEventArgs e) => changes.Add(e);
            vm.Explorer.Visible.CollectionChanged += Track;
            await vm.Explorer.ExpandAsync(tables);
            Assert.Single(changes);
            Assert.Equal(tables.Children!.Count, changes[0].NewItems!.Count);
            changes.Clear();
            vm.Explorer.Collapse(tables);
            Assert.Single(changes);
            Assert.Equal(tables.Children!.Count, changes[0].OldItems!.Count);
            vm.Explorer.Visible.CollectionChanged -= Track;
            Assert.DoesNotContain(vm.Explorer.Visible, n => n.Parent == tables);
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Completion_List_Has_A_Surface_And_Compact_Rows()
    {
        var (vm, w, _) = await Boot(ThemeVariant.Dark);
        try
        {
            var profile = UiFixture.Profile()!;
            var q = vm.OpenQuery(profile, profile.Database, "select * from shop.customers where created_at = ", "Completion surface");
            await WaitFor(() => q.Host != null && q.HasConnection && q.Schema != null);
            var editor = w.GetVisualDescendants().OfType<SqlEditor>().First(e => e.IsEffectivelyVisible);
            editor.CaretOffset = editor.Text.Length;
            editor.FocusEditor();
            await editor.ShowCompletionAsync();
            await WaitFor(() => editor.CompletionLabels.Count > 3);
            await WaitFor(() => true);
            Shots.Save(w, "completion-dates.png");

            var list = editor.Completion!.CompletionList.ListBox!;
            var frame = list.GetVisualDescendants().OfType<Border>().First(b => b.Name == "border");
            // the popup itself is transparent: the list must paint an opaque surface, or the editor shows through
            var bg = Assert.IsAssignableFrom<ISolidColorBrush>(frame.Background);
            Assert.Equal(255, bg.Color.A);
            var rows = list.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsVisible).ToList();
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.InRange(r.Bounds.Height, 18, 30));
            w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Properties_Form_Shows_The_Whole_Sql_Box()
    {
        var (vm, w, tables) = await Boot(ThemeVariant.Light);
        var prevOpened = Dialogs.DialogOpened;
        var prevConfirm = Dialogs.TestConfirmHandler;
        try
        {
            Window? dlg = null;
            Dialogs.DialogOpened = d => { prevOpened?.Invoke(d); dlg = d; };
            Dialogs.TestConfirmHandler = null; // the real dialog
            var customers = tables.Children!.First(c => c.Object?.Name == "customers");
            var shown = DdlActions.PropertiesAsync(vm, customers, customers.Target!, customers.Object!);
            await WaitFor(() => dlg is { IsVisible: true });
            await WaitFor(() => true);
            var dialog = dlg!;
            Shots.Save(dialog, "form-table-properties.png");

            var editor = dialog.GetVisualDescendants().OfType<SqlEditor>().Single();
            var frame = (Border)editor.Parent!;
            var footer = ((Grid)dialog.Content!).Children[1];
            double frameBottom = frame.TranslatePoint(new Point(0, frame.Bounds.Height), dialog)!.Value.Y;
            double footerTop = footer.TranslatePoint(new Point(0, 0), dialog)!.Value.Y;
            Assert.True(editor.Bounds.Height >= 100, $"SQL box is {editor.Bounds.Height}px tall");
            Assert.True(frameBottom <= footerTop, $"SQL box ends at {frameBottom}, below the footer at {footerTop}");
            Assert.Contains("Change a property", editor.Text);

            // the fields scroll instead of pushing the SQL box out when the window is short
            dialog.SizeToContent = SizeToContent.Manual;
            dialog.Height = 420;
            await WaitFor(() => true);
            frameBottom = frame.TranslatePoint(new Point(0, frame.Bounds.Height), dialog)!.Value.Y;
            footerTop = footer.TranslatePoint(new Point(0, 0), dialog)!.Value.Y;
            Assert.True(frameBottom <= footerTop, $"short window: SQL box ends at {frameBottom}, footer at {footerTop}");
            Assert.True(editor.Bounds.Height >= 70);
            dialog.Close();
            Assert.Null(await shown);
        }
        finally
        {
            Dialogs.DialogOpened = prevOpened;
            Dialogs.TestConfirmHandler = prevConfirm;
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Controls_Use_Desktop_Density()
    {
        var (vm, w, tables) = await Boot(ThemeVariant.Light);
        try
        {
            var profile = UiFixture.Profile()!;
            var q = vm.OpenQuery(profile, profile.Database, "select 1", "Density");
            await WaitFor(() => q.Host != null);
            await WaitFor(() => true);
            Assert.Equal(24, Row(w, n => n.Object?.Name == "customers").Bounds.Height);
            var view = w.GetVisualDescendants().OfType<QueryDocumentView>().First(v => v.IsEffectivelyVisible);
            var run = view.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && (b.Content as StackPanel)?.Children.OfType<TextBlock>().Any(t => t.Text == "Run") == true);
            Assert.InRange(run.Bounds.Height, 20, 28);
            var filter = w.GetVisualDescendants().OfType<ExplorerView>().Single().FindControl<TextBox>("FilterBox")!;
            Assert.InRange(filter.Bounds.Height, 20, 28);
            var combo = view.GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEffectivelyVisible);
            Assert.InRange(combo.Bounds.Height, 20, 28);
            Assert.InRange(w.FindControl<Menu>("MainMenu")!.Bounds.Height, 20, 30);
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public async Task Autosave_Writes_Only_When_The_Session_Changed()
    {
        var (vm, w, _) = await Boot(ThemeVariant.Light);
        try
        {
            var path = AppPaths.File("session.json");
            vm.SaveSession();
            var first = File.GetLastWriteTimeUtc(path);
            File.SetLastWriteTimeUtc(path, first.AddMinutes(-5)); // a rewrite would move it forward again
            vm.SaveSession();
            Assert.Equal(first.AddMinutes(-5), File.GetLastWriteTimeUtc(path));

            var profile = UiFixture.Profile()!;
            vm.OpenQuery(profile, profile.Database, "select 42 as autosave", "Autosave");
            await WaitFor(() => true);
            vm.SaveSession();
            Assert.True(File.GetLastWriteTimeUtc(path) > first.AddMinutes(-1));
            Assert.Contains("select 42 as autosave", File.ReadAllText(path));
        }
        finally
        {
            await vm.ShutdownAsync();
            w.Close();
        }
    }
}
