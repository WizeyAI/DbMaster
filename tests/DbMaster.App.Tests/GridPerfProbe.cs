using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using DbMaster.App.Controls.Data;


namespace DbMaster.App.Tests;

public class GridPerfProbe
{
    [AvaloniaFact]
    public void Probe()
    {
        if (Environment.GetEnvironmentVariable("DBMASTER_PROBE") == null) return;
        var empty = new Window { Width = 1000, Height = 600 };
        empty.Show();
        double T(Action a, int n) { var sw = Stopwatch.StartNew(); for (int i = 0; i < n; i++) a(); return sw.Elapsed.TotalMilliseconds / n; }
        empty.CaptureRenderedFrame();
        var tEmpty = T(() => { empty.InvalidateVisual(); empty.CaptureRenderedFrame(); }, 20);
        var grid = new DataGridView { Source = GridTests.BigSource(1_000_000) };
        var w = new Window { Width = 1000, Height = 600, Content = grid };
        w.Show();
        w.CaptureRenderedFrame();
        var tSame = T(() => { grid.Refresh(); w.CaptureRenderedFrame(); }, 20);
        var rSame = grid.LastRenderMs;
        int k = 0;
        var tStep = T(() => { grid.SelectCell(++k, 0); w.CaptureRenderedFrame(); }, 20);
        var tJump = T(() => { grid.SelectCell(++k * 20000 % 999999, 0); w.CaptureRenderedFrame(); }, 20);
        var rJump = grid.LastRenderMs;
        Assert.Fail($"empty {tEmpty:0.0} same {tSame:0.0} step {tStep:0.0} jump {tJump:0.0} renderSame {rSame:0.00} renderJump {rJump:0.00}");
    }
}
