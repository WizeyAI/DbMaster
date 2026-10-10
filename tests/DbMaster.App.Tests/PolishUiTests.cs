using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using DbMaster.App.Controls.Data;
using DbMaster.App.Polish;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Ai;
using DbMaster.Core.Settings;
using static DbMaster.App.Tests.UiFlowTests;

namespace DbMaster.App.Tests;

public class PolishUiTests
{
    [AvaloniaFact]
    public async Task Settings_Pages_Render_And_Apply_Live()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var saved = (AppServices.Settings.GridFontSize, AppServices.Settings.AccentColor, AppServices.Settings.Density, AppServices.Settings.NullDisplay);
        try
        {
            var (vm, w) = StartApp(ThemeVariant.Dark);
            // a grid that should follow the settings
            var q = vm.OpenQuery(profile, profile!.Database, "select 1 as a, null as b");
            await WaitFor(() => q.HasConnection);
            await q.RunAsync(true);
            await WaitFor(() => q.Results.Count > 0 && !q.IsRunning);
            var grid = w.GetVisualDescendantsOf<DataGridView>().First();

            await PolishActions.OpenSettingsAsync(vm);
            var st = Assert.IsType<SettingsViewModel>(vm.ActiveDocument);
            await WaitFor(() => w.GetVisualDescendantsOf<SettingsView>().Any());
            foreach (var section in SettingsViewModel.Sections)
            {
                st.Section = section;
                await WaitFor(() => true);
                if (section.Key is "appearance" or "editor" or "grid" or "ai" or "keys") Shots.Save(w, $"settings-{section.Key}.png");
            }

            AppServices.Settings.GridFontSize = 15;
            AppServices.Settings.Density = Density.Compact;
            AppServices.Settings.NullDisplay = "∅";
            AppServices.Settings.AccentColor = "#14B8A6";
            st.Changed();
            Assert.Equal(15, grid.CellFontSize);
            Assert.True(grid.Compact);
            Assert.Equal("∅", grid.NullText);
            Assert.Equal(Color.Parse("#14B8A6"), (Color)Application.Current!.Resources["AccentColor"]!);
            st.Section = SettingsViewModel.Sections[1];
            st.Section = SettingsViewModel.Sections[0];
            await WaitFor(() => true);
            Shots.Save(w, "settings-accent-teal.png");

            AppServices.Settings.AccentColor = "";
            st.Changed();
            Assert.False(Application.Current!.Resources.ContainsKey("AccentColor"));

            // keymap: override and conflict detection
            AppServices.Settings.KeyBindings["newQuery"] = "Ctrl+Alt+N";
            st.Changed();
            Assert.Contains(w.KeyBindings, k => k.Gesture.ToString() == "Ctrl+Alt+N" && k.Command == vm.NewQueryTabCommand);
            Assert.DoesNotContain(w.KeyBindings, k => k.Gesture.ToString() == "Ctrl+T");
            AppServices.Settings.KeyBindings["history"] = "Ctrl+Alt+N";
            Assert.NotEmpty(Keymap.Conflicts());
            AppServices.Settings.KeyBindings.Clear();
            st.Changed();
            Assert.Contains(w.KeyBindings, k => k.Gesture.ToString() == "Ctrl+T");

            await vm.ShutdownAsync();
            w.Close();
        }
        finally
        {
            (AppServices.Settings.GridFontSize, AppServices.Settings.AccentColor, AppServices.Settings.Density, AppServices.Settings.NullDisplay) = saved;
            AppServices.Settings.KeyBindings.Clear();
            AppServices.ApplySettings();
        }
    }

    private static async IAsyncEnumerable<string> FakeAnswer(string prompt, SchemaContext schema, [EnumeratorCancellation] CancellationToken ct)
    {
        Assert.Contains("orders", schema.Text);
        var answer = prompt.Contains("failed")
            ? "The column is called `total`, not `amount`.\n\n```sql\nSELECT id, total FROM shop.orders ORDER BY total DESC LIMIT 5;\n```"
            : "This counts orders per customer.\n\n```sql\nSELECT c.name, count(o.id) AS orders\nFROM shop.customers c\nJOIN shop.orders o ON o.customer_id = c.id\nGROUP BY c.name\nORDER BY orders DESC\nLIMIT 10;\n```\n\nIt only reads data.";
        foreach (var chunk in answer.Chunk(12))
        {
            await Task.Delay(5, ct);
            yield return new string(chunk);
        }
    }

    [AvaloniaFact]
    public async Task Assistant_Streams_Answer_And_Inserts_Sql()
    {
        var profile = UiFixture.Profile();
        if (profile == null) Assert.Skip(UiFixture.SkipReason!);
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var (vm, w) = StartApp(ThemeVariant.Dark);
        try
        {
            // not configured: the empty state explains how to turn it on
            var q = vm.OpenQuery(profile, profile!.Database, "select id, amount from shop.orders order by amount desc limit 5;");
            await WaitFor(() => q.HasConnection && q.Host != null);
            var a = PolishActions.OpenAssistant(vm);
            Assert.False(AssistantViewModel.IsConfigured);
            await WaitFor(() => true);
            Shots.Save(w, "assistant-off.png");

            AssistantViewModel.TestStreamer = FakeAnswer;
            vm.ActiveDocument = q;
            await q.RunAsync(true);
            await WaitFor(() => !q.IsRunning && q.HasErrors);
            a = PolishActions.OpenAssistant(vm);
            await a.RunAsync(AssistantTask.Fix);
            Assert.Contains("total", a.Exchanges[^1].Sql);

            a.Input = "top 10 customers by number of orders";
            await a.RunAsync(AssistantTask.Ask);
            var ex = a.Exchanges[^1];
            Assert.Null(ex.Error);
            Assert.StartsWith("SELECT c.name", ex.Sql);
            Assert.Contains("tables", a.ContextNote);
            await WaitFor(() => true);
            Shots.Save(w, "assistant-answer.png");

            a.UseSql(ex, replace: true, run: true);
            Assert.Same(q, vm.ActiveDocument);
            Assert.StartsWith("SELECT c.name", q.Host!.Text);
            await WaitFor(() => q.Results.Count > 0 && !q.IsRunning, 20000);
            Assert.Equal(10, q.Results[0].Source.RowCount);
        }
        finally
        {
            AssistantViewModel.TestStreamer = null;
            await vm.ShutdownAsync();
            w.Close();
        }
    }

    [AvaloniaFact]
    public void Startup_Is_Fast()
    {
        AppServices.Settings.RestoreSession = false;
        Features.Register();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (vm, w) = StartApp(ThemeVariant.Dark);
        w.CaptureRenderedFrame();
        sw.Stop();
        // Headless and cold-JIT; the real app is faster with ReadyToRun. Guards against accidental blocking work at startup.
        Assert.True(sw.ElapsedMilliseconds < 3000, $"startup took {sw.ElapsedMilliseconds} ms");
        w.Close();
    }
}
