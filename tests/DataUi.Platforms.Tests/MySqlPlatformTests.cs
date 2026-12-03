using AwesomeAssertions;
using DataUi.Core.Execution;
using DataUi.Core.Schema;

namespace DataUi.Platforms.Tests;

public sealed class MySqlPlatformTests(MySqlFixture fixture) : IClassFixture<MySqlFixture>
{
    [Fact]
    public async Task Definitions_of_views_and_procedures_come_from_show_create()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None);

        var view = await platform.GetDefinitionAsync(connection, new SchemaObject(null, "big_customer", SchemaObjectKind.View, []), CancellationToken.None);
        var procedure = await platform.GetDefinitionAsync(connection, new SchemaObject(null, "say_hello", SchemaObjectKind.Procedure, []), CancellationToken.None);

        view.Should().StartWith("CREATE ").And.Contain("VIEW `big_customer` AS").And.EndWith(";");
        procedure.Should().StartWith("CREATE ").And.Contain("PROCEDURE `say_hello`()").And.Contain("SELECT 'hello'");
    }

    [Fact]
    public async Task Lists_databases_and_introspects_tables_views_and_columns()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var platform = fixture.Connections.Platforms.Get(fixture.Profile.Platform);
        await using var connection = await fixture.Connections.OpenAsync(fixture.Profile, "sales", CancellationToken.None);

        var databases = await platform.GetDatabasesAsync(connection, CancellationToken.None);
        var objects = await platform.GetSchemaObjectsAsync(connection, CancellationToken.None);

        databases.Should().Contain(["sales", "mysql"]);
        objects.Select(item => (item.Schema, item.Name, item.Kind)).Should().BeEquivalentTo(
        [
            ((string?)null, "customer", SchemaObjectKind.Table),
            ((string?)null, "orders", SchemaObjectKind.Table),
            ((string?)null, "big_customer", SchemaObjectKind.View),
            ((string?)null, "say_hello", SchemaObjectKind.Procedure),
        ]);
        objects.Single(item => item.Name == "customer").Columns.Select(column => (column.Name, column.DataType, column.IsNullable)).Should().Equal(
            ("customer_id", "int", false),
            ("name", "varchar(50)", false),
            ("balance", "decimal(10,2)", true));
    }

    [Fact]
    public async Task Session_keeps_user_variables_and_limits_rows()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");

        await session.ExecuteAsync("SET @threshold = 995;", ExecutionOptions.Default, _ => { }, CancellationToken.None);
        var result = await session.ExecuteAsync(
            "SELECT * FROM orders ORDER BY order_id; SELECT COUNT(*) FROM orders WHERE order_id > @threshold;",
            ExecutionOptions.Default,
            _ => { },
            CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded, result.ErrorMessage);
        result.ResultSets.Select(set => set.RowCount).Should().Equal(ExecutionOptions.DefaultRowLimit, 1);
        result.ResultSets[0].HasMoreRows.Should().BeTrue();
        result.ResultSets[1].GetRow(0)[0].Should().Be(5L);
    }

    [Fact]
    public async Task Zero_and_partial_dates_show_as_MySQL_writes_them()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");

        var result = await session.ExecuteAsync(
            """
            SET SESSION sql_mode = '';
            CREATE TEMPORARY TABLE legacy_dates (at DATETIME(3), on_day DATE, stamped TIMESTAMP NULL);
            INSERT INTO legacy_dates VALUES
                ('0000-00-00 00:00:00', '2020-05-00', '0000-00-00 00:00:00'),
                ('2024-01-02 03:04:05.678', '2024-01-02', NULL);
            SELECT * FROM legacy_dates;
            """,
            ExecutionOptions.Default,
            _ => { },
            CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Succeeded, result.ErrorMessage);
        var rows = result.ResultSets.Single();
        rows.Columns.Select(column => column.ClrType).Should().AllBeEquivalentTo(typeof(DateTime));
        rows.GetRow(0).Should().Equal("0000-00-00 00:00:00", "2020-05-00", "0000-00-00 00:00:00");
        rows.GetRow(1).Should().Equal(new DateTime(2024, 1, 2, 3, 4, 5, 678), new DateTime(2024, 1, 2), null);
    }

    [Fact]
    public async Task Changing_database_switches_in_place()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");
        await session.ExecuteAsync("SET @kept = 1;", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        await session.ChangeDatabaseAsync("mysql", _ => { }, CancellationToken.None);
        var result = await session.ExecuteAsync("SELECT DATABASE(), @kept;", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.ResultSets[0].GetRow(0)[0].Should().Be("mysql");
        result.ResultSets[0].GetRow(0)[1].Should().Be(1L);
    }

    // CURRENT_USER() is user@host; the session cipher is empty when the connection is not encrypted.
    private const string SslCheckSql = "SELECT SUBSTRING_INDEX(CURRENT_USER(), '@', 1), (SELECT VARIABLE_VALUE FROM performance_schema.session_status WHERE VARIABLE_NAME = 'Ssl_cipher')";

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
    public async Task Errors_include_the_server_error_number()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await using var session = fixture.NewSession("sales");

        var result = await session.ExecuteAsync("SELECT * FROM missing", ExecutionOptions.Default, _ => { }, CancellationToken.None);

        result.Status.Should().Be(ExecutionStatus.Failed);
        result.ErrorMessage.Should().StartWith("Error 1146 (42S02):");
    }
}
