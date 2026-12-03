using AwesomeAssertions;
using DataUi.Core.Execution;
using DataUi.Core.Schema;
using DataUi.Storage;

namespace DataUi.Platforms.Tests;

public sealed class SqlServerPlatformTests(SqlServerFixture fixture) : IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task Definitions_of_views_and_procedures_are_the_created_text()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None);

        var view = await platform.GetDefinitionAsync(connection, new SchemaObject("crm", "big_customer", SchemaObjectKind.View, []), CancellationToken.None);
        var procedure = await platform.GetDefinitionAsync(connection, new SchemaObject("dbo", "say_hello", SchemaObjectKind.Procedure, []), CancellationToken.None);
        var missing = await platform.GetDefinitionAsync(connection, new SchemaObject("dbo", "no_such_view", SchemaObjectKind.View, []), CancellationToken.None);

        view.Should().Be("CREATE VIEW crm.big_customer AS SELECT customer_id, name FROM crm.customer WHERE balance > 1000");
        procedure.Should().Be("CREATE PROCEDURE dbo.say_hello AS PRINT 'hello'");
        missing.Should().BeNull();
    }

    [Fact]
    public async Task Lists_accessible_databases()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "master", CancellationToken.None);

        var databases = await platform.GetDatabasesAsync(connection, CancellationToken.None);

        databases.Should().Contain(["master", "sales"]);
    }

    [Fact]
    public async Task Schema_service_lists_databases_from_master_when_the_profile_names_another_database()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var folder = Directory.CreateTempSubdirectory("dataui-tests-");
        try
        {
            var store = await LocalStore.OpenAsync(Path.Combine(folder.FullName, "store.db"));
            var service = new SchemaService(fixture.Connections, store, TimeProvider.System);

            var databases = await service.GetDatabasesAsync(fixture.Profile with { Database = "sales" }, refresh: true, CancellationToken.None);

            databases.Databases.Should().Contain(["master", "sales"]);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Introspects_schemas_objects_and_formatted_column_types()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None);

        var objects = await platform.GetSchemaObjectsAsync(connection, CancellationToken.None);

        objects.Select(item => (item.Schema, item.Name, item.Kind)).Should().BeEquivalentTo(
        [
            ("crm", "customer", SchemaObjectKind.Table),
            ("crm", "big_customer", SchemaObjectKind.View),
            ("dbo", "orders", SchemaObjectKind.Table),
            ("dbo", "say_hello", SchemaObjectKind.Procedure),
            ("crm", "customers_over", SchemaObjectKind.TableFunction),
        ]);
        objects.Single(item => item.Name == "customers_over").Columns.Select(column => column.Name).Should().Equal("customer_id", "name");
        objects.Single(item => item.Name == "customer").Columns.Select(column => (column.Name, column.DataType, column.IsNullable)).Should().Equal(
            ("customer_id", "int", false),
            ("name", "nvarchar(50)", false),
            ("balance", "decimal(10,2)", true),
            ("created", "datetime2(3)", false));
        objects.Single(item => item.Name == "orders").Columns[1].DataType.Should().Be("varchar(max)");
    }

    [Fact]
    public async Task Session_keeps_temp_tables_reports_print_and_limits_rows()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        var messages = new List<ExecutionMessage>();

        await session.ExecuteAsync("CREATE TABLE #scratch (value int); INSERT INTO #scratch VALUES (7);", ExecutionOptions.Default, messages.Add, CancellationToken.None);
        var result = await session.ExecuteAsync(
            "EXEC dbo.say_hello; SELECT value FROM #scratch; SELECT * FROM dbo.orders ORDER BY order_id; SELECT 2 AS after_limit;",
            ExecutionOptions.Default,
            messages.Add,
            CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded);
        result.ResultSets.Select(set => set.RowCount).Should().Equal(1, ExecutionOptions.DefaultRowLimit, 1);
        result.ResultSets[1].HasMoreRows.Should().BeTrue();
        result.ResultSets[0].GetRow(0).Should().Equal(7);
        messages.Should().Contain(message => message.Text == "hello");
        messages.Should().Contain(message => message.Text == "1 rows affected.");
    }

    [Fact]
    public async Task Change_database_keeps_the_session_and_use_statements_are_tracked()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("master");
        await session.ExecuteAsync("CREATE TABLE #kept (value int);", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        await session.ChangeDatabaseAsync("sales", _ => { }, CancellationToken.None);
        var afterChange = await session.ExecuteAsync("SELECT DB_NAME(), OBJECT_ID('tempdb..#kept')", ExecutionOptions.Default, _ => { }, CancellationToken.None);
        var afterUse = await session.ExecuteAsync("USE master;", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        afterChange.ResultSets[0].GetRow(0)[0].Should().Be("sales");
        afterChange.ResultSets[0].GetRow(0)[1].Should().NotBeNull("the temp table survives because the session was not reopened");
        afterUse.DatabaseAfter.Should().Be("master");
    }

    [Fact]
    public async Task Errors_include_number_and_line()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");

        var result = await session.ExecuteAsync("SELECT 1;\nSELECT * FROM dbo.missing;", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Failed);
        result.ErrorMessage.Should().StartWith("Msg 208, Level 16, State 1, Line 2:");
    }
}
