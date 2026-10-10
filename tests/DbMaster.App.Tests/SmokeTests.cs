using Avalonia.Headless;
using Avalonia.Headless.XUnit;

namespace DbMaster.App.Tests;

public class SmokeTests
{
    [AvaloniaFact]
    public void MainWindow_Renders()
    {
        var w = new Views.MainWindow();
        w.Show();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var dir = Environment.GetEnvironmentVariable("DBMASTER_SCREENSHOTS");
        if (!string.IsNullOrEmpty(dir)) { Directory.CreateDirectory(dir); frame!.Save(Path.Combine(dir, "smoke.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
    }
}
