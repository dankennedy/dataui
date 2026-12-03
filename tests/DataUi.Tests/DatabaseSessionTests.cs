using AwesomeAssertions;
using DataUi.Core.Execution;

namespace DataUi.Tests;

public sealed class DatabaseSessionTests
{
    [Fact]
    public async Task Fetches_at_most_500_rows_by_default_and_flags_that_more_exist()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1_000);
        await using var session = NewSession(environment);

        var result = await session.ExecuteAsync("SELECT * FROM orders", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded);
        var resultSet = result.ResultSets.Should().ContainSingle().Subject;
        resultSet.RowCount.Should().Be(ExecutionOptions.DefaultRowLimit);
        resultSet.HasMoreRows.Should().BeTrue();
        resultSet.Columns.Select(column => column.Name).Should().Equal("order_id", "customer_id", "total", "note");
    }

    [Fact]
    public async Task Fetches_every_row_when_the_limit_is_all()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1_000);
        await using var session = NewSession(environment);

        var result = await session.ExecuteAsync("SELECT * FROM orders", new ExecutionOptions(RowLimit: null), _ => { }, CancellationToken.None);

        result.ResultSets.Single().RowCount.Should().Be(1_000);
        result.ResultSets.Single().HasMoreRows.Should().BeFalse();
    }

    [Fact]
    public async Task Exactly_limit_rows_is_not_reported_as_having_more()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: ExecutionOptions.DefaultRowLimit);
        await using var session = NewSession(environment);

        var result = await session.ExecuteAsync("SELECT * FROM orders", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.ResultSets.Single().RowCount.Should().Be(ExecutionOptions.DefaultRowLimit);
        result.ResultSets.Single().HasMoreRows.Should().BeFalse();
    }

    [Fact]
    public async Task Returns_every_result_set_of_a_batch_and_normalises_nulls()
    {
        await using var environment = await TestEnvironment.CreateAsync();
        await using var session = NewSession(environment);

        var result = await session.ExecuteAsync(
            "SELECT * FROM orders; SELECT name, email FROM customer ORDER BY customer_id;", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.ResultSets.Should().HaveCount(2);
        result.ResultSets[1].GetRow(1).Should().Equal(new object?[] { "Grace", null });
    }

    [Fact]
    public async Task Keeps_session_state_between_runs()
    {
        await using var environment = await TestEnvironment.CreateAsync();
        await using var session = NewSession(environment);

        await session.ExecuteAsync("CREATE TEMP TABLE scratch (value INTEGER); INSERT INTO scratch VALUES (42);", ExecutionOptions.Default, _ => { }, CancellationToken.None);
        var result = await session.ExecuteAsync("SELECT value FROM scratch", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded);
        result.ResultSets.Single().RowCount.Should().Be(1);
        result.ResultSets.Single().GetRow(0).Should().Equal(42L);
    }

    [Fact]
    public async Task Reports_rows_affected_and_errors_as_messages()
    {
        await using var environment = await TestEnvironment.CreateAsync();
        await using var session = NewSession(environment);
        var messages = new List<ExecutionMessage>();

        var update = await session.ExecuteAsync("UPDATE customer SET email = NULL", ExecutionOptions.Default, messages.Add, CancellationToken.None);
        var failure = await session.ExecuteAsync("SELECT * FROM missing_table", ExecutionOptions.Default, messages.Add, CancellationToken.None);

        update.Status.Should().Be(ExecutionStatus.Succeeded);
        failure.Status.Should().Be(ExecutionStatus.Failed);
        messages.Should().Contain(message => message.Text == "2 rows affected.");
        messages.Should().Contain(message => message.Severity == MessageSeverity.Error && message.Text.Contains("missing_table", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Records_every_run_in_the_query_history()
    {
        await using var environment = await TestEnvironment.CreateAsync();
        await using var session = NewSession(environment);

        await session.ExecuteAsync("SELECT 1", ExecutionOptions.Default, _ => { }, CancellationToken.None);
        await session.ExecuteAsync("SELECT nope FROM nowhere", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        var history = await environment.Store.GetRecentAsync(10);
        history.Select(entry => (entry.Sql, entry.Status)).Should().Equal(
            ("SELECT nope FROM nowhere", ExecutionStatus.Failed),
            ("SELECT 1", ExecutionStatus.Succeeded));
        history.Should().OnlyContain(entry => entry.ConnectionId == session.Profile.Id);
    }

    [Fact]
    public async Task A_run_is_in_history_while_it_runs_and_updated_when_it_ends()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        await using var session = NewSession(environment);
        using var cancellation = new CancellationTokenSource();
        const string endless = "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n) SELECT count(*) FROM n";

        var run = Task.Run(() => session.ExecuteAsync(endless, ExecutionOptions.Default, _ => { }, cancellation.Token));
        QueryHistoryEntry? running = null;
        for (var attempt = 0; attempt < 200 && running is null; attempt++)
        {
            await Task.Delay(25);
            running = (await environment.Store.GetRecentAsync(1)).SingleOrDefault();
        }

        running.Should().NotBeNull().And.Match<QueryHistoryEntry>(entry => entry.Sql == endless && entry.Status == ExecutionStatus.Running);
        await cancellation.CancelAsync();
        var result = await run;

        var finished = (await environment.Store.GetRecentAsync(10)).Should().ContainSingle().Subject;
        finished.Id.Should().Be(running!.Id);
        finished.Status.Should().Be(ExecutionStatus.Cancelled);
        finished.Duration.Should().Be(TimeSpan.FromMilliseconds((long)result.Duration.TotalMilliseconds));
    }

    private static DatabaseSession NewSession(TestEnvironment environment) =>
        new(environment.SampleProfile, database: null, environment.Connections, environment.Store);
}
