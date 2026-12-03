using AwesomeAssertions;
using DataUi.App;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class LocalStoreTests
{
    [Fact]
    public async Task Connections_round_trip_and_delete_removes_their_cache()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var profile = new ConnectionProfile
        {
            Name = "Azure prod",
            Folder = "Azure/Prod",
            Platform = DatabasePlatformKind.SqlServer,
            Authentication = AuthenticationKind.EntraInteractive,
            Host = "example.database.windows.net",
            TenantId = "00000000-0000-0000-0000-000000000001",
        };

        await environment.Store.SaveConnectionAsync(profile);
        await environment.Store.SaveDatabasesAsync(profile.Id, new DatabaseList(["one"], DateTimeOffset.Now));
        (await environment.Store.GetConnectionsAsync()).Should().ContainSingle().Which.Should().Be(profile);

        await environment.Store.DeleteConnectionAsync(profile.Id);

        (await environment.Store.GetConnectionsAsync()).Should().BeEmpty();
        (await environment.Store.GetDatabasesAsync(profile.Id)).Should().BeNull();
    }

    [Fact]
    public async Task Introspection_is_cached_and_served_without_reconnecting()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var service = new SchemaService(environment.Connections, environment.Store, TimeProvider.System);
        var profile = environment.SampleProfile;

        var live = await service.GetSchemaAsync(profile, "main", refresh: false, CancellationToken.None);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(environment.SampleDatabasePath);
        var cached = await service.GetSchemaAsync(profile, "main", refresh: false, CancellationToken.None);

        cached.Objects.Select(item => (item.Name, item.Kind)).Should().BeEquivalentTo(
        [
            ("customer", SchemaObjectKind.Table),
            ("orders", SchemaObjectKind.Table),
            ("order_summary", SchemaObjectKind.View),
        ]);
        cached.Objects.Single(item => item.Name == "orders").Columns.Select(column => (column.Name, column.DataType, column.IsNullable))
            .Should().Equal(("order_id", "INTEGER", true), ("customer_id", "INTEGER", false), ("total", "REAL", false), ("note", "TEXT", true));
        cached.Objects.Should().BeEquivalentTo(live.Objects);
    }

    [Fact]
    public async Task Database_list_is_cached()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var service = new SchemaService(environment.Connections, environment.Store, TimeProvider.System);

        var databases = await service.GetDatabasesAsync(environment.SampleProfile, refresh: false, CancellationToken.None);

        databases.Databases.Should().Equal("main");
        (await environment.Store.GetDatabasesAsync(environment.SampleProfile.Id))!.Databases.Should().Equal("main");
    }

    [Fact]
    public async Task Starting_the_app_deletes_query_history_older_than_six_months()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var now = DateTimeOffset.Now;
        QueryHistoryEntry Entry(string sql, DateTimeOffset startedAt) =>
            new(Guid.NewGuid(), null, sql, startedAt, TimeSpan.FromMilliseconds(5), 1, ExecutionStatus.Succeeded, null);

        // Offsets differ, as they do across daylight saving, so the cutoff must compare instants.
        await environment.Store.AddAsync(Entry("old", now.AddMonths(-6).AddHours(-1).ToOffset(TimeSpan.FromHours(5))));
        await environment.Store.AddAsync(Entry("kept", now.AddMonths(-6).AddHours(1).ToOffset(TimeSpan.FromHours(-5))));
        await environment.Store.AddAsync(Entry("recent", now));

        var services = await AppServices.CreateAsync(environment.Directory, environment.Secrets, new NoPasswordPrompt());
        await services.HistoryTrimmed;

        (await environment.Store.GetRecentAsync(10)).Select(entry => entry.Sql).Should().Equal("recent", "kept");
    }

    [Fact]
    public async Task History_search_matches_every_word_in_sql_or_connection_name_within_the_dates()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var store = environment.Store;
        await store.SaveConnectionAsync(environment.SampleProfile);
        var now = DateTimeOffset.Now;
        var other = Guid.NewGuid();
        QueryHistoryEntry Entry(Guid connection, string sql, DateTimeOffset startedAt) =>
            new(connection, "main", sql, startedAt, TimeSpan.Zero, 0, ExecutionStatus.Succeeded, null);

        var sample = environment.SampleProfile.Id;
        await store.AddAsync(Entry(sample, "select * from orders where total > 50", now.AddDays(-40)));
        await store.AddAsync(Entry(sample, "select * from orders where total > 50", now.AddMinutes(-5)));
        await store.AddAsync(Entry(sample, "select * from customer", now.AddMinutes(-4)));
        await store.AddAsync(Entry(other, "select * from orders where note like '50%'", now.AddMinutes(-3)));

        async Task<string[]> Search(string? text, int days = 31) =>
            [.. (await store.SearchHistoryAsync(text, now.AddDays(-days), now.AddMinutes(1), 100)).Select(result => $"{result.ConnectionName ?? "deleted"}: {result.Entry.Sql}")];

        (await Search(null)).Should().Equal(
            "deleted: select * from orders where note like '50%'",
            "Sample: select * from customer",
            "Sample: select * from orders where total > 50");
        (await Search("ORDERS sample")).Should().Equal("Sample: select * from orders where total > 50");
        (await Search("50%")).Should().Equal("deleted: select * from orders where note like '50%'");
        (await Search("customer", days: 1)).Should().Equal("Sample: select * from customer");
        (await Search("total", days: 100)).Should().ContainSingle("a query run again is listed once, at its latest run");
        (await store.SearchHistoryAsync(null, now.AddDays(-31), now.AddMinutes(1), 100, [other])).Should().ContainSingle()
            .Which.Entry.ConnectionId.Should().Be(other);
        (await store.SearchHistoryAsync(null, now.AddDays(-31), now.AddMinutes(1), 100, [])).Should().BeEmpty();
    }

    private sealed class NoPasswordPrompt : IPasswordPrompt
    {
        public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
