using AwesomeAssertions;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class ObjectNameTests
{
    [Theory]
    [InlineData("Orders", "Orders")]
    [InlineData("  dbo.Orders;", "dbo|Orders")]
    [InlineData("[my db]..[Order ]] Lines]", "my db||Order ] Lines")]
    [InlineData("\"crm\" . \"customer\"", "crm|customer")]
    [InlineData("`shop`.`orders` o", "shop|orders")]
    [InlineData("dbo.fn_total(1)", "dbo|fn_total")]
    public void Highlighted_text_is_read_as_a_qualified_name(string text, string parts)
    {
        var name = ObjectName.Parse(text)!;
        string.Join('|', name.Qualifiers.Append(name.Name)).Should().Be(parts);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  (a)")]
    public void Text_that_starts_with_no_name_gives_none(string text) => ObjectName.Parse(text).Should().BeNull();

    [Theory]
    [InlineData(14, "crm.customer")]
    [InlineData(18, "crm.customer")]
    [InlineData(26, "crm.customer")]
    [InlineData(27, "c")]
    [InlineData(0, "SELECT")]
    public void The_name_at_the_caret_includes_its_qualifiers(int caret, string expected) =>
        ObjectName.At("SELECT * FROM crm.customer c", caret)!.ToString().Should().Be(expected);

    [Fact]
    public void Lookup_ignores_case_and_prefers_the_default_schema()
    {
        SchemaObject Table(string schema, string name) => new(schema, name, SchemaObjectKind.Table, []);
        var schema = new DatabaseSchema("db", [Table("archive", "Orders"), Table("dbo", "Orders"), Table("crm", "Customer")], DateTimeOffset.Now);

        ObjectName.Parse("Orders")!.FindIn(schema, platformHasSchemas: true)!.Schema.Should().Be("dbo");
        ObjectName.Parse("ARCHIVE.orders")!.FindIn(schema, platformHasSchemas: true)!.Schema.Should().Be("archive");
        ObjectName.Parse("customer")!.FindIn(schema, platformHasSchemas: true)!.Name.Should().Be("Customer");
        ObjectName.Parse("dbo.customer")!.FindIn(schema, platformHasSchemas: true).Should().BeNull();
    }
}
