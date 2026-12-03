using System.Data.Common;

namespace DataUi.Core.Results;

/// <summary>
/// One tabular result produced by a statement, filled while the statement runs.
/// </summary>
/// <remarks>
/// Storage is columnar: each column keeps its values unboxed in a typed buffer (strings
/// deduplicated), so a row costs roughly the sum of its value sizes rather than an array of boxed
/// objects. One writer thread appends rows and calls <see cref="Publish"/>; any thread may read
/// rows below <see cref="RowCount"/> at the same time, which is how results stream to the grid.
/// </remarks>
public sealed class ResultSet
{
    private readonly ColumnBuffer[] buffers;
    private int writtenCount;
    private volatile int publishedCount;
    private volatile bool isComplete;
    private volatile bool hasMoreRows;

    /// <param name="verifyValueTypes">
    /// Check each value's actual type before storing it typed; needed where a column's values may
    /// differ in type row by row (<see cref="Platforms.IDatabasePlatform.ValueTypesVaryByRow"/>).
    /// </param>
    /// <param name="readPlatformValue">The platform's reader for values whose provider form is unusable.</param>
    public ResultSet(int index, IReadOnlyList<ResultColumn> columns, bool verifyValueTypes = false, PlatformValueReader? readPlatformValue = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        Index = index;
        Columns = columns;
        buffers = [.. columns.Select(column => ColumnBuffer.For(column.ClrType, verifyValueTypes, readPlatformValue))];
    }

    /// <summary>Zero-based position of this result within its execution.</summary>
    public int Index { get; }

    public IReadOnlyList<ResultColumn> Columns { get; }

    /// <summary>Rows readers may see: those appended before the last <see cref="Publish"/>.</summary>
    public int RowCount => publishedCount;

    /// <summary>Rows appended so far, published or not. Writer thread only.</summary>
    public int WrittenCount => writtenCount;

    /// <summary>True when the row limit stopped the fetch and the server had more rows.</summary>
    public bool HasMoreRows => hasMoreRows;

    /// <summary>True once no more rows will be added.</summary>
    public bool IsComplete => isComplete;

    public object? GetValue(int row, int column)
    {
        if ((uint)row >= (uint)publishedCount)
        {
            throw new ArgumentOutOfRangeException(nameof(row), row, $"Only {publishedCount} rows are available.");
        }

        return Volatile.Read(ref buffers[column]).GetValue(row);
    }

    /// <summary>A copy of one row's values, for tests, clipboard and export.</summary>
    public object?[] GetRow(int row)
    {
        var values = new object?[buffers.Length];
        for (var column = 0; column < values.Length; column++)
        {
            values[column] = GetValue(row, column);
        }

        return values;
    }

    /// <summary>Appends the reader's current row. Writer thread only; call <see cref="Publish"/> to expose it.</summary>
    public void AppendRow(DbDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = writtenCount;
        for (var column = 0; column < buffers.Length; column++)
        {
            try
            {
                buffers[column].Append(reader, column, row);
            }
            catch (Exception exception) when (exception is not (DbException or OperationCanceledException or OutOfMemoryException))
            {
                // The value does not match the column's declared type (SQLite allows any value in
                // any column; MySQL zero dates). Providers signal this with their own exception types
                // (MySqlConversionException), so anything but a database or fatal error qualifies.
                // Keep the column as boxed values from here on.
                Promote(column, row).Append(reader, column, row);
            }
        }

        writtenCount = row + 1;
    }

    /// <summary>Appends a row of already materialised values. Writer thread only.</summary>
    public void AppendRow(params object?[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length != buffers.Length)
        {
            throw new ArgumentException($"Row has {values.Length} values but the result has {buffers.Length} columns.", nameof(values));
        }

        var row = writtenCount;
        for (var column = 0; column < buffers.Length; column++)
        {
            if (!buffers[column].TryAppend(values[column], row))
            {
                Promote(column, row).TryAppend(values[column], row);
            }
        }

        writtenCount = row + 1;
    }

    /// <summary>Makes every appended row visible to readers.</summary>
    public void Publish() => publishedCount = writtenCount;

    public void MarkHasMoreRows() => hasMoreRows = true;

    public void MarkComplete()
    {
        Publish();
        isComplete = true;
    }

    private ObjectColumnBuffer Promote(int column, int rowCount)
    {
        var promoted = buffers[column].ToObjectBuffer(rowCount);
        Volatile.Write(ref buffers[column], promoted);
        return promoted;
    }
}
