using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using DbMaster.App.Services;
using DbMaster.Core.Completion;
using DbMaster.Core.Sql;
using Material.Icons;
using Material.Icons.Avalonia;
using TextMateSharp.Grammars;

namespace DbMaster.App.Controls;

/// <summary>
/// SQL editor: AvaloniaEdit with TextMate highlighting, schema-aware completion, error squiggles,
/// current-statement highlight and DataGrip/VS Code style shortcuts.
/// </summary>
public sealed class SqlEditor : UserControl
{
    private readonly TextEditor _editor;
    private TextMate.Installation? _tm;
    private ThemeVariant? _themeApplied;

    // Grammar registries are shared: building one reads every bundled grammar's manifest (about 12 ms per editor,
    // and every table tab, query tab and form has an editor).
    private static readonly Lazy<RegistryOptions> DarkRegistry = new(() => new RegistryOptions(ThemeName.DarkPlus));
    private static readonly Lazy<RegistryOptions> LightRegistry = new(() => new RegistryOptions(ThemeName.LightPlus));

    /// <summary>
    /// Loads the SQL grammar and the highlighting engine on a background thread at startup, so the first editor
    /// (first query or table tab) does not stall the window for the one-time load.
    /// </summary>
    public static void Prewarm() => Task.Run(() =>
    {
        try
        {
            var options = DarkRegistry.Value;
            _ = LightRegistry.Value;
            var grammar = new TextMateSharp.Registry.Registry(options).LoadGrammar(options.GetScopeByLanguageId("sql"));
            grammar?.TokenizeLine("select a, 'x' from t where b = 1 -- warm up");
        }
        catch { /* the editor loads it again when it needs it */ }
    });
    private CompletionWindow? _completion;
    private readonly Avalonia.Controls.Primitives.Popup _picker;

    /// <summary>The date / Unix time picker currently open (for tests).</summary>
    public Data.ValueHelperPanel? PickerPanel { get; private set; }
    private readonly MarkerRenderer _markers;
    private readonly StatementRenderer _statement;
    private string _lastText = "";

    /// <summary>Supplies the schema snapshot for completion (may return null while loading).</summary>
    public Func<SchemaCache?>? SchemaProvider { get; set; }
    /// <summary>Loads the snapshot when it is not there yet, so Ctrl+Space right after connecting still lists objects.</summary>
    public Func<Task<SchemaCache?>>? SchemaLoader { get; set; }

    public event EventHandler? RunStatementRequested;   // Ctrl+Enter
    public event EventHandler? RunAllRequested;         // Ctrl+Shift+Enter / F5
    public event EventHandler? ExplainRequested;        // Ctrl+E
    public event EventHandler? CancelRequested;
    public event EventHandler? SaveRequested;
    public event EventHandler? TextChanged;

    public SqlEditor()
    {
        _editor = new TextEditor
        {
            ShowLineNumbers = AppServices.Settings.EditorShowLineNumbers,
            FontFamily = new FontFamily(AppServices.Settings.EditorFontFamily),
            FontSize = AppServices.Settings.EditorFontSize,
            WordWrap = AppServices.Settings.EditorWordWrap,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Padding = new Thickness(4, 6, 0, 0),
        };
        _editor.Options.IndentationSize = AppServices.Settings.TabSize;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.HighlightCurrentLine = AppServices.Settings.EditorHighlightCurrentLine;
        _editor.Options.EnableRectangularSelection = true;
        _editor.Options.AllowScrollBelowDocument = true;
        _editor.Options.CutCopyWholeLine = true;
        _editor.TextArea.TextView.Margin = new Thickness(6, 0, 0, 0);
        _markers = new MarkerRenderer(_editor);
        _statement = new StatementRenderer(_editor);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_statement);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_markers);
        _editor.TextArea.TextEntered += OnTextEntered;
        _editor.TextArea.TextEntering += OnTextEntering;
        _editor.TextArea.Caret.PositionChanged += (_, _) => { _statement.RequestUpdate(); CaretMoved?.Invoke(this, EventArgs.Empty); };
        _editor.Document.TextChanged += (_, _) => { _markers.Clear(); TextChanged?.Invoke(this, EventArgs.Empty); };
        _editor.AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _picker = new Avalonia.Controls.Primitives.Popup
        {
            PlacementTarget = _editor.TextArea.TextView, Placement = PlacementMode.Bottom, IsLightDismissEnabled = true,
        };
        _picker.Closed += (_, _) => { _picker.Child = null; PickerPanel = null; };
        Content = new Panel { Children = { _editor, _picker } };
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        AttachedToVisualTree += (_, _) => { ApplyTheme(); ApplySettings(); AppServices.SettingsChanged += ApplySettings; };
        DetachedFromVisualTree += (_, _) => AppServices.SettingsChanged -= ApplySettings;
    }

    /// <summary>Font, line numbers, wrapping and indentation from the app settings (applied live).</summary>
    public void ApplySettings()
    {
        var s = AppServices.Settings;
        _editor.ShowLineNumbers = s.EditorShowLineNumbers;
        _editor.FontFamily = new FontFamily(s.EditorFontFamily);
        _editor.FontSize = Math.Clamp(s.EditorFontSize, 8, 32);
        _editor.WordWrap = s.EditorWordWrap;
        _editor.Options.IndentationSize = Math.Clamp(s.TabSize, 1, 8);
        _editor.Options.HighlightCurrentLine = s.EditorHighlightCurrentLine;
    }

    public event EventHandler? CaretMoved;
    public TextEditor Inner => _editor;

    public string Text
    {
        get => _editor.Document.Text;
        set { _editor.Document.Text = value ?? ""; _lastText = _editor.Document.Text; }
    }

    public bool IsReadOnly { get => _editor.IsReadOnly; set => _editor.IsReadOnly = value; }
    public int CaretOffset { get => _editor.CaretOffset; set => _editor.CaretOffset = Math.Clamp(value, 0, _editor.Document.TextLength); }
    public string SelectedText => _editor.SelectedText;
    public int SelectionStart => _editor.SelectionStart;
    public int SelectionLength => _editor.SelectionLength;
    public (int line, int col) CaretPosition => (_editor.TextArea.Caret.Line, _editor.TextArea.Caret.Column);

    public void FocusEditor() => _editor.TextArea.Focus();

    /// <summary>Menu bar commands: undo, redo, cut, copy, paste, selectAll, find, replace, format, comment.</summary>
    public void Command(string name)
    {
        switch (name)
        {
            case "undo": _editor.Undo(); break;
            case "redo": _editor.Redo(); break;
            case "cut": _editor.Cut(); break;
            case "copy": _editor.Copy(); break;
            case "paste": _editor.Paste(); break;
            case "selectAll": _editor.SelectAll(); break;
            case "find" or "replace":
                if (_editor.SearchPanel is { } sp) { sp.IsReplaceMode = name == "replace"; sp.Open(); }
                return;
            case "format": FormatSql(); break;
            case "comment": ToggleComment(); break;
        }
        FocusEditor();
    }

    public void InsertAtCaret(string text)
    {
        _editor.Document.Insert(_editor.CaretOffset, text);
        FocusEditor();
    }

    public void ReplaceAll(string text)
    {
        _editor.Document.Replace(0, _editor.Document.TextLength, text);
    }

    public void Select(int start, int length)
    {
        start = Math.Clamp(start, 0, _editor.Document.TextLength);
        length = Math.Clamp(length, 0, _editor.Document.TextLength - start);
        _editor.Select(start, length);
        _editor.ScrollTo(_editor.Document.GetLineByOffset(start).LineNumber, 0);
    }

    /// <summary>Selected text if any, else the statement under the caret. Returns the text and its offset.</summary>
    public (string text, int offset) GetExecutableText(bool all)
    {
        if (!all && _editor.SelectionLength > 0) return (_editor.SelectedText, _editor.SelectionStart);
        if (all) return (Text, 0);
        var st = SqlSplitter.AtCaret(Text, _editor.CaretOffset);
        return st == null ? ("", 0) : (st.Value.Text, st.Value.Start);
    }

    public void MarkError(int offset, int length = 0)
    {
        _markers.Set(offset, length);
        if (offset >= 0 && offset <= _editor.Document.TextLength)
        {
            var line = _editor.Document.GetLineByOffset(offset);
            _editor.ScrollTo(line.LineNumber, offset - line.Offset);
        }
    }

    public void ClearMarkers() => _markers.Clear();

    public void FlashStatement(int offset, int length) => _statement.Flash(offset, length);

    private void ApplyTheme()
    {
        if (VisualRoot == null && _tm != null) return; // detached: nothing to repaint
        var variant = ActualThemeVariant;
        if (_themeApplied == variant && _tm != null) return;
        _themeApplied = variant;
        bool dark = variant == ThemeVariant.Dark;
        var registry = (dark ? DarkRegistry : LightRegistry).Value;
        if (_tm == null)
        {
            _tm = AvaloniaEdit.TextMate.TextMate.InstallTextMate(_editor, registry);
            _tm.SetGrammar(registry.GetScopeByLanguageId("sql"));
        }
        else _tm.SetTheme(registry.GetDefaultTheme());
        _editor.Background = this.FindResource("Bg1") as IBrush ?? Brushes.Transparent;
        _editor.LineNumbersForeground = this.FindResource("TextFaint") as IBrush ?? Brushes.Gray;
        _editor.TextArea.SelectionBrush = new SolidColorBrush(dark ? Color.Parse("#264F78") : Color.Parse("#ADD6FF"));
        _editor.TextArea.TextView.CurrentLineBackground = new SolidColorBrush(dark ? Color.Parse("#1F232B") : Color.Parse("#F3F6FA"));
        _editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent);
        _statement.Brush = new SolidColorBrush(dark ? Color.FromArgb(28, 79, 140, 255) : Color.FromArgb(22, 37, 99, 235));
    }

    // ------------------------------------------------------------------ keys

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (_completion != null && e.Key is Key.Enter or Key.Tab) return; // completion window handles it

        switch (e.Key)
        {
            case Key.Enter when ctrl && shift:
            case Key.F5:
                RunAllRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.Enter when ctrl:
            case Key.F9:
                RunStatementRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.E when ctrl && !shift:
                ExplainRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.Space when ctrl:
                _ = ShowCompletionAsync(); e.Handled = true; break;
            case Key.F when ctrl && shift:
            case Key.L when ctrl && alt:
                FormatSql(); e.Handled = true; break;
            case Key.OemQuestion when ctrl:
            case Key.Divide when ctrl:
                ToggleComment(); e.Handled = true; break;
            case Key.D when ctrl:
                DuplicateLine(); e.Handled = true; break;
            case Key.Up when alt:
                MoveLines(-1); e.Handled = true; break;
            case Key.Down when alt:
                MoveLines(1); e.Handled = true; break;
            case Key.U when ctrl && shift:
                ChangeCase(); e.Handled = true; break;
            case Key.S when ctrl:
                SaveRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.Pause when ctrl:
            case Key.Escape when shift:
                CancelRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.Tab when !shift && TryExpandSnippet():
                e.Handled = true; break;
        }
    }

    public void FormatSql()
    {
        var opts = new SqlFormatOptions { UppercaseKeywords = AppServices.Settings.UppercaseKeywords, IndentSize = AppServices.Settings.TabSize };
        if (_editor.SelectionLength > 0)
        {
            var start = _editor.SelectionStart;
            var formatted = SqlFormatter.Format(_editor.SelectedText, opts);
            _editor.Document.Replace(start, _editor.SelectionLength, formatted);
            _editor.Select(start, formatted.Length);
        }
        else
        {
            var caret = _editor.CaretOffset;
            _editor.Document.Replace(0, _editor.Document.TextLength, SqlFormatter.Format(Text, opts));
            CaretOffset = Math.Min(caret, _editor.Document.TextLength);
        }
    }

    public void ToggleComment()
    {
        var doc = _editor.Document;
        int startLine = doc.GetLineByOffset(_editor.SelectionStart).LineNumber;
        int endLine = doc.GetLineByOffset(_editor.SelectionStart + _editor.SelectionLength).LineNumber;
        var lines = Enumerable.Range(startLine, endLine - startLine + 1).Select(doc.GetLineByNumber).ToList();
        bool allCommented = lines.Where(l => doc.GetText(l).Trim().Length > 0).All(l => doc.GetText(l).TrimStart().StartsWith("--"));
        doc.BeginUpdate();
        foreach (var l in lines)
        {
            var t = doc.GetText(l);
            if (allCommented)
            {
                int i = t.IndexOf("--", StringComparison.Ordinal);
                if (i >= 0) doc.Remove(l.Offset + i, t.Length > i + 2 && t[i + 2] == ' ' ? 3 : 2);
            }
            else if (t.Trim().Length > 0)
            {
                int indent = t.Length - t.TrimStart().Length;
                doc.Insert(l.Offset + indent, "-- ");
            }
        }
        doc.EndUpdate();
    }

    private void DuplicateLine()
    {
        var doc = _editor.Document;
        if (_editor.SelectionLength > 0)
        {
            var sel = _editor.SelectedText;
            doc.Insert(_editor.SelectionStart + _editor.SelectionLength, sel);
            return;
        }
        var line = doc.GetLineByOffset(_editor.CaretOffset);
        doc.Insert(line.EndOffset, "\n" + doc.GetText(line));
    }

    private void MoveLines(int dir)
    {
        var doc = _editor.Document;
        var first = doc.GetLineByOffset(_editor.SelectionStart);
        var last = doc.GetLineByOffset(_editor.SelectionStart + _editor.SelectionLength);
        if (dir < 0 && first.PreviousLine == null) return;
        if (dir > 0 && last.NextLine == null) return;
        int caretCol = _editor.CaretOffset - doc.GetLineByOffset(_editor.CaretOffset).Offset;
        var block = doc.GetText(first.Offset, last.EndOffset - first.Offset);
        doc.BeginUpdate();
        if (dir < 0)
        {
            var prev = first.PreviousLine!;
            var prevText = doc.GetText(prev);
            doc.Replace(prev.Offset, last.EndOffset - prev.Offset, block + "\n" + prevText);
            _editor.CaretOffset = Math.Min(doc.TextLength, prev.Offset + caretCol);
        }
        else
        {
            var next = last.NextLine!;
            var nextText = doc.GetText(next);
            int start = first.Offset;
            doc.Replace(start, next.EndOffset - start, nextText + "\n" + block);
            _editor.CaretOffset = Math.Min(doc.TextLength, start + nextText.Length + 1 + caretCol);
        }
        doc.EndUpdate();
    }

    private void ChangeCase()
    {
        if (_editor.SelectionLength == 0) return;
        var s = _editor.SelectedText;
        var start = _editor.SelectionStart;
        var t = s == s.ToUpperInvariant() ? s.ToLowerInvariant() : s.ToUpperInvariant();
        _editor.Document.Replace(start, s.Length, t);
        _editor.Select(start, t.Length);
    }

    private bool TryExpandSnippet()
    {
        var doc = _editor.Document;
        int caret = _editor.CaretOffset;
        int s = caret;
        while (s > 0 && (char.IsLetterOrDigit(doc.GetCharAt(s - 1)) || doc.GetCharAt(s - 1) == '_')) s--;
        if (s == caret) return false;
        var word = doc.GetText(s, caret - s);
        var snip = AppServices.Snippets.Items.FirstOrDefault(x => !x.IsSavedQuery && string.Equals(x.Trigger, word, StringComparison.OrdinalIgnoreCase));
        if (snip == null) return false;
        var line = doc.GetLineByOffset(s);
        var indent = new string(doc.GetText(line).TakeWhile(char.IsWhiteSpace).ToArray());
        var body = snip.Body.Replace("\n", "\n" + indent);
        int firstPh = body.IndexOf("${", StringComparison.Ordinal);
        int phEnd = firstPh >= 0 ? body.IndexOf('}', firstPh) : -1;
        doc.Replace(s, caret - s, body);
        if (firstPh >= 0 && phEnd > firstPh) _editor.Select(s + firstPh, phEnd - firstPh + 1);
        return true;
    }

    // ------------------------------------------------------------------ completion

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (_completion != null && !string.IsNullOrEmpty(e.Text) && !char.IsLetterOrDigit(e.Text[0]) && e.Text[0] != '_')
        {
            // Let punctuation close the window without inserting the selection (except '.').
            if (e.Text[0] != '.') _completion.Close();
        }
    }

    private void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text)) return;
        char ch = e.Text[0];
        if (!AppServices.Settings.AutoCompleteOnType) return;
        if (_completion != null) return;
        if (ch == '.') { ShowCompletion(false); return; }
        if (char.IsLetter(ch) || ch == '_')
        {
            // trigger after the second letter of a word to avoid noise while typing keywords
            int c = _editor.CaretOffset;
            int s = c;
            var doc = _editor.Document;
            while (s > 0 && (char.IsLetterOrDigit(doc.GetCharAt(s - 1)) || doc.GetCharAt(s - 1) == '_')) s--;
            if (c - s >= 2 && !InStringOrComment(c)) ShowCompletion(false);
        }
        else if (ch is ' ' or '=' or '<' or '>' && !InStringOrComment(_editor.CaretOffset)
                 && CompletionEngine.ValueContextAt(Text, _editor.CaretOffset, SchemaProvider?.Invoke()) is { } vc && CompletionEngine.ValueSuggestions(vc).Count > 0)
        {
            ShowCompletion(false); // created_at = |  → dates, intervals and the calendar
        }
        else if (ch == ' ' && _editor.CaretOffset >= 5)
        {
            var before = _editor.Document.GetText(Math.Max(0, _editor.CaretOffset - 6), Math.Min(6, _editor.CaretOffset)).TrimEnd().ToUpperInvariant();
            if (before.EndsWith("FROM") || before.EndsWith("JOIN") || before.EndsWith("INTO") || before.EndsWith("UPDATE")) ShowCompletion(false);
        }
    }

    /// <summary>
    /// Calendar / Unix time picker for the column compared at the caret (<c>created_at = |</c>). Inserts a quoted
    /// date/time literal, or a number for integer Unix-time columns.
    /// </summary>
    public void OpenPicker(bool unixFirst)
    {
        var ctx = CompletionEngine.ValueContextAt(Text, _editor.CaretOffset, SchemaProvider?.Invoke());
        if (ctx == null) return;
        var col = new Data.GridColumn { Name = ctx.Column, TypeName = ctx.Type };
        var panel = new Data.ValueHelperPanel(col, null, canApply: true, showNull: false);
        bool integer = panel.Kind == Data.ValueHelperPanel.HelperKind.UnixInteger;
        int at = _editor.CaretOffset;
        panel.Applied += v =>
        {
            _picker.IsOpen = false;
            if (v == null) return;
            var insert = integer ? v : Ident.Literal(v);
            _editor.Document.Insert(Math.Min(at, _editor.Document.TextLength), insert);
            _editor.CaretOffset = Math.Min(at + insert.Length, _editor.Document.TextLength);
            FocusEditor();
        };
        var caret = _editor.TextArea.Caret.CalculateCaretRectangle();
        var scroll = _editor.TextArea.TextView.ScrollOffset;
        _picker.PlacementRect = new Rect(caret.X - scroll.X, caret.Y - scroll.Y, Math.Max(1, caret.Width), caret.Height);
        _picker.Child = panel;
        PickerPanel = panel;
        _picker.IsOpen = true;
        if (unixFirst) panel.FocusUnix();
    }

    private bool InStringOrComment(int caret)
    {
        var line = _editor.Document.GetLineByOffset(caret);
        var text = _editor.Document.GetText(line.Offset, caret - line.Offset);
        if (text.Contains("--")) return true;
        return text.Count(c => c == '\'') % 2 == 1;
    }

    /// <summary>The open completion window (for tests).</summary>
    internal CompletionWindow? Completion => _completion;

    /// <summary>Labels in the open completion list (empty when closed).</summary>
    public IReadOnlyList<string> CompletionLabels => _completion?.CompletionList.CompletionData.Select(d => d.Text).ToList() ?? new List<string>();

    /// <summary>
    /// Ctrl+Space. Completion reads the in-memory snapshot, so this is instant; only if the snapshot has not
    /// arrived yet (first seconds after connecting) does it wait briefly for it, without blocking typing.
    /// </summary>
    public async Task ShowCompletionAsync()
    {
        if (SchemaProvider?.Invoke() == null && SchemaLoader != null)
        {
            int caret = _editor.CaretOffset, length = _editor.Document.TextLength;
            var load = SchemaLoader();
            await Task.WhenAny(load, Task.Delay(3000));
            if (_editor.CaretOffset != caret || _editor.Document.TextLength != length) return; // user moved on
            if (load.IsCompletedSuccessfully && load.Result != null) { ShowCompletion(true, load.Result); return; }
        }
        ShowCompletion(force: true);
    }

    public void ShowCompletion(bool force) => ShowCompletion(force, SchemaProvider?.Invoke());

    private void ShowCompletion(bool force, SchemaCache? schema)
    {
        var result = CompletionEngine.Complete(Text, _editor.CaretOffset, schema, AppServices.Settings.UppercaseKeywords);
        var items = result.Items;
        if (items.Count == 0) return;
        if (!force && result.ReplaceLength > 0 && items.Count == 1 && string.Equals(items[0].Label, Text.Substring(result.ReplaceStart, result.ReplaceLength), StringComparison.OrdinalIgnoreCase)) return;
        _completion?.Close();
        var w = new CompletionWindow(_editor.TextArea)
        {
            StartOffset = result.ReplaceStart,
            EndOffset = result.ReplaceStart + result.ReplaceLength,
            CloseWhenCaretAtBeginning = true,
            CloseAutomatically = true,
            Width = 460,
            MaxHeight = 320,
        };
        var list = w.CompletionList.CompletionData;
        foreach (var i in items) list.Add(new SqlCompletionData(i, OpenPicker));
        w.CompletionList.IsFiltering = true;
        w.Closed += (_, _) => _completion = null;
        _completion = w;
        w.Show();
        if (result.ReplaceLength > 0) w.CompletionList.SelectItem(Text.Substring(result.ReplaceStart, result.ReplaceLength));
        else w.CompletionList.SelectedItem = list.FirstOrDefault();
    }

    private sealed class SqlCompletionData(CompletionItem item, Action<bool> openPicker) : ICompletionData
    {
        public IImage? Image => null;
        public string Text => item.Label;
        public object Content
        {
            get
            {
                var p = new DockPanel { LastChildFill = true };
                var icon = new AppIcon
                {
                    Kind = item.Kind switch
                    {
                        CompletionKind.Table => MaterialIconKind.TableLarge, CompletionKind.View => MaterialIconKind.TableEye,
                        CompletionKind.Column => MaterialIconKind.TableColumn, CompletionKind.Function => MaterialIconKind.FunctionVariant,
                        CompletionKind.Schema => MaterialIconKind.FolderTable, CompletionKind.Join => MaterialIconKind.SetMerge,
                        CompletionKind.Alias => MaterialIconKind.Tag, CompletionKind.Type => MaterialIconKind.Shape,
                        CompletionKind.Snippet => MaterialIconKind.CodeTags, CompletionKind.Picker => MaterialIconKind.CalendarRange,
                        CompletionKind.Value => MaterialIconKind.ProgressClock, _ => MaterialIconKind.Key,
                    },
                    Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0),
                    Foreground = item.Kind switch
                    {
                        CompletionKind.Table or CompletionKind.View => Icons.Brush("#3FA7D6"), CompletionKind.Column => Icons.Brush("#8B7CF6"),
                        CompletionKind.Function => Icons.Brush("#E07A5F"), CompletionKind.Join => Icons.Brush("#2BB673"),
                        CompletionKind.Schema => Icons.Brush("#D9A441"), _ => Icons.Brush("#8A93A3"),
                    },
                };
                DockPanel.SetDock(icon, Dock.Left);
                p.Children.Add(icon);
                if (item.Detail != null)
                {
                    var d = new TextBlock { Text = item.Detail, Opacity = 0.55, FontSize = 11, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
                    DockPanel.SetDock(d, Dock.Right);
                    p.Children.Add(d);
                }
                p.Children.Add(new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                return p;
            }
        }
        public object? Description => item.Description ?? item.Detail;
        public double Priority => item.Priority;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            if (item.InsertText is CompletionEngine.PickDate or CompletionEngine.PickUnix)
            {
                // remove what was typed, then open the calendar at the caret
                textArea.Document.Replace(completionSegment, "");
                Avalonia.Threading.Dispatcher.UIThread.Post(() => openPicker(item.InsertText == CompletionEngine.PickUnix));
                return;
            }
            textArea.Document.Replace(completionSegment, item.InsertText);
        }
    }

    // ------------------------------------------------------------------ renderers

    private sealed class MarkerRenderer(TextEditor editor) : IBackgroundRenderer
    {
        private int _offset = -1, _length;
        public KnownLayer Layer => KnownLayer.Selection;

        public void Set(int offset, int length)
        {
            _offset = offset;
            var doc = editor.Document;
            if (length <= 0 && offset >= 0 && offset < doc.TextLength)
            {
                int e = offset;
                while (e < doc.TextLength && (char.IsLetterOrDigit(doc.GetCharAt(e)) || doc.GetCharAt(e) is '_' or '"' or '.')) e++;
                length = Math.Max(1, e - offset);
            }
            _length = length;
            editor.TextArea.TextView.InvalidateLayer(Layer);
        }

        public void Clear()
        {
            if (_offset < 0) return;
            _offset = -1;
            editor.TextArea.TextView.InvalidateLayer(Layer);
        }

        public void Draw(TextView textView, DrawingContext ctx)
        {
            if (_offset < 0 || _offset + _length > editor.Document.TextLength) return;
            var seg = new TextSegment { StartOffset = _offset, Length = _length };
            var pen = new Pen(new SolidColorBrush(Color.Parse("#F26B6B")), 1.4);
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, seg))
            {
                ctx.FillRectangle(new SolidColorBrush(Color.FromArgb(40, 242, 107, 107)), r);
                var y = r.Bottom - 1;
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(r.Left, y), false);
                    for (double x = r.Left; x < r.Right; x += 4)
                    {
                        g.LineTo(new Point(x + 2, y - 2));
                        g.LineTo(new Point(x + 4, y));
                    }
                    g.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, geo);
            }
        }
    }

    /// <summary>Subtly highlights the statement Ctrl+Enter would run.</summary>
    private sealed class StatementRenderer(TextEditor editor) : IBackgroundRenderer
    {
        private (int start, int end) _range = (-1, -1);
        private DateTime _flashUntil;
        private (int, int) _flash;
        private bool _pending;
        public IBrush Brush { get; set; } = new SolidColorBrush(Color.FromArgb(24, 79, 140, 255));
        public KnownLayer Layer => KnownLayer.Background;

        /// <summary>
        /// Recomputes once the pending input is handled: finding the statement splits the whole script, which
        /// should happen once per burst of typing or arrow keys, not on every caret move.
        /// </summary>
        public void RequestUpdate()
        {
            if (_pending) return;
            _pending = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { _pending = false; Update(); }, Avalonia.Threading.DispatcherPriority.Background);
        }

        public void Update()
        {
            var text = editor.Document.Text;
            if (text.Length > 300_000) { _range = (-1, -1); return; }
            var all = SqlSplitter.Split(text);
            if (all.Count < 2) { if (_range.start != -1) { _range = (-1, -1); editor.TextArea.TextView.InvalidateLayer(Layer); } return; }
            var st = SqlSplitter.AtCaret(text, editor.CaretOffset);
            var r = st == null ? (-1, -1) : (st.Value.Start, st.Value.End);
            if (r != _range) { _range = r; editor.TextArea.TextView.InvalidateLayer(Layer); }
        }

        public void Flash(int start, int length)
        {
            _flash = (start, start + length);
            _flashUntil = DateTime.Now.AddMilliseconds(450);
            editor.TextArea.TextView.InvalidateLayer(Layer);
            Avalonia.Threading.DispatcherTimer.RunOnce(() => editor.TextArea.TextView.InvalidateLayer(Layer), TimeSpan.FromMilliseconds(500));
        }

        public void Draw(TextView textView, DrawingContext ctx)
        {
            var (s, e) = DateTime.Now < _flashUntil ? _flash : _range;
            if (s < 0 || e > editor.Document.TextLength || e <= s) return;
            var brush = DateTime.Now < _flashUntil ? new SolidColorBrush(Color.FromArgb(60, 79, 140, 255)) : Brush;
            var seg = new TextSegment { StartOffset = s, Length = e - s };
            var b = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2, ExtendToFullWidthAtLineEnd = true };
            b.AddSegment(textView, seg);
            var geo = b.CreateGeometry();
            if (geo != null) ctx.DrawGeometry(brush, null, geo);
        }
    }
}
