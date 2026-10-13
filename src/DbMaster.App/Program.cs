using Avalonia;
using DbMaster.Core.Storage;

namespace DbMaster.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        UseAsciiMinus();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log(e.Exception); e.SetObserved(); };
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log(ex);
            throw;
        }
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

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
