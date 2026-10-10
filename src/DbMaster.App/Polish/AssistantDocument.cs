using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Controls;
using DbMaster.App.Services;
using DbMaster.App.Tools;
using DbMaster.App.ViewModels;
using DbMaster.Core.Ai;
using DbMaster.Core.Storage;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Polish;

public sealed partial class AssistantExchange : ObservableObject
{
    public AssistantTask Task { get; init; }
    public string Question { get; init; } = "";
    [ObservableProperty] private string _answer = "";
    [ObservableProperty] private bool _isStreaming;
    [ObservableProperty] private string? _error;
    public string? Sql => SqlAssistant.ExtractSql(Answer);
}

public sealed partial class AssistantViewModel : DocumentViewModel
{
    /// <summary>Test hook: replaces the API call.</summary>
    public static Func<string, SchemaContext, CancellationToken, IAsyncEnumerable<string>>? TestStreamer { get; set; }

    private WeakReference<QueryDocumentViewModel>? _query;
    private CancellationTokenSource? _cts;
    public ObservableCollection<AssistantExchange> Exchanges { get; } = new();
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string? _contextNote;

    public AssistantViewModel(QueryDocumentViewModel? query)
    {
        Title = "AI assistant";
        Icon = MaterialIconKind.Creation;
        Bind(query);
    }

    public void Bind(QueryDocumentViewModel? q)
    {
        if (q != null) _query = new WeakReference<QueryDocumentViewModel>(q);
        Subtitle = q?.Profile != null ? $"for {q.Title} · {q.Profile.Name} · {q.Database}" : null;
    }

    public QueryDocumentViewModel? Query =>
        _query != null && _query.TryGetTarget(out var q) && Main.Documents.Contains(q) ? q : Main.Documents.OfType<QueryDocumentViewModel>().LastOrDefault();

    public static bool IsConfigured => AppServices.Settings.AiEnabled && !string.IsNullOrEmpty(SecretProtector.Unprotect(AppServices.Settings.AiKeyProtected)) || TestStreamer != null;

    public override string? StatusText => ContextNote;

    public async Task RunAsync(AssistantTask task)
    {
        if (IsRunning) return;
        if (!IsConfigured)
        {
            await Dialogs.InfoAsync("AI assistant", "Turn the assistant on and add your Claude API key in Settings › AI assistant.");
            await PolishActions.OpenSettingsAsync(Main, "ai");
            return;
        }
        var q = Query;
        var sql = q?.Host?.GetExecutableText(all: false).text;
        if (string.IsNullOrWhiteSpace(sql)) sql = q?.Host?.Text;
        string? error = null;
        if (task == AssistantTask.Fix)
        {
            var m = q?.Messages.LastOrDefault(x => x.IsError);
            if (m == null) { Dialogs.Notify("The query tab has no error to fix."); return; }
            error = m.Text + (m.HasDetail ? "\n" + m.Detail : "");
        }
        if (task != AssistantTask.Ask && string.IsNullOrWhiteSpace(sql)) { Dialogs.Notify("Write or select a query in the editor first."); return; }
        var question = Input.Trim();
        if (task == AssistantTask.Ask && question.Length == 0) return;

        var schema = new SchemaContext("(schema not shared)", 0, 0);
        if (AppServices.Settings.AiSendSchema && q?.Server != null && q.Database != null)
        {
            var cache = await AppServices.Caches.GetAsync(q.Server, q.Database);
            schema = SqlAssistant.BuildSchemaContext(cache);
        }
        ContextNote = !AppServices.Settings.AiSendSchema ? "Schema sharing is off" :
            schema.OmittedTables > 0 ? $"Schema context: {schema.Tables} tables sent, {schema.OmittedTables} not sent (too large)" : $"Schema context: {schema.Tables} tables";
        OnPropertyChanged(nameof(StatusText));

        var label = task switch
        {
            AssistantTask.Explain => "Explain this query",
            AssistantTask.Fix => "Fix the last error",
            AssistantTask.Optimize => "Make this query faster",
            _ => question,
        };
        var ex = new AssistantExchange { Task = task, Question = label + (task != AssistantTask.Ask && question.Length > 0 ? $" — {question}" : ""), IsStreaming = true };
        Exchanges.Add(ex);
        Input = "";
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var prompt = SqlAssistant.Prompt(task, task == AssistantTask.Ask ? question : (question.Length > 0 ? question : null), sql, error);
        var buffer = new System.Text.StringBuilder();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Background, (_, _) => ex.Answer = buffer.ToString());
        timer.Start();
        try
        {
            var stream = TestStreamer?.Invoke(prompt, schema, _cts.Token) ?? new SqlAssistant(new AssistantOptions(
                SecretProtector.Unprotect(AppServices.Settings.AiKeyProtected)!, AppServices.Settings.AiModel, AppServices.Settings.AiEffort, AppServices.Settings.AiEndpoint)).StreamAsync(prompt, schema, _cts.Token);
            await Task.Run(async () =>
            {
                await foreach (var chunk in stream) lock (buffer) buffer.Append(chunk);
            });
        }
        catch (OperationCanceledException) { ex.Error = "Stopped."; }
        catch (Anthropic.Exceptions.AnthropicUnauthorizedException) { ex.Error = "The API key was rejected. Check it in Settings › AI assistant."; }
        catch (Anthropic.Exceptions.AnthropicRateLimitException) { ex.Error = "Rate limited by the API. Wait a moment and try again."; }
        catch (Anthropic.Exceptions.AnthropicApiException apiEx) { ex.Error = "The API returned an error: " + apiEx.Message; }
        catch (Exception other) { ex.Error = other.Message; }
        finally
        {
            timer.Stop();
            ex.Answer = buffer.ToString();
            ex.IsStreaming = false;
            IsRunning = false;
        }
    }

    public void Stop() => _cts?.Cancel();

    public void UseSql(AssistantExchange ex, bool replace, bool run)
    {
        var sql = ex.Sql;
        var q = Query;
        if (sql == null) return;
        if (q?.Host == null)
        {
            q = Main.OpenQuery(Main.CurrentProfile(), Main.CurrentDatabase(), sql);
            if (run) Dispatcher.UIThread.Post(() => _ = q.RunAsync(true), DispatcherPriority.Background);
            return;
        }
        if (replace) q.Host.Text = sql; else q.Host.Insert((q.Host.Text.Length > 0 ? "\n\n" : "") + sql);
        Main.ActiveDocument = q;
        if (run) Dispatcher.UIThread.Post(() => _ = q.RunAsync(all: replace), DispatcherPriority.Background);
    }
}

public sealed class AssistantView : UserControl
{
    private AssistantViewModel? _vm;
    private readonly StackPanel _list = new() { Spacing = 14, Margin = new Thickness(18, 16) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 180, PlaceholderText = "Ask for a query in plain words, e.g. \"customers with more than 3 orders last month\". Enter sends, Shift+Enter adds a line." };

    public AssistantView()
    {
        Background = Ui.Res("Bg0");
        _scroll = new ScrollViewer { Content = _list };
        _input.Bind(TextBox.TextProperty, new Avalonia.Data.Binding(nameof(AssistantViewModel.Input)) { Mode = Avalonia.Data.BindingMode.TwoWay });
        _input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; _ = _vm?.RunAsync(AssistantTask.Ask); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        PolishAutomation(_input, "Question for the assistant");

        var actions = Ui.Toolbar(
            Ui.Primary("Ask", () => _ = _vm?.RunAsync(AssistantTask.Ask), MaterialIconKind.Send),
            Ui.Sep(),
            Ui.Tool(MaterialIconKind.TextBoxSearchOutline, "Explain query", () => _ = _vm?.RunAsync(AssistantTask.Explain), "Explain the query at the cursor in the query tab"),
            Ui.Tool(MaterialIconKind.WrenchOutline, "Fix last error", () => _ = _vm?.RunAsync(AssistantTask.Fix), "Explain and fix the last error in the query tab"),
            Ui.Tool(MaterialIconKind.Speedometer, "Optimize", () => _ = _vm?.RunAsync(AssistantTask.Optimize), "Suggest a faster query and indexes"),
            Ui.Sep(),
            Ui.Tool(MaterialIconKind.Stop, "Stop", () => _vm?.Stop()),
            Ui.Tool(MaterialIconKind.DeleteSweepOutline, "Clear", () => _vm?.Exchanges.Clear()));
        var bottom = new StackPanel { Children = { actions, new Border { Padding = new Thickness(12, 4, 12, 12), Child = _input } } };
        var root = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(new Border { BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom }.Also(b => DockPanel.SetDock(b, Dock.Bottom)));
        root.Children.Add(_scroll);
        Content = root;
    }

    private static void PolishAutomation(Control c, string name) => AutomationPropertiesHelper.Name(c, name);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.Exchanges.CollectionChanged -= OnExchanges;
        _vm = DataContext as AssistantViewModel;
        if (_vm == null) return;
        _input.DataContext = _vm;
        _vm.Exchanges.CollectionChanged += OnExchanges;
        Rebuild();
    }

    private void OnExchanges(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        _list.Children.Clear();
        if (_vm!.Exchanges.Count == 0)
        {
            var configured = AssistantViewModel.IsConfigured;
            _list.Children.Add(new StackPanel
            {
                Spacing = 8, Margin = new Thickness(0, 30), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 560,
                Children =
                {
                    new MaterialIcon { Kind = MaterialIconKind.Creation, Width = 40, Height = 40, Foreground = Ui.Res("Accent") },
                    new TextBlock { Text = "Ask about your database", Classes = { "h2" }, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock
                    {
                        Classes = { "dim" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
                        Text = configured
                            ? "Describe the data you want and get a query that uses your tables. Explain, fix or speed up the query in the current tab. Nothing runs until you choose to run it."
                            : "The assistant is off. Turn it on and add your Claude API key in Settings › AI assistant.",
                    },
                },
            });
            return;
        }
        foreach (var ex in _vm.Exchanges) _list.Children.Add(Card(ex));
        Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);
    }

    private Control Card(AssistantExchange ex)
    {
        var body = new StackPanel { Spacing = 8 };
        var q = new Border
        {
            Background = Ui.Res("AccentSoft"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8), HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 720,
            Child = new SelectableTextBlock { Text = ex.Question, TextWrapping = TextWrapping.Wrap },
        };
        var answer = new StackPanel { Spacing = 8 };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        void Render()
        {
            answer.Children.Clear();
            var text = ex.Answer;
            if (text.Length == 0 && ex.IsStreaming) answer.Children.Add(new TextBlock { Text = "Thinking…", Classes = { "faint" } });
            var parts = text.Split("```");
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (i % 2 == 0)
                {
                    if (part.Trim().Length > 0) answer.Children.Add(new SelectableTextBlock { Text = part.Trim(), TextWrapping = TextWrapping.Wrap, LineHeight = 20 });
                }
                else
                {
                    var nl = part.IndexOf('\n');
                    var code = (nl >= 0 ? part[(nl + 1)..] : part).TrimEnd();
                    answer.Children.Add(new Border
                    {
                        Background = Ui.Res("Bg1"), BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8),
                        Child = new SelectableTextBlock { Text = code, FontFamily = new FontFamily(AppServices.Settings.EditorFontFamily), FontSize = 12.5, TextWrapping = TextWrapping.Wrap },
                    });
                }
            }
            if (ex.Error != null) answer.Children.Add(new TextBlock { Text = ex.Error, Classes = { "error" }, TextWrapping = TextWrapping.Wrap });
            tools.IsVisible = !ex.IsStreaming && ex.Sql != null;
        }
        tools.Children.Add(Ui.Tool(MaterialIconKind.Play, "Run", () => _vm?.UseSql(ex, replace: false, run: true), "Insert into the query tab and run it"));
        tools.Children.Add(Ui.Tool(MaterialIconKind.TextBoxPlusOutline, "Insert", () => _vm?.UseSql(ex, replace: false, run: false), "Insert at the cursor in the query tab"));
        tools.Children.Add(Ui.Tool(MaterialIconKind.FileReplaceOutline, "Replace", () => _vm?.UseSql(ex, replace: true, run: false), "Replace the query tab's text"));
        tools.Children.Add(Ui.Tool(MaterialIconKind.ContentCopy, "Copy", () => { if (ex.Sql != null) _ = Dialogs.CopyTextAsync(ex.Sql); }));
        ex.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AssistantExchange.Answer) or nameof(AssistantExchange.IsStreaming) or nameof(AssistantExchange.Error)) { Render(); if (ex.IsStreaming) _scroll.ScrollToEnd(); } };
        Render();
        body.Children.Add(q);
        body.Children.Add(new Border { Classes = { "card" }, Padding = new Thickness(14, 10), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Child = new StackPanel { Spacing = 8, Children = { answer, tools } } });
        return body;
    }
}
