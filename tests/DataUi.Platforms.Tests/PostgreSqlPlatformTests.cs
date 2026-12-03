using AwesomeAssertions;
using DataUi.Core.Execution;
using DataUi.Core.Schema;

namespace DataUi.Platforms.Tests;

public sealed class PostgreSqlPlatformTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Definitions_of_views_and_functions_are_runnable_scripts()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None);

        var view = await platform.GetDefinitionAsync(connection, new SchemaObject("crm", "big_customer", SchemaObjectKind.View, []), CancellationToken.None);
        var function = await platform.GetDefinitionAsync(connection, new SchemaObject("public", "say_hello", SchemaObjectKind.Function, []), CancellationToken.None);

        view.Should().StartWith("CREATE OR REPLACE VIEW crm.big_customer AS").And.Contain("balance > 1000");
        function.Should().StartWith("CREATE OR REPLACE FUNCTION public.say_hello()").And.Contain("RAISE NOTICE 'hello'").And.EndWith(";");
    }

    [Fact]
    public async Task Lists_databases_and_introspects_schemas_objects_and_types()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None);

        var databases = await platform.GetDatabasesAsync(connection, CancellationToken.None);
        var objects = await platform.GetSchemaObjectsAsync(connection, CancellationToken.None);

        databases.Should().Contain(["archive", "postgres", "sales"]);
        objects.Select(item => (item.Schema, item.Name, item.Kind)).Should().BeEquivalentTo(
        [
            ((string?)"crm", "customer", SchemaObjectKind.Table),
            ((string?)"crm", "big_customer", SchemaObjectKind.View),
            ((string?)"public", "orders", SchemaObjectKind.Table),
            ((string?)"public", "say_hello", SchemaObjectKind.Function),
        ]);
        objects.Single(item => item.Name == "customer").Columns.Select(column => (column.Name, column.DataType, column.IsNullable)).Should().Equal(
            ("customer_id", "integer", false),
            ("name", "character varying(50)", false),
            ("balance", "numeric(10,2)", true),
            ("created", "timestamp with time zone", false));
    }

    [Fact]
    public async Task Session_keeps_temp_tables_reports_notices_and_limits_rows()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var messages = new List<ExecutionMessage>();

        await session.ExecuteAsync("CREATE TEMP TABLE scratch (value int); INSERT INTO scratch VALUES (7);", ExecutionOptions.Default, messages.Add, CancellationToken.None);
        var result = await session.ExecuteAsync(
            "SELECT public.say_hello(); SELECT value FROM scratch; SELECT * FROM public.orders ORDER BY order_id; SELECT 2 AS after_limit;",
            ExecutionOptions.Default,
            messages.Add,
            CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded);
        result.ResultSets.Select(set => set.RowCount).Should().Equal(1, 1, ExecutionOptions.DefaultRowLimit, 1);
        result.ResultSets[2].HasMoreRows.Should().BeTrue();
        result.ResultSets[1].GetRow(0).Should().Equal(7);
        messages.Should().Contain(message => message.Text == "NOTICE: hello");
    }

    [Fact]
    public async Task Changing_database_reopens_the_session_and_says_so()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var messages = new List<ExecutionMessage>();
        await session.ExecuteAsync("SELECT 1", ExecutionOptions.Default, messages.Add, CancellationToken.None);

        await session.ChangeDatabaseAsync("archive", messages.Add, CancellationToken.None);
        var result = await session.ExecuteAsync("SELECT current_database()", ExecutionOptions.Default, messages.Add, CancellationToken.None);

        result.ResultSets[0].GetRow(0)[0].Should().Be("archive");
        messages.Should().Contain(message => message.Severity == MessageSeverity.Warning && message.Text.Contains("Session state was reset", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Streams_rows_to_the_caller_before_the_query_finishes()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var rowsSeenBeforeCompletion = 0;
        var observer = Task.CompletedTask;

        var result = await session.ExecuteAsync(
            "SELECT i, repeat('x', 2000), pg_sleep(0.002) FROM generate_series(1, 300) AS i",
            new ExecutionOptions(RowLimit: null),
            _ => { },
            CancellationToken.None,
            resultSet => observer = Task.Run(async () =>
            {
                while (!resultSet.IsComplete)
                {
                    rowsSeenBeforeCompletion = Math.Max(rowsSeenBeforeCompletion, resultSet.RowCount);
                    await Task.Delay(10);
                }
            }));
        await observer;

        result.ResultSets.Single().RowCount.Should().Be(300);
        rowsSeenBeforeCompletion.Should().BeInRange(1, 299, "rows are published in batches while the statement is still running");
    }

    private const string SslCheckSql = "SELECT current_user, (SELECT version FROM pg_stat_ssl WHERE pid = pg_backend_pid())";

    [Fact]
    public async Task Entra_connections_send_the_access_token_as_the_password_over_tls()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales", fixture.EntraProfile);

        var result = await session.ExecuteAsync(SslCheckSql, ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded, result.ErrorMessage);
        result.ResultSets[0].GetRow(0)[0].Should().Be("entra_user");
        result.ResultSets[0].GetRow(0)[1].Should().NotBeNull().And.NotBe(string.Empty, "the session must be encrypted");
        fixture.Tokens.RequestedScopes.Should().Contain(Core.Connections.EntraScopes.OpenSourceDatabases);
    }

    [Fact]
    public async Task Errors_include_sqlstate_and_position()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");

        var result = await session.ExecuteAsync("SELECT * FROM missing", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Failed);
        result.ErrorMessage.Should().Be("ERROR 42P01: relation \"missing\" does not exist (at character 15)");
    }
}
