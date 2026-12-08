using DbMaster.Wpf.Controls.Data;

namespace DbMaster.Wpf.ViewModels;

/// <summary>A small read-only table shown in a property tab (columns, indexes, privileges...).</summary>
public sealed class InfoTable
{
    public string Title { get; }
    public ListGridSource Source { get; }
    public int Count => Source.TotalRows;
    public string Header => $"{Title} ({Count})";

    public InfoTable(string title, string[] columns, IEnumerable<string?[]> rows, params string[] numericColumns)
    {
        Title = title;
        var cols = columns.Select(c => new GridColumn { Name = c, TypeName = numericColumns.Contains(c) ? "bigint" : "text", TypeOid = numericColumns.Contains(c) ? 20u : 25u }).ToList();
        Source = new ListGridSource(cols, rows.ToList());
    }
}
