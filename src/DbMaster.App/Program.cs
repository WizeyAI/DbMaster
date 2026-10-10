using Avalonia;
using DbMaster.Core.Storage;

namespace DbMaster.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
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
