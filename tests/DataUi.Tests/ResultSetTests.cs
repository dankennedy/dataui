using AwesomeAssertions;
using DataUi.Core.Execution;
using DataUi.Core.Results;

namespace DataUi.Tests;

public sealed class ResultSetTests
{
    private static readonly ResultColumn[] MixedColumns =
    [
        new(0, "id", "int", typeof(int)),
        new(1, "amount", "decimal", typeof(decimal)),
        new(2, "created", "datetime", typeof(DateTime)),
        new(3, "name", "text", typeof(string)),
        new(4, "payload", "blob", typeof(byte[])),
    ];

    [Fact]
    public void Typed_columns_round_trip_values_and_nulls_across_chunk_boundaries()
    {
        var result = new ResultSet(0, MixedColumns);
        var created = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i < 10_000; i++)
        {
            result.AppendRow(
                i,
                i % 7 == 0 ? null : i * 1.25m,
                created.AddMinutes(i),
                i % 5 == 0 ? null : $"name {i % 3}",
                i % 2 == 0 ? new byte[] { (byte)i } : null);
        }

        result.Publish();

        result.RowCount.Should().Be(10_000);
        result.GetRow(4_097).Should().Equal(4_097, 4_097 * 1.25m, created.AddMinutes(4_097), "name 2", null);
        result.GetRow(7_000)[..4].Should().Equal(7_000, null, created.AddMinutes(7_000), null);
        result.GetValue(7_000, 4).Should().BeEquivalentTo(new byte[] { 7_000 % 256 });
    }

    [Fact]
    public void Repeated_short_strings_share_one_instance()
    {
        var result = new ResultSet(0, [new ResultColumn(0, "status", "text", typeof(string))]);
        result.AppendRow(new string(['o', 'p', 'e', 'n']));
        result.AppendRow(new string(['o', 'p', 'e', 'n']));
        result.Publish();

        result.GetValue(1, 0).Should().BeSameAs(result.GetValue(0, 0));
    }

    [Fact]
    public void A_value_that_does_not_match_the_declared_type_keeps_every_value()
    {
        var result = new ResultSet(0, [new ResultColumn(0, "value", "INTEGER", typeof(long))]);
        result.AppendRow(1L);
        result.AppendRow("not a number");
        result.AppendRow(3L);
        result.Publish();

        Enumerable.Range(0, 3).Select(row => result.GetValue(row, 0)).Should().Equal(1L, "not a number", 3L);
    }

    [Fact]
    public void Unpublished_rows_are_not_visible()
    {
        var result = new ResultSet(0, [new ResultColumn(0, "id", "int", typeof(int))]);
        result.AppendRow(1);

        result.RowCount.Should().Be(0);
        var read = () => result.GetValue(0, 0);
        read.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Readers_see_consistent_rows_while_the_writer_appends()
    {
        var result = new ResultSet(0, [new ResultColumn(0, "id", "int", typeof(int)), new ResultColumn(1, "text", "text", typeof(string))]);
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 200_000; i++)
            {
                result.AppendRow(i, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (i % 97 == 0)
                {
                    result.Publish();
                }
            }

            result.MarkComplete();
        });

        var checkedRows = 0;
        while (!result.IsComplete || checkedRows < result.RowCount)
        {
            var visible = result.RowCount;
            for (; checkedRows < visible; checkedRows++)
            {
                result.GetValue(checkedRows, 0).Should().Be(checkedRows);
                result.GetValue(checkedRows, 1).Should().Be(checkedRows.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        await writer;
        checkedRows.Should().Be(200_000);
    }

    [Fact]
    public async Task Sqlite_values_that_break_a_columns_declared_type_are_kept()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        await using var session = new DatabaseSession(environment.SampleProfile, null, environment.Connections, environment.Store);

        var result = await session.ExecuteAsync(
            "CREATE TEMP TABLE loose (value INTEGER); INSERT INTO loose VALUES (1), ('two'), (3); SELECT value FROM loose ORDER BY rowid;",
            ExecutionOptions.Default,
            _ => { },
            CancellationToken.None);

        var values = result.ResultSets.Single();
        Enumerable.Range(0, values.RowCount).Select(row => values.GetValue(row, 0)).Should().Equal(1L, "two", 3L);
    }
}
