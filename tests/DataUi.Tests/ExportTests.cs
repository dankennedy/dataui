using System.Text.Json;
using AwesomeAssertions;
using DataUi.Core.Execution;
using DataUi.Core.Export;

namespace DataUi.Tests;

public sealed class ExportTests
{
    private const string Awkward =
        "SELECT 1 AS id, 'a,b' AS comma, 'say \"hi\"' AS quote, 'one' || char(10) || 'two' AS lines, NULL AS missing, 1.5 AS ratio, 'plain' AS plain";

    [Fact]
    public async Task CSV_quotes_only_what_needs_it_and_writes_nulls_as_empty()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var path = Path.Combine(environment.Directory, "out", "awkward.csv");

        var result = await Session(environment).ExportAsync(Awkward, path, new ExportOptions(ExportFormat.Csv), _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded, result.ErrorMessage);
        result.RowsFetched.Should().Be(1);
        (await File.ReadAllTextAsync(path)).Should().Be(
            "id,comma,quote,lines,missing,ratio,plain\r\n" +
            "1,\"a,b\",\"say \"\"hi\"\"\",\"one\ntwo\",,1.5,plain\r\n");
    }

    [Fact]
    public async Task Tab_delimited_can_quote_everything_and_leave_out_headers()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var path = Path.Combine(environment.Directory, "awkward.tsv");

        await Session(environment).ExportAsync("SELECT 1 AS id, 'a' || char(9) || 'b' AS tab, 'c' AS plain", path,
            new ExportOptions(ExportFormat.Tsv, IncludeHeaders: false, QuoteAll: true), _ => { }, CancellationToken.None);

        (await File.ReadAllTextAsync(path)).Should().Be("\"1\"\t\"a\tb\"\t\"c\"\r\n");
    }

    [Fact]
    public async Task JSON_lines_writes_one_typed_object_per_row_with_unique_keys()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var path = Path.Combine(environment.Directory, "awkward.jsonl");

        await Session(environment).ExportAsync(Awkward + " UNION ALL SELECT 2, 'x', 'y', 'z', 'w', 2, 'p'", path,
            new ExportOptions(ExportFormat.JsonLines), _ => { }, CancellationToken.None);
        await Session(environment).ExportAsync("SELECT 1 AS id, 2 AS id", path + "2", new ExportOptions(ExportFormat.JsonLines), _ => { }, CancellationToken.None);

        var lines = await File.ReadAllLinesAsync(path);
        lines.Should().HaveCount(2);
        using var first = JsonDocument.Parse(lines[0]);
        first.RootElement.GetProperty("id").GetInt64().Should().Be(1);
        first.RootElement.GetProperty("lines").GetString().Should().Be("one\ntwo");
        first.RootElement.GetProperty("missing").ValueKind.Should().Be(JsonValueKind.Null);
        first.RootElement.GetProperty("ratio").GetDouble().Should().Be(1.5);
        (await File.ReadAllTextAsync(path + "2")).Should().Be("{\"id\":1,\"id_2\":2}\n");
    }

    [Fact]
    public async Task Exports_have_no_row_limit_and_each_result_gets_its_own_file()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1_000);
        var path = Path.Combine(environment.Directory, "orders.csv");
        var messages = new List<ExecutionMessage>();

        var progress = new List<long>();
        var result = await Session(environment).ExportAsync("SELECT * FROM orders; SELECT name FROM customer ORDER BY customer_id", path,
            new ExportOptions(ExportFormat.Csv), messages.Add, CancellationToken.None, progress.Add);

        result.RowsFetched.Should().Be(1_002);
        progress.Should().Equal(1_000, 1_000, 1_002);
        (await File.ReadAllLinesAsync(path)).Should().HaveCount(1_001, "a header and every row, beyond the 500-row query default");
        (await File.ReadAllLinesAsync(Path.Combine(environment.Directory, "orders-2.csv"))).Should().Equal("name", "Ada", "Grace");
        messages.Select(message => message.Text).Should().Contain($"Result 2: 2 rows exported to {Path.Combine(environment.Directory, "orders-2.csv")}");
        (await environment.Store.GetRecentAsync(1)).Single().RowsFetched.Should().Be(1_002, "exports are recorded in history");
    }

    private static DatabaseSession Session(TestEnvironment environment) =>
        new(environment.SampleProfile, database: null, environment.Connections, environment.Store);
}
