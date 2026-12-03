using System.Data.Common;
using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.Platforms.Tests;

/// <summary>
/// Generate DDL round trips: script a parent and child table with keys, defaults, checks, a
/// cascading foreign key and a filtered covering index; run the scripts in a new database; script
/// the copies; the scripts must be identical.
/// </summary>
public abstract class TableScriptTests
{
    protected static async Task<string> AssertRoundTripAsync(
        ConnectionFactory connections, ConnectionProfile profile, string database, string? schema, string create, string drop,
        string createCopy, string dropCopy, string copyDatabase, string adminDatabase)
    {
        var platform = connections.Platforms.Get(profile.Platform);
        await using var connection = await connections.OpenAsync(profile, database, CancellationToken.None);
        await ExecuteAsync(connection, drop);
        await ExecuteAsync(connection, create);
        try
        {
            var parent = await platform.GetDefinitionAsync(connection, Table(schema, "ddl_parent"), CancellationToken.None);
            var child = await platform.GetDefinitionAsync(connection, Table(schema, "ddl_child"), CancellationToken.None);
            parent.Should().NotBeNull();
            child.Should().NotBeNull();

            await using (var admin = await connections.OpenAsync(profile, adminDatabase, CancellationToken.None))
            {
                await ExecuteAsync(admin, dropCopy);
                await ExecuteAsync(admin, createCopy);
            }

            try
            {
                await using var copy = await connections.OpenAsync(profile, copyDatabase, CancellationToken.None);
                await ExecuteAsync(copy, parent!);
                await ExecuteAsync(copy, child!);
                (await platform.GetDefinitionAsync(copy, Table(schema, "ddl_parent"), CancellationToken.None)).Should().Be(parent);
                (await platform.GetDefinitionAsync(copy, Table(schema, "ddl_child"), CancellationToken.None)).Should().Be(child);
            }
            finally
            {
                await using var admin = await connections.OpenAsync(profile, adminDatabase, CancellationToken.None);
                await ExecuteAsync(admin, dropCopy);
            }

            return parent + "\n" + child;
        }
        finally
        {
            await ExecuteAsync(connection, drop);
        }
    }

    private static SchemaObject Table(string? schema, string name) => new(schema, name, SchemaObjectKind.Table, []);

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class SqlServerTableScriptTests(SqlServerFixture fixture) : TableScriptTests, IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task A_table_script_recreates_the_table_with_its_keys_defaults_and_indexes()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var scripts = await AssertRoundTripAsync(fixture.Connections, fixture.Profile, "sales", "dbo",
            """
            CREATE TABLE dbo.ddl_parent (
                id int IDENTITY(10,5) NOT NULL CONSTRAINT pk_ddl_parent PRIMARY KEY,
                code varchar(10) NOT NULL CONSTRAINT uq_ddl_parent_code UNIQUE,
                amount decimal(10,2) NOT NULL CONSTRAINT df_ddl_parent_amount DEFAULT (0),
                doubled AS (amount * 2) PERSISTED,
                CONSTRAINT ck_ddl_parent_amount CHECK (amount >= 0));
            CREATE TABLE dbo.ddl_child (
                id int NOT NULL, parent_id int NOT NULL, note nvarchar(max) NULL, created datetime2(3) NOT NULL,
                CONSTRAINT pk_ddl_child PRIMARY KEY NONCLUSTERED (id DESC),
                CONSTRAINT fk_ddl_child_parent FOREIGN KEY (parent_id) REFERENCES dbo.ddl_parent (id) ON DELETE CASCADE);
            CREATE INDEX ix_ddl_child_parent ON dbo.ddl_child (parent_id, created DESC) INCLUDE (note) WHERE parent_id > 0;
            """,
            "DROP TABLE IF EXISTS dbo.ddl_child; DROP TABLE IF EXISTS dbo.ddl_parent;",
            "CREATE DATABASE ddl_copy;",
            "IF DB_ID('ddl_copy') IS NOT NULL BEGIN ALTER DATABASE ddl_copy SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ddl_copy; END",
            "ddl_copy",
            "master");

        scripts.Should().Contain("[id] int IDENTITY(10,5) NOT NULL")
            .And.Contain("CONSTRAINT [pk_ddl_child] PRIMARY KEY NONCLUSTERED ([id] DESC)")
            .And.Contain("ON DELETE CASCADE")
            .And.Contain("INCLUDE ([note]) WHERE ([parent_id]>(0))")
            .And.Contain("[doubled] AS ([amount]*(2)) PERSISTED");
    }
}

public sealed class PostgreSqlTableScriptTests(PostgreSqlFixture fixture) : TableScriptTests, IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task A_table_script_recreates_the_table_with_its_keys_defaults_and_indexes()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var scripts = await AssertRoundTripAsync(fixture.Connections, fixture.Profile, "sales", "public",
            """
            CREATE TABLE public.ddl_parent (
                id integer GENERATED BY DEFAULT AS IDENTITY CONSTRAINT pk_ddl_parent PRIMARY KEY,
                code varchar(10) NOT NULL CONSTRAINT uq_ddl_parent_code UNIQUE,
                amount numeric(10,2) NOT NULL DEFAULT 0,
                doubled numeric GENERATED ALWAYS AS (amount * 2) STORED,
                CONSTRAINT ck_ddl_parent_amount CHECK (amount >= 0));
            CREATE TABLE public.ddl_child (
                id integer PRIMARY KEY, parent_id integer NOT NULL REFERENCES public.ddl_parent (id) ON DELETE CASCADE,
                note text, created timestamptz NOT NULL DEFAULT now());
            CREATE INDEX ix_ddl_child_parent ON public.ddl_child (parent_id, created DESC) INCLUDE (note) WHERE parent_id > 0;
            """,
            "DROP TABLE IF EXISTS public.ddl_child; DROP TABLE IF EXISTS public.ddl_parent;",
            "CREATE DATABASE ddl_copy;",
            "DROP DATABASE IF EXISTS ddl_copy WITH (FORCE);",
            "ddl_copy",
            "postgres");

        scripts.Should().Contain("id integer GENERATED BY DEFAULT AS IDENTITY NOT NULL")
            .And.Contain("doubled numeric GENERATED ALWAYS AS ((amount * (2)::numeric)) STORED")
            .And.Contain("ON DELETE CASCADE")
            .And.Contain("INCLUDE (note) WHERE (parent_id > 0);");
    }
}

public sealed class MySqlTableScriptTests(MySqlFixture fixture) : TableScriptTests, IClassFixture<MySqlFixture>
{
    [Fact]
    public async Task A_table_script_recreates_the_table_with_its_keys_defaults_and_indexes()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var scripts = await AssertRoundTripAsync(fixture.Connections, fixture.Profile, "sales", null,
            """
            CREATE TABLE ddl_parent (
                id INT AUTO_INCREMENT PRIMARY KEY, code VARCHAR(10) NOT NULL UNIQUE,
                amount DECIMAL(10,2) NOT NULL DEFAULT 0, CONSTRAINT ck_ddl_parent_amount CHECK (amount >= 0));
            CREATE TABLE ddl_child (
                id INT PRIMARY KEY, parent_id INT NOT NULL, note TEXT,
                CONSTRAINT fk_ddl_child_parent FOREIGN KEY (parent_id) REFERENCES ddl_parent (id) ON DELETE CASCADE,
                INDEX ix_ddl_child_parent (parent_id DESC));
            """,
            "DROP TABLE IF EXISTS ddl_child; DROP TABLE IF EXISTS ddl_parent;",
            "CREATE DATABASE ddl_copy;",
            "DROP DATABASE IF EXISTS ddl_copy;",
            "ddl_copy",
            "sales");

        scripts.Should().Contain("ON DELETE CASCADE").And.Contain("KEY `ix_ddl_child_parent` (`parent_id` DESC)");
    }
}
