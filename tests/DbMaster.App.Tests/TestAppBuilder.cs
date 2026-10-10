using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(DbMaster.App.Tests.TestAppBuilder))]

namespace DbMaster.App.Tests;

public class TestAppBuilder
{
    /// <summary>Titles of dialogs that stayed open with nobody answering them.</summary>
    public static List<string> StrayDialogs { get; } = new();

    public static AppBuilder BuildAvaloniaApp()
    {
        // A dialog nobody answers would block its test forever: close it after a while and record it, so the test
        // fails with a reason instead of hanging. Tests that show dialogs on purpose close them well before that.
        DbMaster.App.Services.Dialogs.DialogOpened = d =>
            Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (!d.IsVisible) return;
                lock (StrayDialogs) StrayDialogs.Add(d.Title ?? "");
                d.Close();
            }, TimeSpan.FromSeconds(20));
        return AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
