using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using DataUi.Core.Results;

namespace DataUi.App.ViewModels;

/// <summary>A grid item: one row of a columnar <see cref="ResultSet"/>, read on demand.</summary>
public sealed class ResultRow(ResultSet result, int index)
{
    public int Index { get; } = index;

    public object? this[int column] => result.GetValue(Index, column);
}

/// <summary>
/// The grid's view of a streaming result. UI thread only. <see cref="Refresh"/> exposes rows the
/// reader has published since the last call with one change notification. Row handles are created
/// lazily and cached so the grid sees a stable object per row.
/// </summary>
public sealed class ResultRowCollection(ResultSet result) : IList, IReadOnlyList<ResultRow>, INotifyCollectionChanged, INotifyPropertyChanged
{
    private const int ChunkShift = 12;
    private const int ChunkMask = (1 << ChunkShift) - 1;

    private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerChanged = new("Item[]");

    private ResultRow?[]?[] rows = [];
    private int count;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Count => count;

    public bool IsReadOnly => true;

    public bool IsFixedSize => false;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public ResultRow this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)count, nameof(index));
            var chunkIndex = index >> ChunkShift;
            if (chunkIndex >= rows.Length)
            {
                Array.Resize(ref rows, Math.Max(4, Math.Max(rows.Length * 2, chunkIndex + 1)));
            }

            var chunk = rows[chunkIndex] ??= new ResultRow?[1 << ChunkShift];
            return chunk[index & ChunkMask] ??= new ResultRow(result, index);
        }
    }

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException();
    }

    /// <summary>Exposes newly published rows; returns how many were added.</summary>
    public int Refresh()
    {
        var available = result.RowCount;
        var added = available - count;
        if (added <= 0)
        {
            return 0;
        }

        var startIndex = count;
        count = available;
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, new RowRange(this, startIndex, added), startIndex));
        PropertyChanged?.Invoke(this, CountChanged);
        PropertyChanged?.Invoke(this, IndexerChanged);
        return added;
    }

    public IEnumerator<ResultRow> GetEnumerator()
    {
        for (var index = 0; index < count; index++)
        {
            yield return this[index];
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public int IndexOf(object? value) =>
        value is ResultRow row && row.Index < count && ReferenceEquals(this[row.Index], row) ? row.Index : -1;

    public void CopyTo(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        for (var row = 0; row < count; row++)
        {
            array.SetValue(this[row], index + row);
        }
    }

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();

    /// <summary>The added rows for a change notification, materialised only if a listener reads them.</summary>
    private sealed class RowRange(ResultRowCollection owner, int start, int length) : IList
    {
        public int Count => length;

        public bool IsReadOnly => true;

        public bool IsFixedSize => true;

        public bool IsSynchronized => false;

        public object SyncRoot => this;

        public object? this[int index]
        {
            get => owner[start + index];
            set => throw new NotSupportedException();
        }

        public IEnumerator GetEnumerator()
        {
            for (var index = 0; index < length; index++)
            {
                yield return owner[start + index];
            }
        }

        public bool Contains(object? value) => IndexOf(value) >= 0;

        public int IndexOf(object? value) =>
            value is ResultRow row && row.Index >= start && row.Index < start + length ? row.Index - start : -1;

        public void CopyTo(Array array, int index)
        {
            ArgumentNullException.ThrowIfNull(array);
            for (var row = 0; row < length; row++)
            {
                array.SetValue(owner[start + row], index + row);
            }
        }

        public int Add(object? value) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public void Insert(int index, object? value) => throw new NotSupportedException();

        public void Remove(object? value) => throw new NotSupportedException();

        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}
