using AwesomeAssertions;
using DataUi.Core.Diagram;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class RelationshipGraphTests
{
    // Declared: orders -> customer, orders -> product, order_line -> orders. Undeclared:
    // invoice.customer_id (inferable), item.category_id (key types differ, so not inferred).
    private static readonly DatabaseSchema Shop = new("shop",
    [
        Table("customer", Key("customer_id"), Column("name", "nvarchar(50)")),
        Table("product", Key("product_id")),
        Table("orders", Key("order_id"), Column("customer_id"), Column("product_id")),
        Table("order_line", Key("line_id"), Column("order_id")),
        Table("invoice", Key("invoice_id"), Column("customer_id"), Column("paid", "bit")),
        Table("category", Key("category_id", "uniqueidentifier")),
        Table("item", Key("item_id"), Column("category_id")),
    ], DateTimeOffset.Now)
    {
        Relationships =
        [
            Fk("fk_orders_customer", "orders", "customer_id", "customer", "customer_id"),
            Fk("fk_orders_product", "orders", "product_id", "product", "product_id"),
            Fk("fk_line_order", "order_line", "order_id", "orders", "order_id"),
        ],
    };

    [Fact]
    public void Inference_matches_id_columns_to_tables_with_a_matching_single_key()
    {
        var inferred = RelationshipInference.Infer(Shop);

        inferred.Select(item => $"{item.FromTable}.{item.FromColumns[0]} -> {item.ToTable}.{item.ToColumns[0]}").Should().Equal(
            "invoice.customer_id -> customer.customer_id");
        inferred.Should().OnlyContain(item => item.IsInferred);
    }

    [Theory]
    [InlineData("CustomerId")]
    [InlineData("CustomerID")]
    [InlineData("customerid")]
    public void Inference_understands_the_usual_naming_styles(string column)
    {
        var schema = new DatabaseSchema("x", [Table("Customers", Key("Id")), Table("Note", Key("NoteId"), Column(column))], DateTimeOffset.Now);

        RelationshipInference.Infer(schema).Should().ContainSingle().Which.ToTable.Should().Be("Customers");
    }

    [Fact]
    public void Expanding_a_foreign_key_column_shows_the_referenced_table_and_the_reverse_shows_referrers()
    {
        var graph = new RelationshipGraph(Shop);
        var orders = graph.Find("dbo", "orders")!;
        graph.Add(orders);

        graph.TogglesFor(orders).Select(toggle => toggle.Column ?? "(referenced by)").Should().Equal("customer_id", "product_id", "(referenced by)");
        graph.Toggle(new RelationshipToggle(orders, "customer_id"));
        graph.Toggle(new RelationshipToggle(orders, null));

        Names(graph).Should().Equal("orders", "customer", "order_line");
        graph.Edges.Select(edge => edge.Name).Should().BeEquivalentTo("fk_orders_customer", "fk_line_order");
    }

    [Fact]
    public void Collapsing_removes_only_tables_nothing_else_reaches_and_forgets_their_expansions()
    {
        var graph = new RelationshipGraph(Shop);
        var orders = graph.Find("dbo", "orders")!;
        var customer = graph.Find("dbo", "customer")!;
        graph.Add(orders);
        graph.Toggle(new RelationshipToggle(orders, "customer_id"));
        graph.Toggle(new RelationshipToggle(customer, null));
        Names(graph).Should().Equal("orders", "customer", "invoice");

        graph.Toggle(new RelationshipToggle(orders, "customer_id"));

        Names(graph).Should().Equal("orders");
        graph.IsExpanded(new RelationshipToggle(customer, null)).Should().BeFalse("customer is gone, so its expansion is forgotten");

        graph.Add(customer);
        graph.Toggle(new RelationshipToggle(orders, "customer_id"));
        graph.Toggle(new RelationshipToggle(orders, "customer_id"));
        Names(graph).Should().Equal(["orders", "customer"], "customer was added directly, so collapsing does not remove it");
    }

    [Fact]
    public void Inferred_relationships_can_be_hidden_and_removed_tables_stay_hidden_until_expanded_again()
    {
        var graph = new RelationshipGraph(Shop);
        var customer = graph.Find("dbo", "customer")!;
        graph.Add(customer);
        graph.Toggle(new RelationshipToggle(customer, null));
        Names(graph).Should().Equal("customer", "orders", "invoice");

        graph.SetIncludeInferred(false);
        Names(graph).Should().Equal("customer", "orders");

        graph.Remove(graph.Find("dbo", "orders")!);
        Names(graph).Should().Equal("customer");
        graph.IsExpanded(new RelationshipToggle(customer, null)).Should().BeTrue();

        graph.ToggleAll(customer);
        graph.ToggleAll(customer);
        Names(graph).Should().Equal(["customer", "orders"], "expanding afresh shows it again");
    }

    private static string[] Names(RelationshipGraph graph) => [.. graph.Tables.Select(table => table.Name)];

    private static SchemaObject Table(string name, params SchemaColumn[] columns) =>
        new("dbo", name, SchemaObjectKind.Table, [.. columns.Select((column, index) => column with { Ordinal = index + 1 })]);

    private static SchemaColumn Key(string name, string type = "int") => new(name, type, false, 0) { IsPrimaryKey = true };

    private static SchemaColumn Column(string name, string type = "int") => new(name, type, true, 0);

    private static SchemaRelationship Fk(string name, string from, string fromColumn, string to, string toColumn) =>
        new(name, "dbo", from, [fromColumn], "dbo", to, [toColumn]);
}
