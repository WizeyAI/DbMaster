using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DbMaster.Wpf.ViewModels;

/// <summary>
/// An observable collection that inserts, removes and replaces many items with few change notifications, so a list
/// control updates once instead of once per item (expanding a schema with thousands of tables).
/// WPF's collection views and item container generators reject an Add or Remove notification that carries more
/// than one item ("Range actions are not supported") and are then out of step with the list for good, so a small
/// batch is announced item by item (keeps containers, selection and scroll position) and a large one as a Reset.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>Batches up to this size are announced one item at a time; larger ones as one Reset.</summary>
    public const int ItemwiseLimit = 64;

    public void InsertRange(int index, IReadOnlyList<T> items)
    {
        if (items.Count == 0) return;
        CheckReentrancy();
        if (items.Count <= ItemwiseLimit)
        {
            for (int k = 0; k < items.Count; k++) Insert(index + k, items[k]);
            return;
        }
        for (int k = 0; k < items.Count; k++) Items.Insert(index + k, items[k]);
        RaiseReset();
    }

    public void RemoveRange(int index, int count)
    {
        if (count <= 0) return;
        CheckReentrancy();
        if (count <= ItemwiseLimit)
        {
            for (int k = 0; k < count; k++) RemoveAt(index);
            return;
        }
        if (Items is List<T> list) list.RemoveRange(index, count);
        else for (int k = 0; k < count; k++) Items.RemoveAt(index);
        RaiseReset();
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
