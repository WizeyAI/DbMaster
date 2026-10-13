using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DbMaster.Wpf.ViewModels;

/// <summary>
/// An observable collection that inserts, removes and replaces many items with one change notification, so a list
/// control updates once instead of once per item (expanding a schema with thousands of tables).
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public void InsertRange(int index, IReadOnlyList<T> items)
    {
        if (items.Count == 0) return;
        CheckReentrancy();
        for (int k = 0; k < items.Count; k++) Items.Insert(index + k, items[k]);
        RaiseChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, (IList)items.ToList(), index));
    }

    public void RemoveRange(int index, int count)
    {
        if (count <= 0) return;
        CheckReentrancy();
        var removed = new List<T>(count);
        for (int k = 0; k < count; k++) removed.Add(Items[index + k]);
        if (Items is List<T> list) list.RemoveRange(index, count);
        else for (int k = 0; k < count; k++) Items.RemoveAt(index);
        RaiseChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        RaiseChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private void RaiseChanged(NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(e);
    }
}
