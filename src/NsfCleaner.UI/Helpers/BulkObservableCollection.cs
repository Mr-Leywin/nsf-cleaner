using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace NsfCleaner.UI.Helpers;

/// <summary>
/// An <see cref="ObservableCollection{T}"/> that can replace or insert many items with a single
/// notification, so a list of thousands of rows is rebuilt in one layout pass.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>Replaces the contents and raises one <see cref="NotifyCollectionChangedAction.Reset"/>.</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        RaiseReset();
    }

    /// <summary>Inserts items at <paramref name="index"/>; small batches notify item by item (keeps the scroll position).</summary>
    public void InsertRange(int index, IReadOnlyList<T> items)
    {
        if (items.Count <= 64)
        {
            for (var i = 0; i < items.Count; i++)
            {
                Insert(index + i, items[i]);
            }

            return;
        }

        CheckReentrancy();
        for (var i = 0; i < items.Count; i++)
        {
            Items.Insert(index + i, items[i]);
        }

        RaiseReset();
    }

    /// <summary>Removes <paramref name="count"/> items starting at <paramref name="index"/>.</summary>
    public void RemoveRange(int index, int count)
    {
        if (count <= 64)
        {
            for (var i = 0; i < count; i++)
            {
                RemoveAt(index);
            }

            return;
        }

        CheckReentrancy();
        for (var i = 0; i < count; i++)
        {
            Items.RemoveAt(index);
        }

        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
