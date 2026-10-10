using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using DbMaster.App.Controls.Data;

namespace DbMaster.App.Tests;

public class GridTests
{
    internal static ListGridSource BigSource(int rows)
    {
        var cols = new List<GridColumn>
        {
            new() { Name = "id", TypeName = "bigint", TypeOid = 20, IsKey = true },
            new() { Name = "email", TypeName = "text", TypeOid = 25 },
            new() { Name = "amount", TypeName = "numeric(12,2)", TypeOid = 1700 },
            new() { Name = "active", TypeName = "boolean", TypeOid = 16 },
            new() { Name = "created_at", TypeName = "timestamp with time zone", TypeOid = 1184 },
            new() { Name = "note", TypeName = "text", TypeOid = 25 },
        };
        var data = new List<string?[]>(rows);
        for (int i = 0; i < rows; i++)
            data.Add(new string?[] { (i + 1).ToString(), $"user{i}@example.com", (i * 1.25).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), i % 3 == 0 ? "t" : "f", "2026-10-10 12:00:00+00", i % 7 == 0 ? null : "line one\nline two" });
        return new ListGridSource(cols, data);
    }

    [AvaloniaFact]
    public void Renders_Million_Rows_Fast()
    {
        var grid = new DataGridView { Source = BigSource(1_000_000) };
        var w = new Window { Width = 1000, Height = 600, Content = grid };
        w.Show();
        w.CaptureRenderedFrame();
        // Measures the grid's own draw-recording cost per frame (rasterization is done by the GPU on Windows).
        var times = new List<double>();
        const int frames = 30;
        for (int i = 0; i < frames; i++)
        {
            grid.SelectCell(i * 33_333, i % 6);
            w.CaptureRenderedFrame();
            times.Add(grid.LastRenderMs);
        }
        times.Sort();
        // median, so a single GC pause on a busy test machine does not decide the result
        Assert.True(times[frames / 2] < 16, $"median render {times[frames / 2]:0.0} ms, worst {times[^1]:0.0} ms");
        grid.SelectCell(2, 1);
        grid.SelectCell(0, 0);
        Shots.Save(w, "grid.png");
    }

    [AvaloniaFact]
    public void Sort_And_Filter_And_Copy_Selection()
    {
        var src = BigSource(1000);
        var grid = new DataGridView { Source = src };
        var w = new Window { Width = 800, Height = 400, Content = grid };
        w.Show();
        src.SortBy(0, -1);
        Assert.Equal("1000", src.GetCell(0, 0));
        src.QuickFilter = "user99@";
        Assert.Equal(1, src.RowCount);
        src.QuickFilter = null;
        src.SortBy(0, 0);
        grid.SelectCell(0, 0);
        grid.SelectCell(1, 1);
        var (cols, rows) = grid.GetSelectionData();
        Assert.Single(cols);
        Assert.Single(rows);
    }
}

internal static class Shots
{
    public static void Save(Window w, string name)
    {
        var dir = Environment.GetEnvironmentVariable("DBMASTER_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}

public class GridAutoSizeTests
{
    [AvaloniaFact]
    public void Columns_Resize_When_First_Rows_Stream_In()
    {
        var src = new ListGridSource(new List<GridColumn> { new() { Name = "name", TypeName = "text", TypeOid = 25 } }, new List<string?[]>());
        var grid = new DataGridView { Source = src };
        var w = new Window { Width = 800, Height = 400, Content = grid };
        w.Show();
        w.CaptureRenderedFrame();
        var before = src.Columns[0].Width;
        src.Append(Enumerable.Range(0, 100).Select(i => new string?[] { "Customer number " + i }).ToList());
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame();
        Assert.True(src.Columns[0].Width > before + 40, $"before {before}, after {src.Columns[0].Width}");
    }
}
