using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using DbMaster.Wpf.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Sql;
using DbMaster.Core.Transfer;

namespace DbMaster.Wpf.Forms;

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

    public override Brush? AccentBrush => ColorOf(Target.Profile);
    public override string? ConnectionId => Target.Profile.Id;
    public bool IsExcel => ResolvedFormat() == SourceFormat.Xlsx;
    public bool IsCsv => ResolvedFormat() == SourceFormat.Csv;

    public ImportDocumentViewModel(DbTarget target, string schema, DbObject? table)
    {
        Target = target;
        _schema = schema;
        Title = "Import data";
        Subtitle = target.Label;
        Icon = IconKind.DatabaseImport;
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
            UiThread.Post(() => _ = Main.Explorer.RefreshSchemaAsync(Target.Profile.Id, Target.Database, schema));
            return $"{r.Rows:N0} rows imported in {DbMaster.Core.Query.QuerySession.Fmt(r.Elapsed)}";
        }, path);
        TransferActions.OpenTasks(Main);
    }
}

public sealed class ImportDocumentView : UserControl
{
    private static readonly IValueConverter Not = new FuncValueConverter<bool, bool>(b => !b);
    private readonly DataGridView _mapping = new() { ShowTypesInHeader = false };
    private readonly DataGridView _preview = new() { ShowTypesInHeader = false };
    private ImportDocumentViewModel? _vm;

    public ImportDocumentView()
    {
        this.Dyn(BackgroundProperty, "Bg1");
        FrameworkElement L(string label, FrameworkElement c, IValueConverter? visibleIf = null)
        {
            var p = new Stack { Spacing = 3, Margin = new Thickness(0, 0, 12, 8) };
            p.Children.Add(UiKit.Text(label, "Dim", 12));
            p.Children.Add(c);
            if (visibleIf != null) p.Bind(VisibilityProperty, "NewTable", converter: visibleIf);
            return p;
        }
        ComboBox Combo(double minWidth, string items, string selected, string? enabledIf = null)
        {
            var cb = new ComboBox { MinWidth = minWidth }
                .Bind(ItemsControl.ItemsSourceProperty, items)
                .Bind(Selector.SelectedItemProperty, selected, mode: BindingMode.TwoWay);
            if (enabledIf != null) cb.Bind(IsEnabledProperty, enabledIf);
            return cb;
        }
        CheckBox Check(string text, string path) => new CheckBox { Content = text, Margin = new Thickness(0, 20, 12, 0) }
            .Bind(ToggleButton.IsCheckedProperty, path, mode: BindingMode.TwoWay);

        var file = new TextBox().Hint("Path to .csv, .tsv, .json, .jsonl or .xlsx");
        // a short delay: every change re-reads the file for the preview
        file.SetBinding(TextBox.TextProperty, new Binding("FilePath") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, Delay = 300 });
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) }.Bind(ButtonBase.CommandProperty, "BrowseCommand");
        var fileRow = new Grid { Width = 520 }.Cols("*,Auto");
        fileRow.Children.Add(file);
        fileRow.Children.Add(browse.At(0, 1));

        var source = new WrapPanel();
        source.Children.Add(L("File", fileRow));
        source.Children.Add(L("Format", Combo(140, "Formats", "Format")));
        source.Children.Add(L("Delimiter", Combo(90, "Delimiters", "Delimiter", "IsCsv")));
        source.Children.Add(L("Encoding", Combo(130, "Encodings", "Encoding", "IsCsv")));
        source.Children.Add(L("Sheet", Combo(130, "Sheets", "Sheet", "IsExcel")));
        source.Children.Add(Check("First row is a header", "HasHeader"));
        source.Children.Add(Check("Empty values are NULL", "EmptyIsNull"));

        var target = new WrapPanel();
        // no GroupName: the two radios are grouped by their panel, so another open import tab cannot interfere
        var newRadio = new RadioButton { Content = "New table" }.Bind(ToggleButton.IsCheckedProperty, "NewTable", mode: BindingMode.TwoWay);
        var existingRadio = new RadioButton { Content = "Existing table" }.Bind(ToggleButton.IsCheckedProperty, "NewTable", converter: Not, mode: BindingMode.OneWay);
        existingRadio.Checked += (_, _) => { if (DataContext is ImportDocumentViewModel vm) vm.NewTable = false; };
        var radios = new Stack { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 20, 18, 8) };
        radios.Children.Add(newRadio);
        radios.Children.Add(existingRadio);
        target.Children.Add(radios);
        target.Children.Add(L("Schema", Combo(140, "Schemas", "Schema"), Converters.Visible));
        var newName = new TextBox { Width = 220 };
        newName.SetBinding(TextBox.TextProperty, new Binding("NewTableName") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        target.Children.Add(L("New table name", newName, Converters.Visible));
        target.Children.Add(L("Target table", Combo(300, "Tables", "ExistingTable"), Converters.Hidden));
        target.Children.Add(Check("Truncate first", "Truncate").Bind(VisibilityProperty, "NewTable", converter: Converters.Hidden));
        target.Children.Add(Check("All or nothing (one transaction)", "SingleTransaction"));

        var importContent = new Stack { Orientation = Orientation.Horizontal, Spacing = 6 };
        importContent.Children.Add(new AppIcon { Kind = IconKind.DatabaseImport, VerticalAlignment = VerticalAlignment.Center }.Dyn(AppIcon.ForegroundProperty, "OnAccent"));
        importContent.Children.Add(UiKit.Text("Import"));
        var importBtn = new Button { Content = importContent, MinWidth = 90 }.Styled("PrimaryButton").Bind(ButtonBase.CommandProperty, "ImportCommand");
        var info = UiKit.Text("", "Dim").Bind(TextBlock.TextProperty, "Info");
        var err = UiKit.SelectableText(null).Dyn(ForegroundProperty, "Danger")
            .Bind(TextBox.TextProperty, "Error", mode: BindingMode.OneWay)
            .Bind(VisibilityProperty, "Error", converter: Converters.VisibleIfSet);
        err.MaxHeight = 100;
        err.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var actions = new Grid { Margin = new Thickness(0, 4, 0, 4) }.Cols("*,Auto");
        actions.Children.Add(info);
        actions.Children.Add(importBtn.At(0, 1));

        var head = new Stack { Margin = new Thickness(10, 6, 10, 6), Spacing = 2 };
        var sourceHeader = UiKit.Text("SOURCE", "Section");
        sourceHeader.Margin = new Thickness(0, 0, 0, 4);
        head.Children.Add(sourceHeader);
        head.Children.Add(source);
        head.Children.Add(UiKit.Text("TARGET", "Section"));
        head.Children.Add(target);
        head.Children.Add(err);
        head.Children.Add(actions);

        // two views over the same space: the mapping (editable) and a preview of the file
        var tabs = new ListBox { Margin = new Thickness(8, 0, 8, 0) }.Styled("TabStripList");
        tabs.Items.Add(new TextBlock { Text = "Column mapping", Margin = new Thickness(10, 5, 10, 5) });
        tabs.Items.Add(new TextBlock { Text = "Preview", Margin = new Thickness(10, 5, 10, 5) });
        tabs.SelectedIndex = 0;
        var pages = new Grid();
        pages.Children.Add(_mapping);
        _preview.Visibility = Visibility.Collapsed;
        pages.Children.Add(_preview);
        tabs.SelectionChanged += (_, _) =>
        {
            if (tabs.SelectedIndex < 0) { tabs.SelectedIndex = 0; return; }
            _mapping.Visibility = UiKit.Vis(tabs.SelectedIndex == 0);
            _preview.Visibility = UiKit.Vis(tabs.SelectedIndex == 1);
        };
        var body = new DockPanel();
        var strip = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = tabs };
        strip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        body.Children.Add(strip.Docked(Dock.Top));
        body.Children.Add(pages);

        var root = new DockPanel();
        root.Children.Add(head.Docked(Dock.Top));
        var frame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = body };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        root.Children.Add(frame);
        Content = root;

        _mapping.CellDoubleClicked += (_, e) => { if (e.Column == 0) (_mapping.Source as MappingGridSource)?.Toggle(e.Row); else _mapping.BeginEdit(); };
        _mapping.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && !_mapping.IsEditing && _mapping.CurrentRow >= 0) { (_mapping.Source as MappingGridSource)?.Toggle(_mapping.CurrentRow); e.Handled = true; }
        };

        DataContextChanged += (_, _) => Attach(DataContext as ImportDocumentViewModel);
        // a closed tab must not stay subscribed to its view model
        Unloaded += (_, _) => { if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged; };
        Loaded += (_, _) =>
        {
            if (_vm == null) return;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _preview.Source = _vm.Preview;
        };
    }

    private void Attach(ImportDocumentViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = vm;
        if (vm == null) return;
        _mapping.Source = vm.Mapping;
        _preview.Source = vm.Preview;
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs p)
    {
        if (p.PropertyName == nameof(ImportDocumentViewModel.Preview) && sender is ImportDocumentViewModel vm && vm == _vm) _preview.Source = vm.Preview;
    }
}
