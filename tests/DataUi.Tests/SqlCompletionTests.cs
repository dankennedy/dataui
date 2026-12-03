using AwesomeAssertions;
using DataUi.Core.Completion;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class SqlCompletionTests
{
    private static readonly DatabaseSchema Sales = new("sales",
    [
        new("dbo", "orders", SchemaObjectKind.Table, [Column("order_id", 1, "int"), Column("customer_id", 2, "int"), Column("total", 3, "decimal(10,2)")]),
        new("dbo", "customer", SchemaObjectKind.Table, [Column("customer_id", 1, "int"), Column("name", 2, "nvarchar(50)")]),
        new("dbo", "big_customer", SchemaObjectKind.View, [Column("customer_id", 1, "int")]),
        new("dbo", "orders_for", SchemaObjectKind.TableFunction, [Column("order_id", 1, "int")]),
        new("dbo", "say_hello", SchemaObjectKind.Procedure, []),
        new("dbo", "add_tax", SchemaObjectKind.Function, []),
        new("audit", "Order Log", SchemaObjectKind.Table, [Column("logged_at", 1, "datetime2(7)")]),
    ], DateTimeOffset.Now);

    [Theory]
    [InlineData("SELECT * FROM ")]
    [InlineData("SELECT * FROM au")]
    [InlineData("select * from orders o\n  left join ")]
    [InlineData("UPDATE ")]
    public void After_FROM_or_JOIN_schemas_are_offered(string text)
    {
        var result = Complete(text)!;

        result.Items.Select(item => (item.Name, item.Kind)).Should().Equal(("audit", CompletionItemKind.Schema), ("dbo", CompletionItemKind.Schema));
        result.ReplaceStart.Should().Be(text.TrimEnd('a', 'u').Length);
    }

    [Fact]
    public void After_a_schema_and_dot_its_tables_views_and_table_functions_are_offered()
    {
        var result = Complete("SELECT * FROM dbo.or")!;

        result.Items.Select(item => (item.Name, item.Kind)).Should().Equal(
            ("big_customer", CompletionItemKind.View),
            ("customer", CompletionItemKind.Table),
            ("orders", CompletionItemKind.Table),
            ("orders_for", CompletionItemKind.TableFunction));
        result.ReplaceStart.Should().Be("SELECT * FROM dbo.".Length);
        Complete("SELECT * FROM [audit].")!.Items.Should().ContainSingle().Which.Name.Should().Be("Order Log");
    }

    [Theory]
    [InlineData("SELECT o. FROM dbo.orders o", 9)]
    [InlineData("SELECT o. FROM dbo.orders AS o JOIN dbo.customer c ON c.customer_id = o.customer_id", 9)]
    [InlineData("SELECT * FROM orders WHERE orders.", -1)]
    [InlineData("SELECT * FROM dbo.customer c, orders x WHERE x.", -1)]
    [InlineData("SELECT dbo.orders.", -1)]
    [InlineData("SELECT * FROM [dbo].[orders] [o] WHERE [o].", -1)]
    public void A_table_or_alias_and_dot_offers_its_columns(string text, int caret)
    {
        var result = SqlCompletion.Complete(text, caret < 0 ? text.Length : caret, Sales, hasSchemas: true)!;

        result.Items.Select(item => (item.Name, item.Detail)).Should().Equal(("order_id", "int"), ("customer_id", "int"), ("total", "decimal(10,2)"));
    }

    [Fact]
    public void A_table_function_alias_after_its_arguments_offers_its_columns() =>
        SqlCompletion.Complete("SELECT f. FROM dbo.orders_for(5) AS f", 9, Sales, hasSchemas: true)!
            .Items.Should().ContainSingle().Which.Name.Should().Be("order_id");

    [Fact]
    public void An_alias_resolves_only_within_its_own_statement()
    {
        Complete("SELECT * FROM dbo.customer o;\nSELECT o.").Should().BeNull("o belongs to the statement before the semicolon");
        Complete("SELECT * FROM dbo.customer c\nGO\nSELECT c.").Should().BeNull("c belongs to the batch before GO");
        Complete("SELECT * FROM dbo.customer o;\nSELECT * FROM dbo.orders o WHERE o.")!.Items.Should().HaveCount(3, "o here is orders");
    }

    [Fact]
    public void Without_schemas_FROM_offers_the_tables_directly()
    {
        var mysql = new DatabaseSchema("shop", [new(null, "orders", SchemaObjectKind.Table, [Column("id", 1, "int")]), new(null, "v", SchemaObjectKind.View, [])], DateTimeOffset.Now);

        SqlCompletion.Complete("select * from ", 14, mysql, hasSchemas: false)!.Items.Select(item => item.Name).Should().Equal("orders", "v");
        SqlCompletion.Complete("select * from orders where orders.", 34, mysql, hasSchemas: false)!.Items.Should().ContainSingle().Which.Name.Should().Be("id");
    }

    [Theory]
    [InlineData("SELECT ")]
    [InlineData("SELECT * FROM dbo.orders WHERE total > 1.")]
    [InlineData("SELECT unknown.")]
    [InlineData("SELECT * FROMX ")]
    public void Elsewhere_nothing_is_offered(string text) => Complete(text).Should().BeNull();

    [Theory]
    [InlineData("orders", DataUi.Core.Connections.DatabasePlatformKind.SqlServer, "orders")]
    [InlineData("Order Log", DataUi.Core.Connections.DatabasePlatformKind.SqlServer, "[Order Log]")]
    [InlineData("a]b", DataUi.Core.Connections.DatabasePlatformKind.SqlServer, "[a]]b]")]
    [InlineData("Order", DataUi.Core.Connections.DatabasePlatformKind.PostgreSql, "\"Order\"")]
    [InlineData("order_log", DataUi.Core.Connections.DatabasePlatformKind.PostgreSql, "order_log")]
    [InlineData("order log", DataUi.Core.Connections.DatabasePlatformKind.MySql, "`order log`")]
    [InlineData("Order", DataUi.Core.Connections.DatabasePlatformKind.Sqlite, "Order")]
    public void Names_are_quoted_only_when_the_dialect_needs_it(string name, DataUi.Core.Connections.DatabasePlatformKind platform, string written) =>
        SqlCompletion.Quote(name, platform).Should().Be(written);

    private static CompletionResult? Complete(string text) => SqlCompletion.Complete(text, text.Length, Sales, hasSchemas: true);

    private static SchemaColumn Column(string name, int ordinal, string type) => new(name, type, true, ordinal);
}
