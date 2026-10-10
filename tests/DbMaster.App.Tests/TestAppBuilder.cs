using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(DbMaster.App.Tests.TestAppBuilder))]

namespace DbMaster.App.Tests;

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
