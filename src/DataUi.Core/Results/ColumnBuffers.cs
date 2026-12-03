using System.Data.Common;

namespace DataUi.Core.Results;

/// <summary>
/// Reads a non-null value the platform's own way where the provider's value is unusable, such as a
/// MySQL zero date; returns false to take the provider's value.
/// </summary>
public delegate bool PlatformValueReader(DbDataReader reader, int ordinal, out object? value);

/// <summary>
/// Storage for one result column. Values live in fixed-size chunks so growth never copies existing
/// data and no single allocation reaches the large object heap. One writer appends; readers may
/// read rows below the result's published count concurrently (see <see cref="ResultSet"/>).
/// </summary>
internal abstract class ColumnBuffer
{
    /// <summary>
    /// When set, each value's actual type is checked before the typed read, because the provider
    /// would otherwise convert silently (SQLite turns the text 'two' in an INTEGER column into 0).
    /// </summary>
    protected bool VerifyValueTypes { get; private set; }

    protected PlatformValueReader? ReadPlatformValue { get; private set; }

    protected const int ChunkShift = 12;
    protected const int ChunkSize = 1 << ChunkShift;
    protected const int ChunkMask = ChunkSize - 1;

    /// <summary>Reads the current reader row's value at <paramref name="ordinal"/> into <paramref name="row"/>.</summary>
    /// <exception cref="InvalidCastException">The value does not fit this buffer's type; the caller promotes the column.</exception>
    public abstract void Append(DbDataReader reader, int ordinal, int row);

    /// <summary>Stores an already materialised value; returns false if it does not fit this buffer's type.</summary>
    public abstract bool TryAppend(object? value, int row);

    public abstract object? GetValue(int row);

    /// <summary>Picks the cheapest buffer for a column's reported CLR type.</summary>
    public static ColumnBuffer For(Type clrType, bool verifyValueTypes, PlatformValueReader? readPlatformValue = null)
    {
        var buffer = For(clrType);
        buffer.VerifyValueTypes = verifyValueTypes;
        buffer.ReadPlatformValue = readPlatformValue;
        return buffer;
    }

    protected static void EnsureType(DbDataReader reader, int ordinal, Type expected)
    {
        if (reader.GetFieldType(ordinal) != expected)
        {
            throw new InvalidCastException();
        }
    }

    private static ColumnBuffer For(Type clrType) => clrType switch
    {
        _ when clrType == typeof(string) => new StringColumnBuffer(),
        _ when clrType == typeof(int) => new ValueColumnBuffer<int>(),
        _ when clrType == typeof(long) => new ValueColumnBuffer<long>(),
        _ when clrType == typeof(short) => new ValueColumnBuffer<short>(),
        _ when clrType == typeof(byte) => new ValueColumnBuffer<byte>(),
        _ when clrType == typeof(bool) => new ValueColumnBuffer<bool>(),
        _ when clrType == typeof(decimal) => new ValueColumnBuffer<decimal>(),
        _ when clrType == typeof(double) => new ValueColumnBuffer<double>(),
        _ when clrType == typeof(float) => new ValueColumnBuffer<float>(),
        _ when clrType == typeof(DateTime) => new ValueColumnBuffer<DateTime>(),
        _ when clrType == typeof(DateTimeOffset) => new ValueColumnBuffer<DateTimeOffset>(),
        _ when clrType == typeof(DateOnly) => new ValueColumnBuffer<DateOnly>(),
        _ when clrType == typeof(TimeOnly) => new ValueColumnBuffer<TimeOnly>(),
        _ when clrType == typeof(TimeSpan) => new ValueColumnBuffer<TimeSpan>(),
        _ when clrType == typeof(Guid) => new ValueColumnBuffer<Guid>(),
        _ when clrType == typeof(sbyte) => new ValueColumnBuffer<sbyte>(),
        _ when clrType == typeof(ushort) => new ValueColumnBuffer<ushort>(),
        _ when clrType == typeof(uint) => new ValueColumnBuffer<uint>(),
        _ when clrType == typeof(ulong) => new ValueColumnBuffer<ulong>(),
        _ when clrType == typeof(char) => new ValueColumnBuffer<char>(),
        _ => new ObjectColumnBuffer(),
    };

    /// <summary>Copies rows below <paramref name="rowCount"/> into a buffer that holds any value.</summary>
    public ObjectColumnBuffer ToObjectBuffer(int rowCount)
    {
        var promoted = new ObjectColumnBuffer { ReadPlatformValue = ReadPlatformValue };
        for (var row = 0; row < rowCount; row++)
        {
            promoted.TryAppend(GetValue(row), row);
        }

        return promoted;
    }

    /// <summary>A chunked array whose chunk table is republished on growth, so readers never see a torn table.</summary>
    protected struct Chunks<T>
    {
        private T[]?[] table;

        public T[] ChunkFor(int row, int chunkLength = ChunkSize)
        {
            var index = row >> ChunkShift;
            var current = table ?? [];
            if (index >= current.Length)
            {
                var grown = new T[]?[Math.Max(4, current.Length * 2)];
                Array.Copy(current, grown, current.Length);
                Volatile.Write(ref table, grown);
                current = grown;
            }

            return current[index] ??= new T[chunkLength];
        }

        public T Read(int row) => Volatile.Read(ref table)![row >> ChunkShift]![row & ChunkMask];

        /// <summary>The chunk holding <paramref name="row"/>, or null if none was allocated. Safe for readers.</summary>
        public T[]? Peek(int row)
        {
            var current = Volatile.Read(ref table);
            var index = row >> ChunkShift;
            return current is not null && index < current.Length ? current[index] : null;
        }
    }
}

/// <summary>Unboxed storage for a value-type column, with a bitmap for nulls.</summary>
internal sealed class ValueColumnBuffer<T> : ColumnBuffer
    where T : struct
{
    private Chunks<T> values;
    private const int NullWordsPerChunk = ChunkSize / 64;

    private Chunks<ulong> nulls;

    public override void Append(DbDataReader reader, int ordinal, int row)
    {
        if (reader.IsDBNull(ordinal))
        {
            SetNull(row);
            return;
        }

        if (VerifyValueTypes)
        {
            EnsureType(reader, ordinal, typeof(T));
        }

        // GetFieldValue<T> is the providers' unboxed path for the common types.
        values.ChunkFor(row)[row & ChunkMask] = reader.GetFieldValue<T>(ordinal);
    }

    public override bool TryAppend(object? value, int row)
    {
        switch (value)
        {
            case null or DBNull:
                SetNull(row);
                return true;
            case T typed:
                values.ChunkFor(row)[row & ChunkMask] = typed;
                return true;
            default:
                return false;
        }
    }

    public override object? GetValue(int row)
    {
        var local = row & ChunkMask;
        return nulls.Peek(row) is { } bits && (bits[local >> 6] & (1UL << local)) != 0 ? null : values.Read(row);
    }

    private void SetNull(int row)
    {
        var local = row & ChunkMask;
        nulls.ChunkFor(row, NullWordsPerChunk)[local >> 6] |= 1UL << local;
        values.ChunkFor(row);
    }
}

/// <summary>
/// String column. Short strings are deduplicated while the column has few distinct values, so
/// repetitive columns (status, host, code) hold one copy of each value; unique columns stop
/// paying for the lookup once the pool fills.
/// </summary>
internal sealed class StringColumnBuffer : ColumnBuffer
{
    private const int MaxPooledLength = 64;
    private const int MaxPoolSize = 8_192;

    private readonly HashSet<string> pool = new(StringComparer.Ordinal);
    private Chunks<string?> values;

    public override void Append(DbDataReader reader, int ordinal, int row)
    {
        if (reader.IsDBNull(ordinal))
        {
            values.ChunkFor(row)[row & ChunkMask] = null;
            return;
        }

        if (VerifyValueTypes)
        {
            EnsureType(reader, ordinal, typeof(string));
        }

        values.ChunkFor(row)[row & ChunkMask] = Pool(reader.GetString(ordinal));
    }

    public override bool TryAppend(object? value, int row)
    {
        switch (value)
        {
            case null or DBNull:
                values.ChunkFor(row)[row & ChunkMask] = null;
                return true;
            case string text:
                values.ChunkFor(row)[row & ChunkMask] = Pool(text);
                return true;
            default:
                return false;
        }
    }

    public override object? GetValue(int row) => values.Read(row);

    private string Pool(string value)
    {
        if (value.Length > MaxPooledLength)
        {
            return value;
        }

        if (pool.TryGetValue(value, out var existing))
        {
            return existing;
        }

        if (pool.Count < MaxPoolSize)
        {
            pool.Add(value);
        }

        return value;
    }
}

/// <summary>Fallback for types without a typed buffer, and for columns whose values did not match their declared type.</summary>
internal sealed class ObjectColumnBuffer : ColumnBuffer
{
    private Chunks<object?> values;

    public override void Append(DbDataReader reader, int ordinal, int row)
    {
        object? value;
        try
        {
            if (reader.IsDBNull(ordinal))
            {
                value = null;
            }
            else if (ReadPlatformValue is null || !ReadPlatformValue(reader, ordinal, out value))
            {
                value = reader.GetValue(ordinal);
            }
        }
        catch (Exception exception) when (exception is InvalidCastException or NotSupportedException or FileNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            // Some provider types (e.g. SQL Server spatial UDTs) need assemblies we do not ship.
            value = $"<unreadable {reader.GetDataTypeName(ordinal)}>";
        }

        values.ChunkFor(row)[row & ChunkMask] = value;
    }

    public override bool TryAppend(object? value, int row)
    {
        values.ChunkFor(row)[row & ChunkMask] = value is DBNull ? null : value;
        return true;
    }

    public override object? GetValue(int row) => values.Read(row);
}
