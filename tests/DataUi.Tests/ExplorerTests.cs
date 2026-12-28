using AwesomeAssertions;
using DataUi.App.ViewModels;
using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class ExplorerTests
{
    private static SchemaObject Item(string name, SchemaObjectKind kind) => new("dbo", name, kind, []);

    [Fact]
    public void Objects_are_grouped_by_kind_so_procedures_and_functions_are_apart()
    {
        var parent = new MessageNodeViewModel("schema", null);

        var groups = ObjectGroupNodeViewModel.For(
            [
                Item("usp_Load", SchemaObjectKind.Procedure),
                Item("Orders", SchemaObjectKind.Table),
                Item("fn_Total", SchemaObjectKind.Function),
                Item("fn_Lines", SchemaObjectKind.TableFunction),
                Item("Customers", SchemaObjectKind.Table),
                Item("usp_Archive", SchemaObjectKind.Procedure),
            ],
            parent);

        groups.Select(group => (group.Name, group.Badge, group.IsExpanded)).Should().Equal(
            ("Tables", "2", false),
            ("Procedures", "2", false),
            ("Functions", "1", false),
            ("Table functions", "1", false));

        var procedures = groups[1];
        procedures.IsExpanded = true;
        procedures.Children.Select(node => (node.Name, node.Kind, node.IconKey)).Should().Equal(
            ("usp_Archive", ExplorerNodeKind.Procedure, "IconProcedure"),
            ("usp_Load", ExplorerNodeKind.Procedure, "IconProcedure"));
        groups[2].IsExpanded = true;
        groups[2].Children.Single().ToolTip.Should().Be("Scalar function");
        groups[3].IsExpanded = true;
        groups[3].Children.Single().IconKey.Should().Be("IconTableFunction");
    }

    [Fact]
    public void A_single_kind_opens_its_folder_straight_away()
    {
        var groups = ObjectGroupNodeViewModel.For([Item("Orders", SchemaObjectKind.Table)], new MessageNodeViewModel("schema", null));

        groups.Should().ContainSingle().Which.IsExpanded.Should().BeTrue();
        groups[0].Children.Single().Name.Should().Be("Orders");
    }

    [Fact]
    public void A_table_without_keys_still_shows_the_folder_but_SQLite_claims_nothing_about_constraints()
    {
        TableItem[] items = [new("dbo", "Entry", "ix_entry", TableItemKind.Index, "nonclustered", "id", null)];

        IEnumerable<(string, int)> Folders(SchemaObjectKind kind, DatabasePlatformKind platform) =>
            TableItemGroupNodeViewModel.Group(items, kind, platform)
                .Select(group => (TableItemGroupNodeViewModel.TitleOf(group.Kind), group.Items.Count));

        Folders(SchemaObjectKind.Table, DatabasePlatformKind.SqlServer).Should().Equal(("Indexes", 1), ("Keys", 0), ("Constraints", 0));
        Folders(SchemaObjectKind.Table, DatabasePlatformKind.Sqlite).Should().Equal(("Indexes", 1), ("Keys", 0));
        Folders(SchemaObjectKind.Table, DatabasePlatformKind.CloudflareD1).Should().Equal(("Indexes", 1), ("Keys", 0));
        Folders(SchemaObjectKind.View, DatabasePlatformKind.SqlServer).Should().Equal(("Indexes", 1));
    }
}
