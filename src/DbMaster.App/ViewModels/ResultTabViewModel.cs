using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.Core.Query;
using DbMaster.Core.Transfer;

namespace DbMaster.App.ViewModels;

public sealed partial class ResultTabViewModel : ObservableObject
{
    public QueryResult Result { get; }
    public ListGridSource Source { get; }
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _quickFilter = "";
    [ObservableProperty] private bool _isComplete;

    public ResultTabViewModel(QueryResult result, int number)
    {
        Result = result;
        _title = $"Result {number}";
        Source = new ListGridSource(result.Columns.Select(GridColumn.From).ToList(), new List<string?[]>());
    }

    public string Statement => Result.Statement;

    public void Append(IReadOnlyList<string?[]> rows)
    {
        Source.Append(rows);
        Summary = $"{Source.TotalRows:N0} rows";
    }

    public void Complete()
    {
        IsComplete = true;
        Summary = $"{Source.TotalRows:N0} rows{(Result.Truncated ? " (limited)" : "")} · {QuerySession.Fmt(Result.Elapsed)}";
    }

    partial void OnQuickFilterChanged(string value)
    {
        Source.QuickFilter = value;
        Summary = string.IsNullOrWhiteSpace(value) ? $"{Source.TotalRows:N0} rows" : $"{Source.RowCount:N0} of {Source.TotalRows:N0} rows";
    }

    public void HeaderClicked(int col)
    {
        var c = Source.Columns[col];
        int dir = c.Sort switch { 0 => 1, 1 => -1, _ => 0 };
        Source.SortBy(col, dir);
    }

    [RelayCommand]
    private async Task ExportAsync(string format)
    {
        var (fmt, ext, name) = format switch
        {
            "json" => (TextFormat.Json, "json", "JSON"),
            "sql" => (TextFormat.SqlInsert, "sql", "SQL"),
            "md" => (TextFormat.Markdown, "md", "Markdown"),
            "html" => (TextFormat.Html, "html", "HTML"),
            "xml" => (TextFormat.Xml, "xml", "XML"),
            "tsv" => (TextFormat.Tsv, "tsv", "TSV"),
            "xlsx" => (TextFormat.Csv, "xlsx", "Excel"),
            _ => (TextFormat.Csv, "csv", "CSV"),
        };
        var path = await Dialogs.SaveFileAsync("Export result", $"result.{ext}", (name, new[] { "*." + ext }));
        if (path == null) return;
        var cols = Source.Columns.Select(c => c.ToFormat()).ToList();
        var rows = Enumerable.Range(0, Source.RowCount).Select(Source.RowAt);
        await Task.Run(() =>
        {
            if (ext == "xlsx") XlsxWriter.Write(path, cols, rows, "Result");
            else
            {
                using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
                TextFormats.Write(w, fmt, cols, rows, true, "result");
            }
        });
        Dialogs.Notify($"Exported {Source.RowCount:N0} rows to {Path.GetFileName(path)}", NotifyLevel.Success);
    }
}
