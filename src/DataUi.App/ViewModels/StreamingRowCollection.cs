using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataUi.App.ViewModels;

/// <summary>
/// The grid's view of a streaming result: append-only, UI-thread-only, and raising one change
/// notification per appended batch rather than per row.
/// </summary>
public sealed class StreamingRowCollection : IList, IReadOnlyList<object?[]>, INotifyCollectionChanged, INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerChanged = new("Item[]");

    private readonly List<object?[]> rows = [];

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Count => rows.Count;

    public bool IsReadOnly => true;

    public bool IsFixedSize => false;

    public bool IsSynchronized => false;

    public object SyncRoot => rows;

    public object?[] this[int index] => rows[index];

    object? IList.this[int index]
    {
        get => rows[index];
        set => throw new NotSupportedException();
    }

    public void AddRange(List<object?[]> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0)
        {
            return;
        }

        var startIndex = rows.Count;
        rows.AddRange(batch);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, batch.ToArray(), startIndex));
        PropertyChanged?.Invoke(this, CountChanged);
        PropertyChanged?.Invoke(this, IndexerChanged);
    }

    public IEnumerator<object?[]> GetEnumerator() => rows.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => rows.GetEnumerator();

    public bool Contains(object? value) => value is object?[] row && rows.Contains(row);

    public int IndexOf(object? value) => value is object?[] row ? rows.IndexOf(row) : -1;

    public void CopyTo(Array array, int index) => ((ICollection)rows).CopyTo(array, index);

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();
}
