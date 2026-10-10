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
                if (section.Key is "appearance" or "editor" or "grid" or "keys") Shots.Save(w, $"settings-{section.Key}.png");
            }

            AppServices.Settings.GridFontSize = 15;
            AppServices.Settings.Density = Density.Compact;
            AppServices.Settings.NullDisplay = "∅";
            AppServices.Settings.AccentColor = "#14B8A6";
            st.Changed();
            Assert.Equal(15, grid.CellFontSize);
            Assert.True(grid.Compact);
            Assert.Equal("∅", grid.NullText);
            var fa = Application.Current!.Styles.OfType<FluentAvalonia.Styling.FluentAvaloniaTheme>().Single();
            Assert.Equal(Color.Parse("#14B8A6"), fa.CustomAccentColor);
            var teal = (Color)Application.Current!.Resources["AccentColor"]!;
            Assert.True(teal.G > teal.R && teal.B > teal.R, $"teal-ish accent, got {teal}");
            st.Section = SettingsViewModel.Sections[1];
            st.Section = SettingsViewModel.Sections[0];
            await WaitFor(() => true);
            Shots.Save(w, "settings-accent-teal.png");

            AppServices.Settings.AccentColor = "";
            st.Changed();
            Assert.Null(fa.CustomAccentColor); // back to the Windows accent
            Assert.NotEqual(teal, (Color)Application.Current!.Resources["AccentColor"]!);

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
