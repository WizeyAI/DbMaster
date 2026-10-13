using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml;
using DbMaster.Core.Completion;
using DbMaster.Core.Sql;
using DbMaster.Wpf.Services;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;

namespace DbMaster.Wpf.Controls;

/// <summary>
/// SQL editor: AvalonEdit with PostgreSQL highlighting, schema-aware completion, error squiggles, current-statement
/// highlight and DataGrip/VS Code style shortcuts.
/// </summary>
public sealed class SqlEditor : UserControl
{
    private readonly TextEditor _editor;
    private readonly SearchPanel _search;
    private CompletionWindow? _completion;
    private readonly Popup _picker;
    private bool? _darkApplied;

    /// <summary>The date / Unix time picker currently open (for tests).</summary>
    public Data.ValueHelperPanel? PickerPanel { get; private set; }
    private readonly MarkerRenderer _markers;
    private readonly StatementRenderer _statement;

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
    public event EventHandler? CaretMoved;

    public SqlEditor()
    {
        _editor = new TextEditor
        {
            ShowLineNumbers = AppServices.Settings.EditorShowLineNumbers,
            FontFamily = new FontFamily(AppServices.Settings.EditorFontFamily),
            FontSize = AppServices.Settings.EditorFontSize,
            WordWrap = AppServices.Settings.EditorWordWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(4, 4, 0, 0),
        };
        TextOptions.SetTextFormattingMode(_editor, TextFormattingMode.Display);
        _editor.Options.IndentationSize = AppServices.Settings.TabSize;
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.HighlightCurrentLine = AppServices.Settings.EditorHighlightCurrentLine;
        _editor.Options.EnableRectangularSelection = true;
        _editor.Options.AllowScrollBelowDocument = true;
        _editor.Options.CutCopyWholeLine = true;
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.TextArea.TextView.Margin = new Thickness(6, 0, 0, 0);
        _markers = new MarkerRenderer(_editor);
        _statement = new StatementRenderer(_editor);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_statement);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_markers);
        _editor.TextArea.TextEntered += OnTextEntered;
        _editor.TextArea.TextEntering += OnTextEntering;
        _editor.TextArea.Caret.PositionChanged += (_, _) => { _statement.RequestUpdate(); CaretMoved?.Invoke(this, EventArgs.Empty); };
        _editor.Document.TextChanged += (_, _) => { _markers.Clear(); TextChanged?.Invoke(this, EventArgs.Empty); };
        _editor.PreviewKeyDown += OnKeyDown;
        _search = SearchPanel.Install(_editor);
        _picker = new Popup
        {
            PlacementTarget = _editor.TextArea.TextView, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
        };
        _picker.Closed += (_, _) => { _picker.Child = null; PickerPanel = null; };
        Content = new Grid { Children = { _editor, _picker } };
        _editor.SetResourceReference(Control.BackgroundProperty, "Bg1");
        _editor.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        _editor.SetResourceReference(TextEditor.LineNumbersForegroundProperty, "TextFaint");
        Loaded += (_, _) =>
        {
            ApplyTheme();
            ApplySettings();
            AppServices.SettingsChanged += ApplySettings;
            Appearance.Changed += ApplyTheme;
        };
        Unloaded += (_, _) =>
        {
            AppServices.SettingsChanged -= ApplySettings;
            Appearance.Changed -= ApplyTheme;
        };
    }

    /// <summary>Font, line numbers, wrapping and indentation from the app settings (applied live).</summary>
    public void ApplySettings()
    {
        var s = AppServices.Settings;
        _editor.ShowLineNumbers = s.EditorShowLineNumbers;
        if (_editor.FontFamily.Source != s.EditorFontFamily) _editor.FontFamily = new FontFamily(s.EditorFontFamily);
        _editor.FontSize = Math.Clamp(s.EditorFontSize, 8, 32);
        _editor.WordWrap = s.EditorWordWrap;
        _editor.Options.IndentationSize = Math.Clamp(s.TabSize, 1, 8);
        _editor.Options.HighlightCurrentLine = s.EditorHighlightCurrentLine;
    }

    public TextEditor Inner => _editor;

    public string Text
    {
        get => _editor.Document.Text;
        set => _editor.Document.Text = value ?? "";
    }

    public bool IsReadOnly { get => _editor.IsReadOnly; set => _editor.IsReadOnly = value; }
    public int CaretOffset { get => _editor.CaretOffset; set => _editor.CaretOffset = Math.Clamp(value, 0, _editor.Document.TextLength); }
    public string SelectedText => _editor.SelectedText;
    public int SelectionStart => _editor.SelectionStart;
    public int SelectionLength => _editor.SelectionLength;
    public (int line, int col) CaretPosition => (_editor.TextArea.Caret.Line, _editor.TextArea.Caret.Column);

    public void FocusEditor()
    {
        _editor.TextArea.Focus();
        Keyboard.Focus(_editor.TextArea);
    }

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
                _search.Open();
                if (_editor.SelectionLength > 0 && !_editor.SelectedText.Contains('\n')) _search.SearchPattern = _editor.SelectedText;
                _search.Reactivate();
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

    public void ReplaceAll(string text) => _editor.Document.Replace(0, _editor.Document.TextLength, text);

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

    // ------------------------------------------------------------------ theme

    private void ApplyTheme()
    {
        bool dark = Appearance.IsDark;
        if (_darkApplied == dark) return;
        _darkApplied = dark;
        _editor.SyntaxHighlighting = PgHighlighting.For(dark);
        _editor.TextArea.SelectionBrush = Frozen(dark ? Color.FromRgb(0x26, 0x4F, 0x78) : Color.FromRgb(0xAD, 0xD6, 0xFF));
        _editor.TextArea.SelectionForeground = null;
        _editor.TextArea.SelectionBorder = null;
        _editor.TextArea.SelectionCornerRadius = 2;
        _editor.TextArea.TextView.CurrentLineBackground = Frozen(dark ? Color.FromRgb(0x2B, 0x2D, 0x31) : Color.FromRgb(0xF3, 0xF6, 0xFA));
        _editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
        _statement.Brush = Frozen(dark ? Color.FromArgb(28, 79, 140, 255) : Color.FromArgb(22, 37, 99, 235));
        _search.MarkerBrush = Frozen(dark ? Color.FromArgb(110, 120, 100, 30) : Color.FromArgb(120, 255, 210, 80));
        _editor.TextArea.TextView.Redraw();
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    // ------------------------------------------------------------------ keys

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control);
        bool shift = mods.HasFlag(ModifierKeys.Shift);
        bool alt = mods.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_completion != null && key is Key.Enter or Key.Tab) return; // completion window handles it

        switch (key)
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
            case Key.F when ctrl:
            case Key.H when ctrl:
                Command("find"); e.Handled = true; break;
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
            case Key.Cancel when ctrl:
            case Key.Escape when shift:
                CancelRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; break;
            case Key.Tab when !shift && !ctrl && _editor.SelectionLength == 0 && TryExpandSnippet():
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

    private void OnTextEntering(object? sender, TextCompositionEventArgs e)
    {
        if (_completion != null && !string.IsNullOrEmpty(e.Text) && !char.IsLetterOrDigit(e.Text[0]) && e.Text[0] != '_')
        {
            // let punctuation close the window without inserting the selection (except '.')
            if (e.Text[0] != '.') _completion.Close();
        }
    }

    private void OnTextEntered(object? sender, TextCompositionEventArgs e)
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
        _picker.PlacementRectangle = new Rect(caret.X - scroll.X, caret.Y - scroll.Y, Math.Max(1, caret.Width), caret.Height);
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
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            BorderThickness = new Thickness(1),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 13,
        };
        // an opaque surface in the app's palette, compact rows
        w.SetResourceReference(Control.BackgroundProperty, "Popup");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        w.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        w.CompletionList.SetResourceReference(Control.BackgroundProperty, "Popup");
        w.CompletionList.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var list = w.CompletionList.CompletionData;
        foreach (var i in items) list.Add(new SqlCompletionData(i, OpenPicker));
        w.CompletionList.IsFiltering = true;
        w.Closed += (_, _) => _completion = null;
        _completion = w;
        w.Show();
        if (w.CompletionList.ListBox is { } lb)
        {
            lb.SetResourceReference(Control.BackgroundProperty, "Popup");
            lb.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            lb.BorderThickness = new Thickness(0);
        }
        if (result.ReplaceLength > 0) w.CompletionList.SelectItem(Text.Substring(result.ReplaceStart, result.ReplaceLength));
        else w.CompletionList.SelectedItem = list.FirstOrDefault();
    }

    private sealed class SqlCompletionData(CompletionItem item, Action<bool> openPicker) : ICompletionData
    {
        public ImageSource? Image => null;
        public string Text => item.Label;
        public object Content
        {
            get
            {
                var p = new DockPanel { LastChildFill = true, Height = 20 };
                var icon = new AppIcon
                {
                    Kind = item.Kind switch
                    {
                        CompletionKind.Table => IconKind.TableLarge, CompletionKind.View => IconKind.TableEye,
                        CompletionKind.Column => IconKind.TableColumn, CompletionKind.Function => IconKind.FunctionVariant,
                        CompletionKind.Schema => IconKind.FolderTable, CompletionKind.Join => IconKind.SetMerge,
                        CompletionKind.Alias => IconKind.Tag, CompletionKind.Type => IconKind.Shape,
                        CompletionKind.Snippet => IconKind.CodeTags, CompletionKind.Picker => IconKind.CalendarRange,
                        CompletionKind.Value => IconKind.ProgressClock, _ => IconKind.Key,
                    },
                    Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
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
                    var d = new TextBlock { Text = item.Detail, Opacity = 0.6, FontSize = 11, Margin = new Thickness(10, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(d, Dock.Right);
                    p.Children.Add(d);
                }
                p.Children.Add(new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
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
                UiThread.Post(() => openPicker(item.InsertText == CompletionEngine.PickUnix));
                return;
            }
            textArea.Document.Replace(completionSegment, item.InsertText);
        }
    }

    // ------------------------------------------------------------------ highlighting

    /// <summary>
    /// Loads the PostgreSQL highlighting definitions on a background thread at startup, so the first editor (first
    /// query or table tab) does not stall the window.
    /// </summary>
    public static void Prewarm() => Task.Run(() =>
    {
        try { PgHighlighting.Warm(); }
        catch { /* built again when an editor needs it */ }
    });

    /// <summary>PostgreSQL syntax colouring in VS Code's Light+ / Dark+ colours, built once per theme.</summary>
    private static class PgHighlighting
    {
        private static IHighlightingDefinition? _light, _dark;
        private static readonly object Gate = new();

        public static void Warm() { Build(false); Build(true); }

        public static IHighlightingDefinition For(bool dark) => Build(dark);

        private static IHighlightingDefinition Build(bool dark)
        {
            lock (Gate)
            {
                ref var slot = ref dark ? ref _dark : ref _light;
                if (slot != null) return slot;
                var (kw, str, com, num, type, fn, ident) = dark
                    ? ("#569CD6", "#CE9178", "#6A9955", "#B5CEA8", "#4EC9B0", "#DCDCAA", "#9CDCFE")
                    : ("#0000FF", "#A31515", "#008000", "#098658", "#267F99", "#795E26", "#001080");
                var xshd = $"""
<SyntaxDefinition name="PostgreSQL" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
  <Color name="Comment" foreground="{com}" />
  <Color name="String" foreground="{str}" />
  <Color name="Keyword" foreground="{kw}" />
  <Color name="Type" foreground="{type}" />
  <Color name="Number" foreground="{num}" />
  <Color name="Function" foreground="{fn}" />
  <Color name="Quoted" foreground="{ident}" />
  <RuleSet ignoreCase="true">
    <Span color="Comment" begin="--" />
    <Span color="Comment" multiline="true" begin="/\*" end="\*/" />
    <Span color="String" multiline="true" begin="\$[A-Za-z_]*\$" end="\$[A-Za-z_]*\$" />
    <Span color="String" multiline="true" begin="[EeBbXxNn]?'" end="'" />
    <Span color="Quoted" begin="&quot;" end="&quot;" />
    <Keywords color="Keyword">{Words(Keywords)}</Keywords>
    <Keywords color="Type">{Words(Types)}</Keywords>
    <Rule color="Function">\b[A-Za-z_][A-Za-z0-9_]*(?=\s*\()</Rule>
    <Rule color="Number">\b[0-9]+(\.[0-9]+)?([eE][+-]?[0-9]+)?\b</Rule>
  </RuleSet>
</SyntaxDefinition>
""";
                using var reader = XmlReader.Create(new StringReader(xshd));
                slot = HighlightingLoader.Load(HighlightingLoader.LoadXshd(reader), HighlightingManager.Instance);
                return slot;
            }
        }

        private static string Words(string list) => string.Concat(list.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => $"<Word>{w}</Word>"));

        private const string Keywords =
            "select from where and or not in is null as on join left right full inner outer cross natural using group by order having limit offset " +
            "insert into values update set delete returning create alter drop table view materialized index unique primary key foreign references " +
            "constraint check default schema database sequence function procedure trigger returns language begin commit rollback savepoint release " +
            "transaction case when then else end distinct all any some exists between like ilike similar union intersect except with recursive " +
            "grant revoke to cascade restrict if replace explain analyze verbose vacuum reindex cluster truncate copy do declare return perform raise " +
            "notice exception loop for while foreach execute call over partition window rows range filter within asc desc nulls first last fetch next " +
            "only lateral true false current_date current_time current_timestamp current_user session_user localtime localtimestamp extension owner " +
            "tablespace role user policy rule comment add column rename type collate deferrable initially deferred immediate generated always identity " +
            "stored conflict nothing listen notify unlisten lock share mode nowait skip locked of tablesample array row cast at zone interval escape " +
            "concurrently temporary temp unlogged inherits attach detach overriding system value enable disable security definer invoker volatile stable immutable strict " +
            "leading trailing both substring position overlay placing trim extract";

        private const string Types =
            "int int2 int4 int8 integer smallint bigint serial bigserial smallserial numeric decimal real double precision float float4 float8 money " +
            "text varchar char character varying bpchar name citext bytea boolean bool date time timestamp timestamptz timetz uuid json jsonb xml " +
            "inet cidr macaddr point line lseg box path polygon circle tsvector tsquery oid regclass regtype regproc void record setof bit varbit int4range int8range numrange tsrange tstzrange daterange";
    }

    // ------------------------------------------------------------------ renderers

    private sealed class MarkerRenderer(TextEditor editor) : IBackgroundRenderer
    {
        private int _offset = -1, _length;
        private static readonly Pen Squiggle = FrozenPen(Color.FromRgb(0xF2, 0x6B, 0x6B), 1.4);
        private static readonly Brush Fill = FrozenBrush(Color.FromArgb(40, 242, 107, 107));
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
            foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, seg))
            {
                ctx.DrawRectangle(Fill, null, r);
                var y = r.Bottom - 1;
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(new Point(r.Left, y), false, false);
                    for (double x = r.Left; x < r.Right; x += 4)
                    {
                        g.LineTo(new Point(x + 2, y - 2), true, false);
                        g.LineTo(new Point(x + 4, y), true, false);
                    }
                }
                geo.Freeze();
                ctx.DrawGeometry(null, Squiggle, geo);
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
        private static readonly Brush FlashBrush = FrozenBrush(Color.FromArgb(60, 79, 140, 255));
        public Brush Brush { get; set; } = FrozenBrush(Color.FromArgb(24, 79, 140, 255));
        public KnownLayer Layer => KnownLayer.Background;

        /// <summary>
        /// Recomputes once the pending input is handled: finding the statement splits the whole script, which
        /// should happen once per burst of typing or arrow keys, not on every caret move.
        /// </summary>
        public void RequestUpdate()
        {
            if (_pending) return;
            _pending = true;
            UiThread.Post(() => { _pending = false; Update(); }, System.Windows.Threading.DispatcherPriority.Background);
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
            UiThread.RunOnce(() => editor.TextArea.TextView.InvalidateLayer(Layer), TimeSpan.FromMilliseconds(500));
        }

        public void Draw(TextView textView, DrawingContext ctx)
        {
            bool flashing = DateTime.Now < _flashUntil;
            var (s, e) = flashing ? _flash : _range;
            if (s < 0 || e > editor.Document.TextLength || e <= s) return;
            var seg = new TextSegment { StartOffset = s, Length = e - s };
            var b = new BackgroundGeometryBuilder { AlignToWholePixels = true, CornerRadius = 2, ExtendToFullWidthAtLineEnd = true };
            b.AddSegment(textView, seg);
            var geo = b.CreateGeometry();
            if (geo != null) ctx.DrawGeometry(flashing ? FlashBrush : Brush, null, geo);
        }
    }

    private static Brush FrozenBrush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen FrozenPen(Color c, double w) { var p = new Pen(FrozenBrush(c), w); p.Freeze(); return p; }
}
