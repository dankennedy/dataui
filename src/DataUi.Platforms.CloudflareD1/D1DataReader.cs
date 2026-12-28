using System.Collections;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;

namespace DataUi.Platforms.CloudflareD1;

/// <summary>
/// Reads the results of a <c>/raw</c> response, one per statement. D1 sends a whole response at once,
/// so rows come from the parsed document and are turned into values one row at a time.
/// </summary>
internal sealed class D1DataReader : DbDataReader
{
    private readonly JsonDocument response;
    private readonly JsonElement[] results;
    private int resultIndex;
    private string[] names = [];
    private Type[] types = [];
    private JsonElement.ArrayEnumerator rows;
    private object[] current = [];
    private bool hasRows;
    private bool onRow;
    private bool closed;

    internal D1DataReader(JsonDocument response)
    {
        this.response = response;
        results = [.. response.RootElement.GetProperty("result").EnumerateArray()];
        RecordsAffected = CountChanges(results);
        LoadResult();
    }

    public override int Depth => 0;

    public override int FieldCount => names.Length;

    public override bool HasRows => hasRows;

    public override bool IsClosed => closed;

    /// <summary>Rows changed by every statement, or -1 when all of them only read.</summary>
    public override int RecordsAffected { get; }

    public override object this[int ordinal] => GetValue(ordinal);

    public override object this[string name] => GetValue(GetOrdinal(name));

    public override bool Read()
    {
        onRow = rows.MoveNext();
        if (!onRow)
        {
            return false;
        }

        var ordinal = 0;
        foreach (var cell in rows.Current.EnumerateArray())
        {
            current[ordinal] = ToValue(cell, types[ordinal]);
            ordinal++;
        }

        return true;
    }

    public override Task<bool> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read());
    }

    public override bool NextResult()
    {
        if (resultIndex + 1 >= results.Length)
        {
            return false;
        }

        resultIndex++;
        LoadResult();
        return true;
    }

    public override string GetName(int ordinal) => names[ordinal];

    public override int GetOrdinal(string name)
    {
        var ordinal = Array.IndexOf(names, name);
        return ordinal >= 0 ? ordinal : throw new ArgumentOutOfRangeException(nameof(name), name, "There is no such column.");
    }

    /// <summary>The current row's own type while on a row, since SQLite values vary by row; else the column's.</summary>
    public override Type GetFieldType(int ordinal) =>
        onRow && current[ordinal] is not DBNull ? current[ordinal].GetType() : types[ordinal];

    public override string GetDataTypeName(int ordinal) => types[ordinal] switch
    {
        var type when type == typeof(long) => "INTEGER",
        var type when type == typeof(double) => "REAL",
        var type when type == typeof(byte[]) => "BLOB",
        _ => "TEXT",
    };

    public override object GetValue(int ordinal) =>
        onRow ? current[ordinal] : throw new InvalidOperationException("The reader is not on a row.");

    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var count = Math.Min(values.Length, FieldCount);
        Array.Copy(current, values, count);
        return count;
    }

    public override bool IsDBNull(int ordinal) => GetValue(ordinal) is DBNull;

    public override bool GetBoolean(int ordinal) => Convert.ToBoolean(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override byte GetByte(int ordinal) => Convert.ToByte(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override short GetInt16(int ordinal) => Convert.ToInt16(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override long GetInt64(int ordinal) => Convert.ToInt64(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override float GetFloat(int ordinal) => Convert.ToSingle(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override double GetDouble(int ordinal) => Convert.ToDouble(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override DateTime GetDateTime(int ordinal) => Convert.ToDateTime(GetValue(ordinal), CultureInfo.InvariantCulture);

    public override Guid GetGuid(int ordinal) => Guid.Parse(GetString(ordinal));

    public override char GetChar(int ordinal) => GetString(ordinal)[0];

    public override string GetString(int ordinal) => (string)GetValue(ordinal);

    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
        Copy((byte[])GetValue(ordinal), dataOffset, buffer, bufferOffset, length);

    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
        Copy(GetString(ordinal).ToCharArray(), dataOffset, buffer, bufferOffset, length);

    public override IEnumerator GetEnumerator() => new DbEnumerator(this);

    public override void Close()
    {
        closed = true;
        onRow = false;
        response.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !closed)
        {
            Close();
        }

        base.Dispose(disposing);
    }

    private static long Copy<T>(T[] source, long sourceOffset, T[]? buffer, int bufferOffset, int length)
    {
        if (buffer is null)
        {
            return source.Length;
        }

        var count = (int)Math.Max(0, Math.Min(length, source.Length - sourceOffset));
        Array.Copy(source, sourceOffset, buffer, bufferOffset, count);
        return count;
    }

    private static int CountChanges(JsonElement[] results)
    {
        long changes = 0;
        var wrote = false;
        foreach (var result in results)
        {
            var changed = result.TryGetProperty("meta", out var meta) && meta.TryGetProperty("changes", out var count) && count.TryGetInt64(out var value) ? value : 0;
            wrote |= changed > 0 || Columns(result).Length == 0;
            changes += changed;
        }

        return wrote ? (int)Math.Min(changes, int.MaxValue) : -1;
    }

    private static string[] Columns(JsonElement result) =>
        result.TryGetProperty("results", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("columns", out var columns)
            ? [.. columns.EnumerateArray().Select(column => column.GetString() ?? string.Empty)]
            : [];

    private void LoadResult()
    {
        onRow = false;
        names = resultIndex < results.Length ? Columns(results[resultIndex]) : [];
        current = new object[names.Length];
        types = new Type[names.Length];
        rows = default;
        hasRows = false;
        if (names.Length > 0)
        {
            var data = results[resultIndex].GetProperty("results").GetProperty("rows");
            rows = data.EnumerateArray();
            hasRows = data.GetArrayLength() > 0;
            InferTypes(data);
        }
    }

    // D1 names no column types, and writes the REAL 2.0 as 2. A column is its first value's type,
    // except that one fractional number makes every number in it REAL.
    private void InferTypes(JsonElement data)
    {
        var inferred = new Type?[names.Length];
        foreach (var row in data.EnumerateArray())
        {
            var ordinal = 0;
            foreach (var cell in row.EnumerateArray())
            {
                ref var type = ref inferred[ordinal++];
                if (type is null || type == typeof(long))
                {
                    var cellType = TypeOf(cell);
                    type = type is null || cellType == typeof(double) ? cellType ?? type : type;
                }
            }
        }

        for (var ordinal = 0; ordinal < inferred.Length; ordinal++)
        {
            types[ordinal] = inferred[ordinal] ?? typeof(string);
        }
    }

    private static Type? TypeOf(JsonElement cell) => cell.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.Number => cell.TryGetInt64(out _) ? typeof(long) : typeof(double),
        JsonValueKind.Array => typeof(byte[]),
        _ => typeof(string),
    };

    private static object ToValue(JsonElement cell, Type columnType) => cell.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => DBNull.Value,
        JsonValueKind.Number => columnType != typeof(double) && cell.TryGetInt64(out var integer) ? integer : cell.GetDouble(),
        JsonValueKind.String => cell.GetString()!,
        JsonValueKind.Array => ToBytes(cell),
        _ => cell.GetRawText(),
    };

    // A BLOB comes as an array of byte values.
    private static byte[] ToBytes(JsonElement cell)
    {
        var bytes = new byte[cell.GetArrayLength()];
        var index = 0;
        foreach (var value in cell.EnumerateArray())
        {
            bytes[index++] = value.GetByte();
        }

        return bytes;
    }
}
