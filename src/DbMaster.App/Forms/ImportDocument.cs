using DbMaster.App.Controls;
using System.Collections.ObjectModel;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Sql;
using DbMaster.Core.Transfer;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Forms;

/// <summary>Editable mapping: source column → target column (+ type for new tables), include flag.</summary>
public sealed class MappingGridSource : IGridSource
{
    public sealed class Row { public string Source = ""; public string Target = ""; public string Type = "text"; public bool Include = true; public string Sample = ""; }
    public List<Row> Rows { get; } = new();
    public bool NewTable { get; set; }
    public IReadOnlyList<GridColumn> Columns { get; } = new List<GridColumn>
    {
        new() { Name = "Include", TypeName = "boolean", TypeOid = 16, Width = 70 },
        new() { Name = "Source column", TypeName = "text", TypeOid = 25, Width = 180, IsReadOnly = true },
        new() { Name = "Target column", TypeName = "text", TypeOid = 25, Width = 180 },
        new() { Name = "Type (new table)", TypeName = "text", TypeOid = 25, Width = 150 },
        new() { Name = "Sample", TypeName = "text", TypeOid = 25, Width = 240, IsReadOnly = true },
    };
    public int RowCount => Rows.Count;
    public bool IsReadOnly => false;
    public event EventHandler? DataChanged;
    public event EventHandler? SchemaChanged;
    public string? GetCell(int r, int c) => c switch { 0 => Rows[r].Include ? "t" : "f", 1 => Rows[r].Source, 2 => Rows[r].Target, 3 => NewTable ? Rows[r].Type : "", _ => Rows[r].Sample };
    public CellState GetRowState(int row) => Rows[row].Include ? CellState.Normal : CellState.Deleted;
    public bool SetCell(int r, int c, string? v)
    {
        switch (c)
        {
            case 0: Rows[r].Include = v is "t" or "true" or "1" or "x" or "yes"; break;
            case 2: Rows[r].Target = v?.Trim() ?? ""; break;
            case 3: if (NewTable) Rows[r].Type = v?.Trim() ?? "text"; break;
            default: return false;
        }
        Raise();
        return true;
    }
    public void Toggle(int r) => SetCell(r, 0, Rows[r].Include ? "f" : "t");
    public void Raise() => DataChanged?.Invoke(this, EventArgs.Empty);
    public void RaiseSchema() => SchemaChanged?.Invoke(this, EventArgs.Empty);
}

public sealed partial class ImportDocumentViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public ObservableCollection<string> Tables { get; } = new();
    public ObservableCollection<string> Schemas { get; } = new();
    public ObservableCollection<string> Sheets { get; } = new();
    public MappingGridSource Mapping { get; } = new();
    public string[] Formats { get; } = { "Auto", "CSV / TSV", "JSON", "JSON Lines", "Excel (.xlsx)" };
    public string[] Delimiters { get; } = { "Auto", ",", ";", "Tab", "|" };
    public string[] Encodings { get; } = { "Auto", "UTF-8", "Windows-1252", "UTF-16" };

    [ObservableProperty] private string _filePath = "";
    [ObservableProperty] private string _format = "Auto";
    [ObservableProperty] private string _delimiter = "Auto";
    [ObservableProperty] private string _encoding = "Auto";
    [ObservableProperty] private bool _hasHeader = true;
    [ObservableProperty] private string? _sheet;
    [ObservableProperty] private bool _newTable;
    [ObservableProperty] private string _schema;
    [ObservableProperty] private string? _existingTable;
    [ObservableProperty] private string _newTableName = "";
    [ObservableProperty] private bool _truncate;
    [ObservableProperty] private bool _emptyIsNull = true;
    [ObservableProperty] private bool _singleTransaction = true;
    [ObservableProperty] private IGridSource? _preview;
    [ObservableProperty] private string _info = "Choose a file to preview it.";
    [ObservableProperty] private string? _error;

    public override IBrush? AccentBrush => ColorOf(Target.Profile);
    public override string? ConnectionId => Target.Profile.Id;
    public bool IsExcel => ResolvedFormat() == SourceFormat.Xlsx;
    public bool IsCsv => ResolvedFormat() == SourceFormat.Csv;

    public ImportDocumentViewModel(DbTarget target, string schema, DbObject? table)
    {
        Target = target;
        _schema = schema;
        Title = "Import data";
        Subtitle = target.Label;
        Icon = MaterialIconKind.DatabaseImport;
        Schemas.Add(schema); // the ComboBox drops a selection that is not in its list, so seed it
        if (table != null) { _existingTable = table.QualifiedName; _newTable = false; Tables.Add(table.QualifiedName); }
        else _newTable = true;
    }

    public async Task InitAsync()
    {
        var cat = new CatalogService(Target.Server, Target.Database);
        foreach (var s in await cat.ListSchemasAsync(false)) if (!Schemas.Contains(s.Name)) Schemas.Add(s.Name);
        var cache = await AppServices.Caches.GetAsync(Target.Server, Target.Database);
        foreach (var r in cache.Relations.Where(r => r.Kind is 'r' or 'p' && r.Schema is not ("pg_catalog" or "information_schema")).OrderBy(r => r.Schema).ThenBy(r => r.Name))
            if (!Tables.Contains(Ident.Qualified(r.Schema, r.Name))) Tables.Add(Ident.Qualified(r.Schema, r.Name));
        OnPropertyChanged(nameof(ExistingTable));
        OnPropertyChanged(nameof(Schema));
    }

    private SourceFormat ResolvedFormat() => Format switch
    {
        "CSV / TSV" => SourceFormat.Csv, "JSON" => SourceFormat.Json, "JSON Lines" => SourceFormat.JsonLines, "Excel (.xlsx)" => SourceFormat.Xlsx,
        _ => string.IsNullOrEmpty(FilePath) ? SourceFormat.Csv : RowSourceFactory.Guess(FilePath),
    };

    private CsvOptions CsvOpts()
    {
        var enc = Encoding switch { "UTF-8" => (Encoding?)new UTF8Encoding(false), "Windows-1252" => System.Text.Encoding.Latin1, "UTF-16" => System.Text.Encoding.Unicode, _ => null };
        char delim = Delimiter switch { "," => ',', ";" => ';', "Tab" => '\t', "|" => '|', _ => File.Exists(FilePath) ? CsvReader.DetectDelimiter(FilePath, enc) : ',' };
        return new CsvOptions { Delimiter = delim, HasHeader = HasHeader, Encoding = enc };
    }

    private IRowSource OpenSource() => RowSourceFactory.Open(FilePath, ResolvedFormat(), CsvOpts(), EmptyIsNull, null, Sheet);

    partial void OnFilePathChanged(string value) { if (string.IsNullOrWhiteSpace(NewTableName) && File.Exists(value)) NewTableName = TypeInference.SafeName(Path.GetFileNameWithoutExtension(value)); _ = LoadPreviewAsync(); }
    partial void OnFormatChanged(string value) => _ = LoadPreviewAsync();
    partial void OnDelimiterChanged(string value) => _ = LoadPreviewAsync();
    partial void OnEncodingChanged(string value) => _ = LoadPreviewAsync();
    partial void OnHasHeaderChanged(bool value) => _ = LoadPreviewAsync();
    partial void OnSheetChanged(string? value) => _ = LoadPreviewAsync();
    partial void OnNewTableChanged(bool value) { Mapping.NewTable = value; Mapping.Raise(); _ = MapToExistingAsync(); }
    partial void OnExistingTableChanged(string? value) => _ = MapToExistingAsync();

    [RelayCommand]
    private async Task BrowseAsync()
    {
        var p = await Dialogs.OpenFileAsync("Choose a file to import", ("Data files", new[] { "*.csv", "*.tsv", "*.txt", "*.json", "*.jsonl", "*.ndjson", "*.xlsx" }));
        if (p != null) FilePath = p;
    }

    public async Task LoadPreviewAsync()
    {
        Error = null;
        OnPropertyChanged(nameof(IsExcel));
        OnPropertyChanged(nameof(IsCsv));
        if (!File.Exists(FilePath)) return;
        try
        {
            var (cols, rows, sheets) = await Task.Run(() =>
            {
                using var src = OpenSource();
                var sample = src.Rows().Take(500).ToList();
                return (src.Columns.ToList(), sample, (src as XlsxSource)?.SheetNames.ToList());
            });
            if (sheets != null && Sheets.Count == 0) { foreach (var s in sheets) Sheets.Add(s); }
            Preview = new ListGridSource(cols.Select(c => new GridColumn { Name = c, TypeName = "text", TypeOid = 25 }).ToList(), rows.Take(200).ToList());
            var types = TypeInference.InferAll(cols, rows);
            Mapping.Rows.Clear();
            for (int i = 0; i < cols.Count; i++)
                Mapping.Rows.Add(new MappingGridSource.Row { Source = cols[i], Target = TypeInference.SafeName(cols[i]), Type = types[i], Sample = rows.Select(r => r[i]).FirstOrDefault(v => v != null) ?? "" });
            Mapping.NewTable = NewTable;
            Mapping.RaiseSchema();
            Mapping.Raise();
            Info = $"{cols.Count} columns · previewing {Math.Min(rows.Count, 200)} rows · {TableDocumentViewModel.FormatBytes(new FileInfo(FilePath).Length)}";
            await MapToExistingAsync();
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    private async Task MapToExistingAsync()
    {
        if (NewTable || ExistingTable == null || Mapping.Rows.Count == 0) return;
        if (!Ident.TryParseQualified(ExistingTable, out var schema, out var name)) { Error = $"Cannot read the table name {ExistingTable}."; return; }
        try
        {
            var rel = await new CatalogService(Target.Server, Target.Database).ResolveRelationAsync(schema ?? Schema, name);
            if (rel == null) return;
            var cols = await new CatalogService(Target.Server, Target.Database).ListColumnsAsync(rel.Oid);
            foreach (var m in Mapping.Rows)
            {
                var hit = cols.FirstOrDefault(c => string.Equals(c.Name, m.Source, StringComparison.OrdinalIgnoreCase))
                          ?? cols.FirstOrDefault(c => string.Equals(c.Name, TypeInference.SafeName(m.Source), StringComparison.OrdinalIgnoreCase));
                m.Target = hit?.Name ?? "";
                m.Include = hit != null;
                m.Type = hit?.DataType ?? m.Type;
            }
            Mapping.Raise();
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private void Import()
    {
        Error = null;
        if (!File.Exists(FilePath)) { Error = "Choose a file."; return; }
        var mapping = Mapping.Rows.Where(r => r.Include && r.Target.Length > 0).Select(r => new ColumnMapping(r.Source, r.Target, r.Type)).ToList();
        if (mapping.Count == 0) { Error = "Map at least one column."; return; }
        string schema, table;
        if (NewTable)
        {
            if (string.IsNullOrWhiteSpace(NewTableName)) { Error = "Enter a name for the new table."; return; }
            schema = Schema; table = NewTableName.Trim();
        }
        else
        {
            if (ExistingTable == null) { Error = "Choose the target table."; return; }
            if (!Ident.TryParseQualified(ExistingTable, out var sch, out table)) { Error = $"Cannot read the table name {ExistingTable}."; return; }
            schema = sch ?? Schema;
        }
        var o = new ImportOptions { Schema = schema, Table = table, CreateTable = NewTable, Truncate = !NewTable && Truncate, SingleTransaction = SingleTransaction, Mapping = mapping };
        var path = FilePath;
        TaskCenter.Run($"Import {Path.GetFileName(path)} → {schema}.{table}", async (task, ct) =>
        {
            using var src = OpenSource();
            var prog = new Progress<TransferProgress>(p => task.Report(p.Fraction, $"{p.Rows:N0} rows"));
            if (o.CreateTable) task.Write(Importer.CreateTableSql(o));
            var r = await Importer.ImportAsync(Target.Server, Target.Database, src, o, prog, ct);
            if (!r.Success) throw new InvalidOperationException(r.Error);
            AppServices.Caches.Invalidate(Target.Server, Target.Database);
            task.OpenResult = async () =>
            {
                var rel = await new CatalogService(Target.Server, Target.Database).ResolveRelationAsync(schema, table);
                if (rel != null) await Main.OpenTableAsync(Target, rel);
            };
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = Main.Explorer.RefreshSchemaAsync(Target.Profile.Id, Target.Database, schema));
            return $"{r.Rows:N0} rows imported in {DbMaster.Core.Query.QuerySession.Fmt(r.Elapsed)}";
        }, path);
        TransferActions.OpenTasks(Main);
    }
}

public sealed class ImportDocumentView : UserControl
{
    private readonly DataGridView _mapping = new() { ShowTypesInHeader = false };
    private readonly DataGridView _preview = new() { ShowTypesInHeader = false };

    public ImportDocumentView()
    {
        Background = (IBrush?)Application.Current!.FindResource("Bg1");
        Control L(string label, Control c, string? visibleBinding = null)
        {
            var p = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 12, 8), Children = { new TextBlock { Text = label, Classes = { "dim" }, FontSize = 12 }, c } };
            if (visibleBinding != null) p[!IsVisibleProperty] = new Binding(visibleBinding);
            return p;
        }

        var file = new TextBox { [!TextBox.TextProperty] = new Binding("FilePath"), PlaceholderText = "Path to .csv, .tsv, .json, .jsonl or .xlsx" };
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0), [!Button.CommandProperty] = new Binding("BrowseCommand") };
        var fileRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Width = 520 };
        fileRow.Children.Add(file);
        Grid.SetColumn(browse, 1);
        fileRow.Children.Add(browse);

        var source = new WrapPanel();
        source.Children.Add(L("File", fileRow));
        source.Children.Add(L("Format", new ComboBox { MinWidth = 140, [!ItemsControl.ItemsSourceProperty] = new Binding("Formats"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Format") }));
        source.Children.Add(L("Delimiter", new ComboBox { MinWidth = 90, [!ItemsControl.ItemsSourceProperty] = new Binding("Delimiters"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Delimiter"), [!IsEnabledProperty] = new Binding("IsCsv") }));
        source.Children.Add(L("Encoding", new ComboBox { MinWidth = 130, [!ItemsControl.ItemsSourceProperty] = new Binding("Encodings"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Encoding"), [!IsEnabledProperty] = new Binding("IsCsv") }));
        source.Children.Add(L("Sheet", new ComboBox { MinWidth = 130, [!ItemsControl.ItemsSourceProperty] = new Binding("Sheets"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Sheet"), [!IsEnabledProperty] = new Binding("IsExcel") }));
        source.Children.Add(new CheckBox { Content = "First row is a header", [!ToggleButton.IsCheckedProperty] = new Binding("HasHeader"), Margin = new Thickness(0, 18, 12, 0) });
        source.Children.Add(new CheckBox { Content = "Empty values are NULL", [!ToggleButton.IsCheckedProperty] = new Binding("EmptyIsNull"), Margin = new Thickness(0, 18, 12, 0) });

        var target = new WrapPanel();
        var newRadio = new RadioButton { Content = "New table", GroupName = "imp", [!ToggleButton.IsCheckedProperty] = new Binding("NewTable") };
        var existingRadio = new RadioButton { Content = "Existing table", GroupName = "imp", [!ToggleButton.IsCheckedProperty] = new Binding("!NewTable") { Mode = BindingMode.OneWay } };
        existingRadio.IsCheckedChanged += (_, _) => { if (existingRadio.IsChecked == true && DataContext is ImportDocumentViewModel vm) vm.NewTable = false; };
        target.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 18, 18, 8), Children = { newRadio, existingRadio } });
        target.Children.Add(L("Schema", new ComboBox { MinWidth = 140, [!ItemsControl.ItemsSourceProperty] = new Binding("Schemas"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Schema") }, "NewTable"));
        target.Children.Add(L("New table name", new TextBox { Width = 220, [!TextBox.TextProperty] = new Binding("NewTableName") }, "NewTable"));
        target.Children.Add(L("Target table", new ComboBox { MinWidth = 300, [!ItemsControl.ItemsSourceProperty] = new Binding("Tables"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("ExistingTable") }, "!NewTable"));
        target.Children.Add(new CheckBox { Content = "Truncate first", [!ToggleButton.IsCheckedProperty] = new Binding("Truncate"), [!IsVisibleProperty] = new Binding("!NewTable"), Margin = new Thickness(0, 18, 12, 0) });
        target.Children.Add(new CheckBox { Content = "All or nothing (one transaction)", [!ToggleButton.IsCheckedProperty] = new Binding("SingleTransaction"), Margin = new Thickness(0, 18, 12, 0) });

        var importBtn = new Button { Classes = { "primary" }, [!Button.CommandProperty] = new Binding("ImportCommand"), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new AppIcon { Kind = MaterialIconKind.DatabaseImport, Foreground = Brushes.White }, new TextBlock { Text = "Import", Foreground = Brushes.White } } } };
        var info = new TextBlock { Classes = { "dim" }, [!TextBlock.TextProperty] = new Binding("Info"), VerticalAlignment = VerticalAlignment.Center };
        var err = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), TextWrapping = TextWrapping.Wrap, [!TextBlock.TextProperty] = new Binding("Error"), [!IsVisibleProperty] = new Binding("Error") { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4) };
        actions.Children.Add(info);
        Grid.SetColumn(importBtn, 1);
        actions.Children.Add(importBtn);

        var head = new StackPanel { Margin = new Thickness(14, 10), Spacing = 2, Children =
        {
            new TextBlock { Text = "SOURCE", Classes = { "section" }, Margin = new Thickness(0, 0, 0, 4) }, source,
            new TextBlock { Text = "TARGET", Classes = { "section" } }, target, err, actions,
        } };

        var tabs = new TabControl { Classes = { "inner" } };
        tabs.Items.Add(new TabItem { Header = "Column mapping", Content = _mapping });
        tabs.Items.Add(new TabItem { Header = "Preview", Content = _preview });
        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        root.Children.Add(new Border { BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = tabs });
        Content = root;

        _mapping.CellDoubleClicked += (_, e) => { if (e.Column == 0) (_mapping.Source as MappingGridSource)?.Toggle(e.Row); else _mapping.BeginEdit(); };
        _mapping.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Space && !_mapping.IsEditing && _mapping.CurrentRow >= 0) { (_mapping.Source as MappingGridSource)?.Toggle(_mapping.CurrentRow); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not ImportDocumentViewModel vm) return;
        _mapping.Source = vm.Mapping;
        _preview.Source = vm.Preview;
        vm.PropertyChanged += (_, p) => { if (p.PropertyName == nameof(ImportDocumentViewModel.Preview)) _preview.Source = vm.Preview; };
    }
}
