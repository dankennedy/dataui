using System.Data.Common;
using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.Platforms.Tests;

/// <summary>Indexes, keys, constraints and column details, for one table and for the whole database, from each real engine.</summary>
public abstract class ObjectDetailsTests
{
    protected static async Task<ObjectDetails> DescribeAsync(
        ConnectionFactory connections, ConnectionProfile profile, string? schema, string create, string drop, SchemaObjectKind routineKind)
    {
        await using var connection = await connections.OpenAsync(profile, "sales", CancellationToken.None);
        await ExecuteAsync(connection, drop);
        await ExecuteAsync(connection, create);
        try
        {
            var platform = connections.Platforms.Get(profile.Platform);
            var child = await platform.DescribeAsync(connection, new SchemaObject(schema, "d_child", SchemaObjectKind.Table, []), CancellationToken.None);
            var parent = await platform.DescribeAsync(connection, new SchemaObject(schema, "d_parent", SchemaObjectKind.Table, []), CancellationToken.None);
            var routine = await platform.DescribeAsync(connection, new SchemaObject(schema, "say_hello", routineKind, []), CancellationToken.None);
            var all = await platform.GetTableItemsAsync(connection, CancellationToken.None);

            child.Definition.Should().BeNull();
            all.Where(item => item.Table == "d_child").Should().BeEquivalentTo(child.Items);
            all.Should().Contain(item => item.Table == "d_parent");
            parent.ReferencedBy.Should().ContainSingle().Which.Name.Should().Be("fk_d");
            routine.Definition.Should().Contain("say_hello");
            routine.Columns.Should().BeEmpty();
            return child;
        }
        finally
        {
            await ExecuteAsync(connection, drop);
        }
    }

    protected static TableItem Item(ObjectDetails details, string name, TableItemKind kind) =>
        details.Items.Should().ContainSingle(item => item.Name == name && item.Kind == kind).Subject;

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class SqlServerObjectDetailsTests(SqlServerFixture fixture) : ObjectDetailsTests, IClassFixture<SqlServerFixture>
{
    [Fact]
    public async Task Details_cover_what_sp_help_reports()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var details = await DescribeAsync(fixture.Connections, fixture.Profile, "dbo",
            """
            CREATE TABLE dbo.d_parent (a int NOT NULL, b int NOT NULL, CONSTRAINT pk_dp PRIMARY KEY (a, b));
            CREATE TABLE dbo.d_child (
                id int IDENTITY(5,2) NOT NULL CONSTRAINT pk_d PRIMARY KEY, code nvarchar(20) NOT NULL CONSTRAINT uq_d UNIQUE,
                pa int NULL, pb int NULL, qty int NOT NULL CONSTRAINT df_d DEFAULT 1, twice AS qty * 2,
                CONSTRAINT ck_d CHECK (qty > 0),
                CONSTRAINT fk_d FOREIGN KEY (pa, pb) REFERENCES dbo.d_parent (a, b) ON DELETE CASCADE);
            CREATE INDEX ix_d ON dbo.d_child (pb DESC, pa) INCLUDE (qty) WHERE pa IS NOT NULL;
            """,
            "DROP TABLE IF EXISTS dbo.d_child; DROP TABLE IF EXISTS dbo.d_parent;", SchemaObjectKind.Procedure);

        details.Columns.Select(column => (column.Name, column.DataType, column.IsNullable, column.Default, column.Extra)).Should().Equal(
            ("id", "int", false, null, "identity(5,2)"),
            ("code", "nvarchar(20)", false, null, null),
            ("pa", "int", true, null, null),
            ("pb", "int", true, null, null),
            ("qty", "int", false, "((1))", null),
            ("twice", "int", true, null, "computed ([qty]*(2))"));
        details.Columns[1].Collation.Should().NotBeNull();
        details.Items.Should().BeEquivalentTo(
        [
            new TableItem("dbo", "d_child", "ix_d", TableItemKind.Index, "nonclustered", "pb DESC, pa", "include (qty) where ([pa] IS NOT NULL)"),
            new TableItem("dbo", "d_child", "pk_d", TableItemKind.Index, "unique clustered", "id", null),
            new TableItem("dbo", "d_child", "uq_d", TableItemKind.Index, "unique nonclustered", "code", null),
            new TableItem("dbo", "d_child", "pk_d", TableItemKind.PrimaryKey, "primary key", "id", null),
            new TableItem("dbo", "d_child", "uq_d", TableItemKind.UniqueKey, "unique key", "code", null),
            new TableItem("dbo", "d_child", "fk_d", TableItemKind.ForeignKey, "foreign key", "pa, pb", "references dbo.d_parent (a, b) on delete cascade"),
            new TableItem("dbo", "d_child", "ck_d", TableItemKind.Check, "check", "qty", "([qty]>(0))"),
            new TableItem("dbo", "d_child", "df_d", TableItemKind.Default, "default", "qty", "((1))"),
        ]);
    }
}

public sealed class PostgreSqlObjectDetailsTests(PostgreSqlFixture fixture) : ObjectDetailsTests, IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Details_cover_columns_indexes_keys_and_constraints()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var details = await DescribeAsync(fixture.Connections, fixture.Profile, "public",
            """
            CREATE TABLE public.d_parent (a int NOT NULL, b int NOT NULL, PRIMARY KEY (a, b));
            CREATE TABLE public.d_child (
                id int GENERATED ALWAYS AS IDENTITY CONSTRAINT pk_d PRIMARY KEY, code varchar(20) NOT NULL CONSTRAINT uq_d UNIQUE,
                pa int, pb int, qty int NOT NULL DEFAULT 1 CONSTRAINT ck_d CHECK (qty > 0), twice int GENERATED ALWAYS AS (qty * 2) STORED,
                CONSTRAINT fk_d FOREIGN KEY (pa, pb) REFERENCES public.d_parent (a, b) ON DELETE CASCADE);
            CREATE INDEX ix_d ON public.d_child (pb DESC, lower(code)) INCLUDE (qty) WHERE pa IS NOT NULL;
            """,
            "DROP TABLE IF EXISTS public.d_child; DROP TABLE IF EXISTS public.d_parent;", SchemaObjectKind.Function);

        details.Columns.Select(column => (column.Name, column.DataType, column.IsNullable, column.Default, column.Extra)).Should().Equal(
            ("id", "integer", false, null, "generated always as identity"),
            ("code", "character varying(20)", false, null, null),
            ("pa", "integer", true, null, null),
            ("pb", "integer", true, null, null),
            ("qty", "integer", false, "1", null),
            ("twice", "integer", true, null, "generated as (qty * 2)"));
        var index = Item(details, "ix_d", TableItemKind.Index);
        (index.Type, index.Detail).Should().Be(("btree", "include (qty) where pa IS NOT NULL"));
        index.Columns.Should().StartWith("pb DESC, lower(");
        Item(details, "pk_d", TableItemKind.PrimaryKey).Columns.Should().Be("id");
        Item(details, "uq_d", TableItemKind.UniqueKey).Columns.Should().Be("code");
        Item(details, "fk_d", TableItemKind.ForeignKey).Detail.Should().Be("references public.d_parent (a, b) on delete cascade");
        var check = Item(details, "ck_d", TableItemKind.Check);
        (check.Columns, check.Detail).Should().Be(("qty", "qty > 0"));
    }
}

public sealed class MySqlObjectDetailsTests(MySqlFixture fixture) : ObjectDetailsTests, IClassFixture<MySqlFixture>
{
    [Fact]
    public async Task Details_cover_columns_indexes_keys_and_constraints()
    {
        Assert.SkipWhen(fixture.UnavailableReason is not null, fixture.UnavailableReason ?? string.Empty);
        var details = await DescribeAsync(fixture.Connections, fixture.Profile, null,
            """
            CREATE TABLE d_parent (a INT NOT NULL, b INT NOT NULL, PRIMARY KEY (a, b));
            CREATE TABLE d_child (
                id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, code VARCHAR(20) NOT NULL, pa INT NULL, pb INT NULL,
                qty INT NOT NULL DEFAULT 1, twice INT GENERATED ALWAYS AS (qty * 2) STORED,
                CONSTRAINT uq_d UNIQUE (code), CONSTRAINT ck_d CHECK (qty > 0),
                CONSTRAINT fk_d FOREIGN KEY (pa, pb) REFERENCES d_parent (a, b) ON DELETE CASCADE);
            CREATE INDEX ix_d ON d_child (pb DESC, code(5));
            """,
            "DROP TABLE IF EXISTS d_child; DROP TABLE IF EXISTS d_parent;", SchemaObjectKind.Procedure);

        details.Columns.Select(column => (column.Name, column.DataType, column.IsNullable, column.Default, column.Extra)).Should().Equal(
            ("id", "int", false, null, "auto_increment"),
            ("code", "varchar(20)", false, null, null),
            ("pa", "int", true, null, null),
            ("pb", "int", true, null, null),
            ("qty", "int", false, "1", null),
            ("twice", "int", true, null, "stored generated as ((`qty` * 2))"));
        var index = Item(details, "ix_d", TableItemKind.Index);
        (index.Type, index.Columns).Should().Be(("btree", "pb DESC, code(5)"));
        Item(details, "PRIMARY", TableItemKind.PrimaryKey).Columns.Should().Be("id");
        Item(details, "uq_d", TableItemKind.UniqueKey).Columns.Should().Be("code");
        Item(details, "fk_d", TableItemKind.ForeignKey).Detail.Should().Be("references d_parent (a, b) on delete cascade");
        Item(details, "ck_d", TableItemKind.Check).Detail.Should().Contain("`qty` > 0");
    }
}
