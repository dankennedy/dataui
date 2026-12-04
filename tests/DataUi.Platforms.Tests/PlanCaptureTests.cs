using AwesomeAssertions;
using DataUi.Core.Execution;
using DataUi.Core.Plans;
using DataUi.Core.Schema;

namespace DataUi.Platforms.Tests;

public sealed class SqlServerPlanTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task An_estimated_plan_runs_nothing_reads_table_context_and_leaves_the_session_returning_rows()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var messages = new List<ExecutionMessage>();

        var capture = await session.ExplainAsync(
            "SELECT order_id FROM dbo.orders WHERE note LIKE '%7%'; DELETE FROM dbo.orders WHERE order_id = 1;",
            PlanMode.Estimated, null, messages.Add, CancellationToken.None);

        capture.Status.Should().Be(ExecutionStatus.Succeeded);
        var plan = capture.Plan!;
        plan.Statements.Should().HaveCount(2);
        plan.Statements[0].Nodes.Should().Contain(node => node.Access == PlanAccess.Scan && node.Table == "orders");
        var orders = capture.Tables.Should().ContainSingle().Subject;
        orders.Ddl.Should().StartWith("CREATE TABLE");
        orders.Statistics!.Rows.Should().Be(1000);
        PlanAnalyzer.Analyse(plan).Select(finding => finding.Title).Should().Contain(title => title.StartsWith("LIKE with a leading wildcard", StringComparison.Ordinal))
            .And.Contain("Clustered Index Scan on dbo.orders reads every row");

        var count = await session.ExecuteAsync("SELECT COUNT(*) FROM dbo.orders", ExecutionOptions.Default, messages.Add, CancellationToken.None);
        count.ResultSets.Single().GetRow(0)[0].Should().Be(1000, "the DELETE was only compiled, and SHOWPLAN is off again");
    }

    [Fact]
    public async Task An_actual_plan_runs_the_batch_with_session_temp_tables_and_reports_conversions()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var messages = new List<ExecutionMessage>();
        await session.ExecuteAsync("CREATE TABLE #wanted (id int); INSERT INTO #wanted VALUES (5), (6);", ExecutionOptions.Default, messages.Add, CancellationToken.None);

        var capture = await session.ExplainAsync(
            "SELECT o.order_id FROM dbo.orders AS o JOIN #wanted AS w ON w.id = o.order_id; SELECT order_id FROM dbo.orders WHERE note = N'note 5';",
            PlanMode.Actual, null, messages.Add, CancellationToken.None);

        var plan = capture.Plan!;
        plan.Mode.Should().Be(PlanMode.Actual);
        plan.Statements[0].Root!.ActualRows.Should().Be(2);
        messages.Should().Contain(message => message.Text == "A result of 2 rows was read and discarded.");
        PlanAnalyzer.Analyse(plan).Should().Contain(finding =>
            finding.Title.Contains("conversion", StringComparison.OrdinalIgnoreCase) || finding.Title.Contains("converted", StringComparison.Ordinal));

        var after = await session.ExecuteAsync("SELECT 1 AS one", ExecutionOptions.Default, messages.Add, CancellationToken.None);
        after.ResultSets.Should().ContainSingle("STATISTICS XML is off again").Which.Columns[0].Name.Should().Be("one");
    }
}

public sealed class SqlServerPlanComparisonTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task Making_a_predicate_sargable_compares_as_fewer_pages_and_a_seek()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var messages = new List<ExecutionMessage>();

        var before = (await session.ExplainAsync("SELECT note FROM dbo.orders WHERE order_id + 0 = 500", PlanMode.Actual, null, messages.Add, CancellationToken.None)).Plan!;
        var after = (await session.ExplainAsync("SELECT note FROM dbo.orders WHERE order_id = 500", PlanMode.Actual, null, messages.Add, CancellationToken.None)).Plan!;

        var comparison = PlanComparison.Compare(before, PlanAnalyzer.Analyse(before), after, PlanAnalyzer.Analyse(after));

        var pages = comparison.Metrics.Single(metric => metric.Name == "Pages read");
        pages.Verdict.Should().Be(PlanVerdict.Better, "a seek reads a few pages where the scan read them all");
        comparison.Metrics.Single(metric => metric.Name == "Rows read").Verdict.Should().Be(PlanVerdict.Better);
        comparison.Tables.Single().Verdict.Should().Be(PlanVerdict.Better);
        comparison.Tables.Single().After.Should().StartWith("Seek");
    }
}

public sealed class PostgreSqlPlanTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Plans_explain_each_statement_with_schemas_and_actuals()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession();
        var messages = new List<ExecutionMessage>();

        var estimated = await session.ExplainAsync(
            "SET work_mem = '4MB'; SELECT order_id FROM orders WHERE note LIKE '%7%'",
            PlanMode.Estimated, null, messages.Add, CancellationToken.None);
        var actual = await session.ExplainAsync(
            "SELECT order_id FROM orders WHERE note LIKE '%7%'", PlanMode.Actual, null, messages.Add, CancellationToken.None);

        messages.Should().Contain(message => message.Text == "No plan for: SET work_mem = '4MB'");
        var scan = estimated.Plan!.Statements.Single().Root!;
        (scan.Access, scan.Schema, scan.Table).Should().Be((PlanAccess.Scan, "public", "orders"));
        estimated.Tables.Single().Ddl.Should().Contain("CREATE TABLE");

        var actualScan = actual.Plan!.Statements.Single().Root!;
        actualScan.ActualRows.Should().BeGreaterThan(0);
        actualScan.RowsRemovedByFilter.Should().BeGreaterThan(0);
        actual.Plan.Statements.Single().ExecutionTimeMs.Should().NotBeNull();
        actual.Tables.Single().Statistics.Should().NotBeNull();
    }
}

public sealed class MySqlPlanTests(MySqlFixture fixture) : IClassFixture<MySqlFixture>
{
    [Fact]
    public async Task Tree_plans_resolve_aliases_to_tables_and_read_index_statistics()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession();
        DatabaseSchema schema;
        await using (var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None))
        {
            var objects = await fixture.Connections.Platforms.Get(fixture.Profile.Platform).GetSchemaObjectsAsync(connection, CancellationToken.None);
            schema = new DatabaseSchema("sales", objects, DateTimeOffset.Now);
        }

        var messages = new List<ExecutionMessage>();

        var estimated = await session.ExplainAsync(
            "SELECT o.order_id FROM orders AS o WHERE o.note LIKE '%7%'", PlanMode.Estimated, schema, messages.Add, CancellationToken.None);
        var actual = await session.ExplainAsync(
            "SELECT o.order_id FROM orders AS o WHERE o.note LIKE '%7%'", PlanMode.Actual, schema, messages.Add, CancellationToken.None);

        estimated.Plan!.Statements.Single().Nodes.Should().Contain(node => node.Access == PlanAccess.Scan);
        var orders = estimated.Tables.Should().ContainSingle().Subject;
        orders.Table.Should().Be("orders");
        orders.Ddl.Should().Contain("CREATE TABLE");
        orders.Statistics!.Entries.Should().Contain(entry => entry.Name == "PRIMARY" && !entry.UpdateTimeKnown);
        actual.Plan!.Statements.Single().Nodes.Should().Contain(node => node.ActualRows > 0);
    }
}
