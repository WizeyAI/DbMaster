using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;

namespace DbMaster.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>Feature modules (later phases) register their hooks here before the main window is created.</summary>
    public static List<Action> Modules { get; } = new();

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppServices.Init();
            Controls.SqlEditor.Prewarm();
            // the first History tab or palette search would otherwise parse the whole history file on the UI thread
            _ = Task.Run(() => { try { AppServices.History.All(); } catch { /* read again when opened */ } });
            MainViewModel.ApplyTheme();
            Features.Register();
            var vm = new MainViewModel();
            desktop.MainWindow = new Views.MainWindow { DataContext = vm };
            vm.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Registers feature modules exactly once.</summary>
public static class Features
{
    private static bool _done;
    public static void Register()
    {
        if (_done) return;
        _done = true;
        // Phase 2: editing and DDL
        Forms.DdlActions.Register();
        ViewLocator.Register<Forms.TableDesignerViewModel>(() => new Forms.TableDesignerView());
        // Phase 3: import, export, backup, restore
        Forms.TransferActions.Register();
        // Phase 4: administration and monitoring
        Admin.AdminActions.Register();
        // Phase 5: visual and advanced tools
        Tools.AdvancedActions.Register();
        // Phase 6: settings, keymap, resilience
        Polish.PolishActions.Register();
        foreach (var m in App.Modules) m();
    }
}
