using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.Core.Storage;
using Material.Icons;

namespace DbMaster.App.ViewModels;

public sealed partial class HistoryItemVm(HistoryEntry e) : ObservableObject
{
    public HistoryEntry Entry { get; } = e;
    public string When => e.Time.Date == DateTime.Today ? e.Time.ToString("HH:mm:ss") : e.Time.ToString("yyyy-MM-dd HH:mm");
    public string Sql => e.Sql.Length > 400 ? e.Sql[..400] + "…" : e.Sql;
    public string OneLine => System.Text.RegularExpressions.Regex.Replace(Sql, @"\s+", " ");
    public string Meta => $"{e.ConnectionName} · {e.Database} · {e.DurationMs:0} ms · {e.Rows:N0} rows";
    public bool Failed => !e.Success;
    [ObservableProperty] private bool _favorite = e.Favorite;
}

public sealed partial class HistoryDocumentViewModel : DocumentViewModel
{
    private List<HistoryEntry> _all = new();
    public ObservableCollection<HistoryItemVm> Items { get; } = new();
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _favoritesOnly;
    [ObservableProperty] private bool _currentConnectionOnly;
    [ObservableProperty] private HistoryItemVm? _selected;

    public HistoryDocumentViewModel()
    {
        Title = "Query history";
        Icon = MaterialIconKind.History;
    }

    [RelayCommand]
    public void Reload()
    {
        _all = AppServices.History.All().Reverse().ToList();
        Apply();
    }

    partial void OnSearchChanged(string value) => Apply();
    partial void OnFavoritesOnlyChanged(bool value) => Apply();

    private void Apply()
    {
        IEnumerable<HistoryEntry> q = _all;
        if (FavoritesOnly) q = q.Where(e => e.Favorite);
        if (!string.IsNullOrWhiteSpace(Search))
        {
            var terms = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            q = q.Where(e => terms.All(t => e.Sql.Contains(t, StringComparison.OrdinalIgnoreCase) || e.ConnectionName.Contains(t, StringComparison.OrdinalIgnoreCase)));
        }
        Items.Clear();
        foreach (var e in q.Take(2000)) Items.Add(new HistoryItemVm(e));
    }

    [RelayCommand]
    private async Task OpenAsync(HistoryItemVm? item)
    {
        item ??= Selected;
        if (item == null) return;
        var p = AppServices.Connections.Profiles.FirstOrDefault(x => x.Id == item.Entry.ConnectionId);
        if (p == null) { Main.OpenQuery(null, null, item.Entry.Sql); return; }
        Main.OpenQuery(p, item.Entry.Database, item.Entry.Sql);
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task CopyAsync(HistoryItemVm? item)
    {
        item ??= Selected;
        if (item != null) await Dialogs.CopyTextAsync(item.Entry.Sql);
    }

    [RelayCommand]
    private void ToggleFavorite(HistoryItemVm? item)
    {
        item ??= Selected;
        if (item == null) return;
        item.Favorite = !item.Favorite;
        AppServices.History.SetFavorite(item.Entry, item.Favorite);
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (!await Dialogs.ConfirmAsync("Clear history", "Delete all saved query history?", "Clear", danger: true)) return;
        AppServices.History.Clear();
        Reload();
    }
}
