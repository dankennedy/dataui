namespace DataUi.Core.Results;

/// <summary>One tabular result produced by a statement.</summary>
/// <remarks>
/// Rows are stored as <c>object?[]</c> (one array per row, <see cref="DBNull"/> normalised to
/// <see langword="null"/>). Plan 001 tracks moving to typed columnar buffers if profiling shows
/// boxing or per-row allocation dominates.
/// </remarks>
public sealed class ResultSet
{
    private readonly List<object?[]> rows = [];

    public ResultSet(int index, IReadOnlyList<ResultColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        Index = index;
        Columns = columns;
    }

    /// <summary>Zero-based position of this result within its execution.</summary>
    public int Index { get; }

    public IReadOnlyList<ResultColumn> Columns { get; }

    public IReadOnlyList<object?[]> Rows => rows;

    public int RowCount => rows.Count;

    /// <summary>True when the row limit stopped the fetch and the server had more rows.</summary>
    public bool HasMoreRows { get; private set; }

    public void AddRow(object?[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != Columns.Count)
        {
            throw new ArgumentException(
                $"Row has {values.Length} values but the result has {Columns.Count} columns.", nameof(values));
        }

        rows.Add(values);
    }

    public void MarkHasMoreRows() => HasMoreRows = true;
}
