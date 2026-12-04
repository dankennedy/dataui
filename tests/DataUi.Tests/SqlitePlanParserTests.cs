using AwesomeAssertions;
using DataUi.Core.Plans;
using Microsoft.Data.Sqlite;

namespace DataUi.Tests;

public sealed class SqlitePlanParserTests
{
    [Fact]
    public void Rows_build_a_tree_with_access_paths_and_a_warning_for_a_temporary_sort()
    {
        IReadOnlyList<(int, int, string)> rows =
        [
            (3, 0, "SCAN o"),
            (5, 0, "SEARCH c USING INTEGER PRIMARY KEY (rowid=?)"),
            (8, 0, "SEARCH n USING COVERING INDEX ix_note_customer (customer_id=?)"),
            (12, 0, "USE TEMP B-TREE FOR ORDER BY"),
            (14, 3, "SCAN TABLE legacy"),
        ];

        var plan = SqlitePlanParser.Parse([("SELECT ...", rows)]);

        (plan.Mode, plan.Format).Should().Be((PlanMode.Estimated, PlanFormat.SqliteQueryPlan));
        plan.Raw.Should().Contain("3|0|SCAN o").And.Contain("12|0|USE TEMP B-TREE FOR ORDER BY");
        var root = plan.Statements.Single().Root!;
        root.Operator.Should().Be("QUERY PLAN");
        root.Children.Select(node => (node.Operator, node.Access, node.Table, node.Index, node.IndexCondition)).Should().Equal(
            ("SCAN o", PlanAccess.Scan, "o", null, null),
            ("SEARCH c USING INTEGER PRIMARY KEY (rowid=?)", PlanAccess.Seek, "c", null, "rowid=?"),
            ("SEARCH n USING COVERING INDEX ix_note_customer (customer_id=?)", PlanAccess.Seek, "n", "ix_note_customer", "customer_id=?"),
            ("USE TEMP B-TREE FOR ORDER BY", PlanAccess.None, null, null, null));
        root.Children[0].Children.Single().Table.Should().Be("legacy");
        root.Children[3].Warnings.Should().ContainSingle().Which.Kind.Should().Be(PlanWarningKind.Other);
        root.SelfAndDescendants().Select(node => node.Id).Should().Equal(0, 1, 2, 3, 4, 5);
    }

    [Fact]
    public async Task A_real_query_plan_from_SQLite_parses()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE customer (customer_id INTEGER PRIMARY KEY, name TEXT NOT NULL);
                CREATE TABLE orders (order_id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL, total REAL NOT NULL);
                CREATE INDEX ix_orders_customer ON orders (customer_id);
                """;
            await create.ExecuteNonQueryAsync();
        }

        const string sql = "SELECT c.name, o.total FROM customer c JOIN orders o ON o.customer_id = c.customer_id WHERE c.name LIKE 'A%' ORDER BY o.total";
        var rows = new List<(int, int, string)>();
        await using (var explain = connection.CreateCommand())
        {
            explain.CommandText = "EXPLAIN QUERY PLAN " + sql;
            await using var reader = await explain.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetString(3)));
            }
        }

        var plan = SqlitePlanParser.Parse([(sql, rows)]);

        var nodes = plan.Statements.Single().Nodes.ToList();
        // The join order is the planner's choice, so check each access matches what SQLite said.
        nodes.Where(node => node.Table is not null).Select(node => node.Table).Should().BeEquivalentTo(["c", "o"]);
        nodes.Where(node => node.Table is not null).Should().OnlyContain(node =>
            node.Access == (node.Operator.StartsWith("SEARCH", StringComparison.Ordinal) ? PlanAccess.Seek : PlanAccess.Scan));
        nodes.Should().Contain(node => node.Operator.StartsWith("USE TEMP B-TREE", StringComparison.Ordinal) && node.Warnings.Count == 1);
    }
}
