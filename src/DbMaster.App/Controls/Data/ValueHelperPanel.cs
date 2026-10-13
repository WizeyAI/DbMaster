using System.Globalization;
using Calendar = Avalonia.Controls.Calendar;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DbMaster.App.Services;
using DbMaster.Core.Editing;

namespace DbMaster.App.Controls.Data;

/// <summary>
/// Helps enter a cell value for its type: a calendar and time for dates and timestamps (with Unix time
/// conversion), Unix time for integer columns, true/false for booleans, a new UUID, JSON formatting.
/// </summary>
public sealed class ValueHelperPanel : Border
{
    public enum HelperKind { None, Temporal, UnixInteger, Boolean, Uuid, Json }

    /// <summary>Raised with the value to store (null = SQL NULL).</summary>
    public event Action<string?>? Applied;

    public string? Result { get; private set; }
    public HelperKind Kind { get; }

    private readonly TemporalKind _tk;
    private readonly Calendar? _calendar;
    private readonly TextBox? _time, _offset, _unix;
    private readonly ComboBox? _unit;
    private readonly TextBlock _preview = new() { Classes = { "mono" }, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private bool _syncing;

    public static HelperKind KindFor(GridColumn c) =>
        Temporal.KindOf(c.TypeName, c.TypeOid) != TemporalKind.None ? HelperKind.Temporal
        : Temporal.IsInteger(c.TypeName, c.TypeOid) ? HelperKind.UnixInteger
        : c.IsBoolean ? HelperKind.Boolean
        : c.TypeOid == 2950 || c.TypeName == "uuid" ? HelperKind.Uuid
        : c.IsJson ? HelperKind.Json
        : HelperKind.None;

    /// <param name="framed">False inside a flyout, which draws its own surface and border.</param>
    public ValueHelperPanel(GridColumn column, string? current, bool canApply = true, bool showNull = true, bool framed = true)
    {
        Kind = KindFor(column);
        _tk = Temporal.KindOf(column.TypeName, column.TypeOid);
        if (framed)
        {
            Background = Ui("Bg1");
            BorderBrush = Ui("BorderBrush");
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(10, 8);
        }
        MinWidth = 300;

        var root = new StackPanel { Spacing = 6 };
        root.Children.Add(new TextBlock { Text = $"{column.Name}  ·  {column.TypeName}", Classes = { "dim" }, FontSize = 12 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        Button Btn(string text, Action a, bool primary = false)
        {
            var b = new Button { Content = text, MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (primary) b.Classes.Add("primary");
            b.Click += (_, _) => a();
            return b;
        }
        void Apply(string? v) { Result = v; Applied?.Invoke(v); }

        switch (Kind)
        {
            case HelperKind.Temporal:
            case HelperKind.UnixInteger:
            {
                var kind = Kind == HelperKind.UnixInteger ? TemporalKind.TimestampTz : _tk;
                DateTime start = DateTime.Now;
                TimeSpan? startOffset = null;
                if (Kind == HelperKind.UnixInteger && long.TryParse(current, out var epoch) && Temporal.TryFromUnix(epoch, out var fromUnix))
                {
                    var inst = fromUnix.ToLocalTime();
                    start = inst.DateTime;
                    startOffset = inst.Offset;
                }
                else if (Temporal.TryParse(current, out var v, out var off)) { start = v; startOffset = off; }

                // calendar on the left, time, offset and Unix time beside it: short enough to fit under a cell
                var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto") };
                var fields = new StackPanel { Spacing = 6 };
                if (kind != TemporalKind.Time)
                {
                    _calendar = new Calendar { SelectedDate = start.Date, DisplayDate = start.Date, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                    _calendar.SelectedDatesChanged += (_, _) => Recompute(fromUnix: false);
                    body.Children.Add(_calendar);
                    fields.Margin = new Thickness(12, 0, 0, 0);
                }
                Grid.SetColumn(fields, 1);
                body.Children.Add(fields);
                root.Children.Add(body);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                if (kind != TemporalKind.Date)
                {
                    _time = new TextBox { Text = Temporal.Format(TemporalKind.Time, start), Width = 130, PlaceholderText = "HH:mm:ss" };
                    OnText(_time, () => Recompute(fromUnix: false));
                    row.Children.Add(Labeled("Time", _time));
                }
                if (kind == TemporalKind.TimestampTz)
                {
                    _offset = new TextBox { Text = Temporal.FormatOffset(startOffset ?? TimeZoneInfo.Local.GetUtcOffset(start)), Width = 80 };
                    OnText(_offset, () => Recompute(fromUnix: false));
                    row.Children.Add(Labeled("UTC offset", _offset));
                }
                if (row.Children.Count > 0) fields.Children.Add(row);

                if (kind != TemporalKind.Time)
                {
                    var unixRow = new StackPanel { Spacing = 6 };
                    _unix = new TextBox { Width = 216, PlaceholderText = "1700000000" };
                    OnText(_unix, FromUnix);
                    _unit = new ComboBox { ItemsSource = new[] { "seconds", "milliseconds" }, SelectedIndex = Kind == HelperKind.UnixInteger && long.TryParse(current, out var e2) && Temporal.LooksLikeMilliseconds(e2) ? 1 : 0, Width = 140 };
                    _unit.SelectionChanged += (_, _) => Recompute(fromUnix: false);
                    unixRow.Children.Add(Labeled(Kind == HelperKind.UnixInteger ? "Unix time (stored value)" : "Unix time (type or paste)", _unix));
                    unixRow.Children.Add(Labeled("Unit", _unit));
                    fields.Children.Add(unixRow);
                }
                root.Children.Add(_preview);
                buttons.Children.Add(Btn("Now", () => SetInstant(DateTime.Now)));
                if (kind is TemporalKind.Date or TemporalKind.Timestamp or TemporalKind.TimestampTz)
                    buttons.Children.Add(Btn("Today", () => SetInstant(DateTime.Today)));
                if (showNull) buttons.Children.Add(Btn("NULL", () => Apply(null)));
                if (canApply) buttons.Children.Add(Btn(showNull ? "Apply" : "Insert", () => { if (Result != null) Apply(Result); }, primary: true));
                Recompute(fromUnix: false);
                break;
            }
            case HelperKind.Boolean:
                buttons.Children.Add(Btn("true", () => Apply("true"), current is "t" or "true"));
                buttons.Children.Add(Btn("false", () => Apply("false"), current is "f" or "false"));
                buttons.Children.Add(Btn("NULL", () => Apply(null)));
                break;
            case HelperKind.Uuid:
            {
                var id = Guid.NewGuid().ToString();
                _preview.Text = id;
                root.Children.Add(_preview);
                buttons.Children.Add(Btn("New UUID", () => { id = Guid.NewGuid().ToString(); _preview.Text = id; }));
                buttons.Children.Add(Btn("NULL", () => Apply(null)));
                if (canApply) buttons.Children.Add(Btn("Apply", () => Apply(id), primary: true));
                Result = id;
                break;
            }
            case HelperKind.Json:
                buttons.Children.Add(Btn("Format", () => Apply(Reformat(current, indented: true))));
                buttons.Children.Add(Btn("Minify", () => Apply(Reformat(current, indented: false))));
                buttons.Children.Add(Btn("NULL", () => Apply(null)));
                break;
        }
        root.Children.Add(buttons);
        Child = root;
    }

    // TextChanged is raised later; reacting to the property change keeps the boxes in sync immediately
    private static void OnText(TextBox box, Action changed) =>
        box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) changed(); };

    private static IBrush? Ui(string key) => Application.Current?.FindResource(key) as IBrush;

    private static Control Labeled(string label, Control c)
    {
        var p = new StackPanel { Spacing = 2 };
        p.Children.Add(new TextBlock { Text = label, Classes = { "dim" }, FontSize = 11.5 });
        p.Children.Add(c);
        return p;
    }

    private bool Millis => _unit?.SelectedIndex == 1;

    /// <summary>Puts the cursor in the Unix time box (to paste a timestamp).</summary>
    public void FocusUnix() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { _unix?.Focus(); _unix?.SelectAll(); }, Avalonia.Threading.DispatcherPriority.Input);

    /// <summary>Sets the Unix time box as if typed (for tests and paste).</summary>
    public void SetUnix(string text) { if (_unix != null) _unix.Text = text; }

    /// <summary>Sets date and time as if picked (for tests).</summary>
    public void SetDateTime(DateTime value, string? offset = null)
    {
        if (_calendar != null) { _calendar.SelectedDate = value.Date; _calendar.DisplayDate = value.Date; }
        if (_time != null) _time.Text = Temporal.Format(TemporalKind.Time, value);
        if (offset != null && _offset != null) _offset.Text = offset;
        Recompute(fromUnix: false);
    }

    /// <summary>Presses Apply / Insert (for tests).</summary>
    public void ApplyResult() { if (Result != null) Applied?.Invoke(Result); }

    private void SetInstant(DateTime local)
    {
        _syncing = true;
        if (_calendar != null) { _calendar.SelectedDate = local.Date; _calendar.DisplayDate = local.Date; }
        if (_time != null) _time.Text = Temporal.Format(TemporalKind.Time, local.AddTicks(-(local.Ticks % TimeSpan.TicksPerSecond)));
        if (_offset != null) _offset.Text = Temporal.FormatOffset(TimeZoneInfo.Local.GetUtcOffset(local));
        _syncing = false;
        Recompute(fromUnix: false);
    }

    private void FromUnix()
    {
        if (_syncing || _unix == null || !long.TryParse(_unix.Text?.Trim(), out var epoch)) return;
        if (Temporal.LooksLikeMilliseconds(epoch) != Millis && _unit != null) { _syncing = true; _unit.SelectedIndex = Temporal.LooksLikeMilliseconds(epoch) ? 1 : 0; _syncing = false; }
        if (!Temporal.TryFromUnix(epoch, out var inst, Millis)) { _preview.Text = "That Unix time is outside the supported range."; Result = null; return; }
        // a timestamptz keeps the offset typed in the panel; other kinds use local time
        var offset = Temporal.ParseOffset(_offset?.Text) ?? TimeZoneInfo.Local.GetUtcOffset(inst.UtcDateTime);
        var local = inst.ToOffset(offset).DateTime;
        _syncing = true;
        if (_calendar != null) { _calendar.SelectedDate = local.Date; _calendar.DisplayDate = local.Date; }
        if (_time != null) _time.Text = Temporal.Format(TemporalKind.Time, local);
        _syncing = false;
        Recompute(fromUnix: true);
    }

    private void Recompute(bool fromUnix)
    {
        if (_syncing && !fromUnix) return;
        var date = _calendar?.SelectedDate ?? DateTime.Today;
        var time = TimeSpan.Zero;
        if (_time != null)
        {
            if (!Temporal.TryParse(_time.Text, out var t, out _)) { _preview.Text = "Enter a time like 14:30:00"; Result = null; return; }
            time = t.TimeOfDay;
        }
        // the calendar hands back Local-kind dates; DateTimeOffset refuses those with any offset but the machine's
        var value = DateTime.SpecifyKind(date.Date + time, DateTimeKind.Unspecified);
        var offset = _offset != null ? Temporal.ParseOffset(_offset.Text) : null;
        if (_offset != null && offset == null) { _preview.Text = "Enter an offset like +03:00"; Result = null; return; }
        var instant = new DateTimeOffset(value, offset ?? TimeZoneInfo.Local.GetUtcOffset(value));
        if (_unix != null && !fromUnix)
        {
            _syncing = true;
            _unix.Text = Temporal.ToUnix(instant, Millis).ToString(CultureInfo.InvariantCulture);
            _syncing = false;
        }
        if (Kind == HelperKind.UnixInteger)
        {
            Result = Temporal.ToUnix(instant, Millis).ToString(CultureInfo.InvariantCulture);
            _preview.Text = $"{Result}  =  {instant:yyyy-MM-dd HH:mm:ss zzz}  ·  {instant.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC";
        }
        else
        {
            Result = Temporal.Format(_tk, value, offset);
            _preview.Text = _tk == TemporalKind.Time ? Result : $"{Result}  ·  {instant.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC";
        }
    }

    private static string? Reformat(string? json, bool indented)
    {
        if (string.IsNullOrWhiteSpace(json)) return json;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = indented, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (JsonException) { Dialogs.Notify("Not valid JSON", NotifyLevel.Warning); return json; }
    }
}
