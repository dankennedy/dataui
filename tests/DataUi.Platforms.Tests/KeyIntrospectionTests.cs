using System.Data.Common;
using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.Platforms.Tests;

/// <summary>Primary and foreign keys, including a two-column key, read from each real engine.</summary>
public abstract class KeyIntrospectionTests
{
    protected static async Task AssertKeysAsync(ConnectionFactory connections, ConnectionProfile profile, string database, string? schema, string create, string drop)
    {
        await using var connection = await connections.OpenAsync(profile, database, CancellationToken.None);
        await ExecuteAsync(connection, drop);
        await ExecuteAsync(connection, create);
        try
        {
            var platform = connections.Platforms.Get(profile.Platform);
            var objects = await platform.GetSchemaObjectsAsync(connection, CancellationToken.None);
            var relationships = await platform.GetRelationshipsAsync(connection, CancellationToken.None);

            objects.Single(item => item.Name == "k_parent").Columns.Select(column => (column.Name, column.IsPrimaryKey))
                .Should().Equal(("a", true), ("b", true), ("label", false));
            var foreignKey = relationships.Should().ContainSingle(item => item.FromTable == "k_child").Subject;
            foreignKey.Should().BeEquivalentTo(new SchemaRelationship(foreignKey.Name, schema, "k_child", ["pa", "pb"], schema, "k_parent", ["a", "b"]));
        }
        finally
        {
            await ExecuteAsync(connection, drop);
        }
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class SqlServerKeyTests(SqlServerFixture fixture) : KeyIntrospectionTests, IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task Keys_and_foreign_keys_are_introspected()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await AssertKeysAsync(fixture.Connections, fixture.Profile, "sales", "dbo",
            """
            CREATE TABLE dbo.k_parent (a int NOT NULL, b int NOT NULL, label nvarchar(10) NULL, CONSTRAINT pk_k_parent PRIMARY KEY (a, b));
            CREATE TABLE dbo.k_child (id int NOT NULL PRIMARY KEY, pa int NULL, pb int NULL,
                CONSTRAINT fk_k_child_parent FOREIGN KEY (pa, pb) REFERENCES dbo.k_parent (a, b));
            """,
            "DROP TABLE IF EXISTS dbo.k_child; DROP TABLE IF EXISTS dbo.k_parent;");
    }
}

public sealed class PostgreSqlKeyTests(PostgreSqlFixture fixture) : KeyIntrospectionTests, IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Keys_and_foreign_keys_are_introspected()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await AssertKeysAsync(fixture.Connections, fixture.Profile, "sales", "public",
            """
            CREATE TABLE public.k_parent (a int NOT NULL, b int NOT NULL, label text, PRIMARY KEY (a, b));
            CREATE TABLE public.k_child (id int PRIMARY KEY, pa int, pb int, FOREIGN KEY (pa, pb) REFERENCES public.k_parent (a, b));
            """,
            "DROP TABLE IF EXISTS public.k_child; DROP TABLE IF EXISTS public.k_parent;");
    }
}

public sealed class MySqlKeyTests(MySqlFixture fixture) : KeyIntrospectionTests, IClassFixture<MySqlFixture>
{
    [Fact]
    public async Task Keys_and_foreign_keys_are_introspected()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        await AssertKeysAsync(fixture.Connections, fixture.Profile, "sales", null,
            """
            CREATE TABLE k_parent (a INT NOT NULL, b INT NOT NULL, label VARCHAR(10) NULL, PRIMARY KEY (a, b));
            CREATE TABLE k_child (id INT NOT NULL PRIMARY KEY, pa INT NULL, pb INT NULL, FOREIGN KEY (pa, pb) REFERENCES k_parent (a, b));
            """,
            "DROP TABLE IF EXISTS k_child; DROP TABLE IF EXISTS k_parent;");
    }
}
