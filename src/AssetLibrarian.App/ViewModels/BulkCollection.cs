using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace AssetLibrarian.App.ViewModels;

/// <summary>
/// An ObservableCollection that can swap or insert many items with one change notice. Adding 20,000 rows one at a
/// time makes the list redo its work 20,000 times, which froze the window on big libraries.
/// </summary>
public sealed class BulkCollection<T> : ObservableCollection<T>
{
    /// <summary>Replaces everything with <paramref name="items"/> (one Reset notice).</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        if (Items is List<T> list) list.AddRange(items);
        else foreach (var i in items) Items.Add(i);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>Inserts several items at <paramref name="index"/> (one Add notice).</summary>
    public void InsertRange(int index, IReadOnlyList<T> items)
    {
        if (items.Count == 0) return;
        CheckReentrancy();
        if (Items is List<T> list) list.InsertRange(index, items);
        else for (int i = 0; i < items.Count; i++) Items.Insert(index + i, items[i]);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, (IList)items.ToList(), index));
    }

    /// <summary>Removes <paramref name="count"/> items from <paramref name="index"/> (one Remove notice).</summary>
    public void RemoveRange(int index, int count)
    {
        if (count <= 0) return;
        CheckReentrancy();
        var removed = new List<T>(count);
        for (int i = 0; i < count; i++) removed.Add(Items[index + i]);
        if (Items is List<T> list) list.RemoveRange(index, count);
        else for (int i = 0; i < count; i++) Items.RemoveAt(index);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, (IList)removed, index));
    }
}
