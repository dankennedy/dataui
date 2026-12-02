namespace DataUi.Core.Results;

/// <summary>
/// One tabular result produced by a statement, filled while the statement runs. The reader thread
/// appends rows in batches; the UI copies newly arrived rows with <see cref="CopyRowsFrom"/>, so
/// results stream to the grid at any size.
/// </summary>
/// <remarks>
/// Rows are stored as <c>object?[]</c> (one array per row, <see cref="DBNull"/> normalised to
/// <see langword="null"/>). Plan 001 tracks moving to typed columnar buffers if profiling shows
/// boxing or per-row allocation dominates.
/// </remarks>
public sealed class ResultSet
{
    private readonly List<object?[]> rows = [];
    private readonly Lock gate = new();
    private volatile bool isComplete;
    private volatile bool hasMoreRows;

    public ResultSet(int index, IReadOnlyList<ResultColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        Index = index;
        Columns = columns;
    }

    /// <summary>Zero-based position of this result within its execution.</summary>
    public int Index { get; }

    public IReadOnlyList<ResultColumn> Columns { get; }

    public int RowCount
    {
        get
        {
            lock (gate)
            {
                return rows.Count;
            }
        }
    }

    /// <summary>A snapshot of the rows fetched so far.</summary>
    public IReadOnlyList<object?[]> Rows
    {
        get
        {
            lock (gate)
            {
                return [.. rows];
            }
        }
    }

    /// <summary>True when the row limit stopped the fetch and the server had more rows.</summary>
    public bool HasMoreRows => hasMoreRows;

    /// <summary>True once no more rows will be added.</summary>
    public bool IsComplete => isComplete;

    public void AddRow(object?[] values)
    {
        ValidateWidth(values);
        lock (gate)
        {
            rows.Add(values);
        }
    }

    public void AddRows(IReadOnlyList<object?[]> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        foreach (var values in batch)
        {
            ValidateWidth(values);
        }

        lock (gate)
        {
            rows.AddRange(batch);
        }
    }

    /// <summary>Appends rows from <paramref name="start"/> onwards to <paramref name="target"/>; returns how many.</summary>
    public int CopyRowsFrom(int start, ICollection<object?[]> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (gate)
        {
            for (var index = start; index < rows.Count; index++)
            {
                target.Add(rows[index]);
            }

            return Math.Max(0, rows.Count - start);
        }
    }

    public void MarkHasMoreRows() => hasMoreRows = true;

    public void MarkComplete() => isComplete = true;

    private void ValidateWidth(object?[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != Columns.Count)
        {
            throw new ArgumentException(
                $"Row has {values.Length} values but the result has {Columns.Count} columns.", nameof(values));
        }
    }
}
