using System.Collections;
using System.Data.Common;
using System.Globalization;
using DataUi.Core.Results;

namespace DataUi.Benchmarks;

/// <summary>
/// A seeded, realistic 20-column result held in typed arrays, served through a
/// <see cref="DbDataReader"/> whose typed getters do not box, as SqlClient, Npgsql and
/// MySqlConnector's do. Mix: ints, longs, decimals, dates (some nullable), a bool, a GUID,
/// low-cardinality strings (status, country, name) and unique strings (email, notes).
/// </summary>
public sealed class SyntheticResult
{
    private static readonly string[] Statuses = ["open", "pending", "dispatched", "completed", "cancelled"];

    private readonly Array[] data;
    private readonly bool[][] nulls;

    public SyntheticResult(int rowCount, int seed = 42)
    {
        RowCount = rowCount;
        var random = new Random(seed);
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var countries = Enumerable.Range(0, 20).Select(i => $"Country {i:D2}").ToArray();
        var names = Enumerable.Range(0, 100).Select(i => $"Customer name {i:D3}").ToArray();

        Columns =
        [
            new(0, "order_id", "int", typeof(int)),
            new(1, "customer_id", "int", typeof(int)),
            new(2, "quantity", "int", typeof(int)),
            new(3, "status_code", "int", typeof(int)),
            new(4, "order_ref", "bigint", typeof(long)),
            new(5, "created_ticks", "bigint", typeof(long)),
            new(6, "account", "bigint", typeof(long)),
            new(7, "amount", "decimal(18,2)", typeof(decimal)),
            new(8, "tax", "decimal(18,2)", typeof(decimal)),
            new(9, "created", "datetime2", typeof(DateTime)),
            new(10, "updated", "datetime2", typeof(DateTime)),
            new(11, "shipped", "datetime2", typeof(DateTime)),
            new(12, "is_active", "bit", typeof(bool)),
            new(13, "uuid", "uniqueidentifier", typeof(Guid)),
            new(14, "status", "varchar(20)", typeof(string)),
            new(15, "country", "varchar(40)", typeof(string)),
            new(16, "email", "varchar(100)", typeof(string)),
            new(17, "name", "varchar(100)", typeof(string)),
            new(18, "note", "varchar(200)", typeof(string)),
            new(19, "description", "varchar(400)", typeof(string)),
        ];

        data = new Array[Columns.Length];
        nulls = new bool[Columns.Length][];
        for (var column = 0; column < Columns.Length; column++)
        {
            nulls[column] = new bool[rowCount];
        }

        var ints = Enumerable.Range(0, 4).Select(_ => new int[rowCount]).ToArray();
        var longs = Enumerable.Range(0, 3).Select(_ => new long[rowCount]).ToArray();
        var decimals = Enumerable.Range(0, 2).Select(_ => new decimal[rowCount]).ToArray();
        var dates = Enumerable.Range(0, 3).Select(_ => new DateTime[rowCount]).ToArray();
        var flags = new bool[rowCount];
        var guids = new Guid[rowCount];
        var strings = Enumerable.Range(0, 6).Select(_ => new string[rowCount]).ToArray();
        var guidBytes = new byte[16];

        for (var row = 0; row < rowCount; row++)
        {
            ints[0][row] = row + 1;
            ints[1][row] = random.Next(1, 50_000);
            ints[2][row] = random.Next(1, 20);
            ints[3][row] = random.Next(0, 5);
            longs[0][row] = 9_000_000_000L + row;
            longs[1][row] = start.AddMinutes(row).Ticks;
            longs[2][row] = random.NextInt64(1, 1_000_000);
            decimals[0][row] = random.Next(100, 1_000_000) / 100m;
            decimals[1][row] = random.Next(0, 20_000) / 100m;
            dates[0][row] = start.AddMinutes(row);
            dates[1][row] = start.AddMinutes(row + random.Next(0, 10_000));
            nulls[10][row] = random.NextDouble() < 0.3;
            dates[2][row] = start.AddDays(random.Next(0, 60));
            nulls[11][row] = random.NextDouble() < 0.5;
            flags[row] = random.Next(2) == 0;
            random.NextBytes(guidBytes);
            guids[row] = new Guid(guidBytes);
            strings[0][row] = Statuses[random.Next(Statuses.Length)];
            strings[1][row] = countries[random.Next(countries.Length)];
            strings[2][row] = string.Create(CultureInfo.InvariantCulture, $"user{row}.{random.Next(1000)}@example.test");
            strings[3][row] = names[random.Next(names.Length)];
            strings[4][row] = string.Create(CultureInfo.InvariantCulture, $"Note for order {row}: deliver to rear entrance");
            nulls[18][row] = random.NextDouble() < 0.6;
            strings[5][row] = string.Create(CultureInfo.InvariantCulture, $"Order {row} for customer {ints[1][row]}, {ints[2][row]} items, reference {longs[0][row]}");
        }

        Array[] ordered = [.. ints, .. longs, .. decimals, .. dates, flags, guids, .. strings];
        Array.Copy(ordered, data, ordered.Length);
    }

    public int RowCount { get; }

    public ResultColumn[] Columns { get; }

    public DbDataReader CreateReader() => new Reader(this);

    private sealed class Reader(SyntheticResult source) : DbDataReader
    {
        private int row = -1;

        public override int FieldCount => source.Columns.Length;

        public override int Depth => 0;

        public override bool HasRows => source.RowCount > 0;

        public override bool IsClosed => false;

        public override int RecordsAffected => -1;

        public override object this[int ordinal] => GetValue(ordinal);

        public override object this[string name] => GetValue(GetOrdinal(name));

        public override bool Read() => ++row < source.RowCount;

        public override bool NextResult() => false;

        public override bool IsDBNull(int ordinal) => source.nulls[ordinal][row];

        public override string GetName(int ordinal) => source.Columns[ordinal].Name;

        public override int GetOrdinal(string name) => Array.FindIndex(source.Columns, column => column.Name == name);

        public override string GetDataTypeName(int ordinal) => source.Columns[ordinal].DataTypeName;

        public override Type GetFieldType(int ordinal) => source.Columns[ordinal].ClrType;

        // Strings are copied on every read, as a provider decodes a fresh string from the wire.
        public override T GetFieldValue<T>(int ordinal) =>
            typeof(T) == typeof(string)
                ? (T)(object)new string(((string[])source.data[ordinal])[row])
                : ((T[])source.data[ordinal])[row];

        // Boxes, as providers do for GetValue/GetValues.
        public override object GetValue(int ordinal) => IsDBNull(ordinal)
            ? DBNull.Value
            : source.data[ordinal] is string[] strings ? new string(strings[row]) : source.data[ordinal].GetValue(row)!;

        public override int GetValues(object[] values)
        {
            ArgumentNullException.ThrowIfNull(values);
            var count = Math.Min(values.Length, FieldCount);
            for (var ordinal = 0; ordinal < count; ordinal++)
            {
                values[ordinal] = GetValue(ordinal);
            }

            return count;
        }

        public override bool GetBoolean(int ordinal) => GetFieldValue<bool>(ordinal);

        public override byte GetByte(int ordinal) => GetFieldValue<byte>(ordinal);

        public override char GetChar(int ordinal) => GetFieldValue<char>(ordinal);

        public override DateTime GetDateTime(int ordinal) => GetFieldValue<DateTime>(ordinal);

        public override decimal GetDecimal(int ordinal) => GetFieldValue<decimal>(ordinal);

        public override double GetDouble(int ordinal) => GetFieldValue<double>(ordinal);

        public override float GetFloat(int ordinal) => GetFieldValue<float>(ordinal);

        public override Guid GetGuid(int ordinal) => GetFieldValue<Guid>(ordinal);

        public override short GetInt16(int ordinal) => GetFieldValue<short>(ordinal);

        public override int GetInt32(int ordinal) => GetFieldValue<int>(ordinal);

        public override long GetInt64(int ordinal) => GetFieldValue<long>(ordinal);

        public override string GetString(int ordinal) => GetFieldValue<string>(ordinal);

        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();

        public override IEnumerator GetEnumerator() => throw new NotSupportedException();
    }
}
