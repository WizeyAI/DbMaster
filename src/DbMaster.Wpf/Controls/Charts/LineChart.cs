// STUB: replaced by the WPF port of the line chart.
using System.Windows;

namespace DbMaster.Wpf.Controls.Charts;

public sealed class ChartSeries
{
    public string Name { get; init; } = "";
    public int Slot { get; init; }
    public List<double> Values { get; } = new();
}

public sealed class LineChart : FrameworkElement
{
    public string Title { get; set; } = "";
    public string Unit { get; set; } = "";
    public int Capacity { get; set; } = 120;
    public double SampleSeconds { get; set; } = 2;
    public Func<double, string>? Format { get; set; }
    public List<ChartSeries> Series { get; } = new();
    public void Push(params double[] values) { }
    public void Clear() { }
}
