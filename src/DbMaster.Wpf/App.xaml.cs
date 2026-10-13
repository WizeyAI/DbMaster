using System.Windows;
using System.Windows.Threading;
using DbMaster.Core.Storage;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf;

public partial class App : Application
{
    /// <summary>Feature modules register their hooks here before the main window is created.</summary>
    public static List<Action> Modules { get; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        UseAsciiMinus();
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log(a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log(a.Exception); a.SetObserved(); };
        DispatcherUnhandledException += OnDispatcherException;
        base.OnStartup(e);

        AppServices.Init();
        Appearance.Initialize(this);
        Controls.SqlEditor.Prewarm();
        // the first History tab or palette search would otherwise parse the whole history file on the UI thread
        _ = Task.Run(() => { try { AppServices.History.All(); } catch { /* read again when opened */ } });
        Features.Register();
        var vm = new MainViewModel();
        var w = new Views.MainWindow { DataContext = vm };
        MainWindow = w;
        w.Show();
        vm.Start();
    }

    /// <summary>
    /// An exception in an event handler must not take the whole app down with unsaved editor text: log it, tell the
    /// user, keep running.
    /// </summary>
    private static void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        e.Handled = true;
        Dialogs.Notify("Unexpected error: " + e.Exception.Message + " (details in error.log)", NotifyLevel.Error);
    }

    /// <summary>
    /// Some Windows cultures (Swedish, Norwegian, Finnish…) format negative numbers with U+2212 MINUS SIGN. Text sent to
    /// PostgreSQL is built with the invariant culture where it matters, but a plain "-" everywhere also keeps copied
    /// values, filters and scripts valid SQL.
    /// </summary>
    private static void UseAsciiMinus()
    {
        var c = System.Globalization.CultureInfo.CurrentCulture;
        if (c.NumberFormat.NegativeSign == "-") return;
        var fixedCulture = (System.Globalization.CultureInfo)c.Clone();
        fixedCulture.NumberFormat.NegativeSign = "-";
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = fixedCulture;
        System.Globalization.CultureInfo.CurrentCulture = fixedCulture;
    }

    public static void Log(Exception? ex)
    {
        if (ex == null) return;
        try { File.AppendAllText(AppPaths.File("error.log"), $"[{DateTime.Now:O}] {ex}\n\n"); } catch { /* ignore */ }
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
        // editing and DDL
        Forms.DdlActions.Register();
        ViewLocator.Register<Forms.TableDesignerViewModel>(() => new Forms.TableDesignerView());
        // import, export, backup, restore
        Forms.TransferActions.Register();
        // administration and monitoring
        Admin.AdminActions.Register();
        // visual and advanced tools
        Tools.AdvancedActions.Register();
        // settings, keymap
        Polish.PolishActions.Register();
        foreach (var m in App.Modules) m();
    }
}
