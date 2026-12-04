using AwesomeAssertions;
using DataUi.Core.Plans;

namespace DataUi.Tests;

public sealed class MySqlPlanParserTests
{
    private const string EstimatedTree = """
        -> Nested loop inner join  (cost=4.75 rows=3.33)
            -> Filter: (o.total > 100)  (cost=1.25 rows=3.33)
                -> Table scan on o  (cost=1.25 rows=10)
            -> Single-row index lookup on c using PRIMARY (customer_id=o.customer_id)  (cost=0.283 rows=1)
        """;

    private const string AnalyzedTree = """
        -> Sort: o.total DESC  (actual time=0.31..0.32 rows=3 loops=1)
            -> Nested loop inner join  (cost=4.75 rows=3.33) (actual time=0.05..0.2 rows=3 loops=1)
                -> Filter: (o.total > 100)  (cost=1.25 rows=3.33) (actual time=0.03..0.05 rows=3 loops=1)
                    -> Table scan on o  (cost=1.25 rows=10) (actual time=0.0255..0.0396 rows=10 loops=1)
                -> Single-row index lookup on c using PRIMARY (customer_id=o.customer_id)  (cost=0.283 rows=1) (actual time=0.004..0.005 rows=1 loops=3)
                -> Index range scan on n using ix_note_customer over (customer_id < 5)  (cost=0.71 rows=2) (never executed)
        """;

    [Fact]
    public void An_estimated_tree_maps_operators_tables_indexes_and_filters()
    {
        var plan = MySqlPlanParser.Parse([("SELECT * FROM orders o JOIN customer c ON c.customer_id = o.customer_id WHERE o.total > 100", EstimatedTree)], PlanMode.Estimated);

        plan.Format.Should().Be(PlanFormat.MySqlTree);
        plan.Raw.Should().StartWith("-- SELECT * FROM orders o").And.Contain("-> Table scan on o");
        var root = plan.Statements.Single().Root!;
        (root.Operator, root.EstimatedCost, root.EstimatedRows, root.ActualRows).Should().Be(("Nested loop inner join", 4.75, 3.33, (double?)null));

        var filter = root.Children[0];
        (filter.Id, filter.Operator, filter.Predicate).Should().Be((1, "Filter", "(o.total > 100)"));
        var scan = filter.Children.Single();
        (scan.Id, scan.Operator, scan.Access, scan.Table, scan.EstimatedRows).Should().Be((2, "Table scan", PlanAccess.Scan, "o", 10d));

        var lookup = root.Children[1];
        (lookup.Id, lookup.Operator, lookup.Access, lookup.Table, lookup.Index, lookup.IndexCondition)
            .Should().Be((3, "Single-row index lookup", PlanAccess.Seek, "c", "PRIMARY", "(customer_id=o.customer_id)"));
    }

    [Fact]
    public void An_analysed_tree_totals_actuals_over_loops_and_marks_operators_that_never_ran()
    {
        var plan = MySqlPlanParser.Parse([("SELECT ...", AnalyzedTree)], PlanMode.Actual);

        var sort = plan.Statements.Single().Root!;
        (sort.Operator, sort.Detail, sort.EstimatedCost, sort.ActualRows, sort.ActualTimeMs).Should().Be(("Sort", "o.total DESC", (double?)null, 3d, 0.32));

        var join = sort.Children.Single();
        join.Children.Select(child => child.Operator).Should().Equal("Filter", "Single-row index lookup", "Index range scan");
        var filter = join.Children[0];
        (filter.ActualRows, filter.RowsRemovedByFilter).Should().Be((3d, 7d));

        var lookup = join.Children[1];
        (lookup.ActualExecutions, lookup.ActualRows, lookup.ActualTimeMs).Should().Be((3d, 3d, 0.015));

        var never = join.Children[2];
        (never.Access, never.Table, never.Index, never.IndexCondition, never.ActualExecutions, never.ActualRows)
            .Should().Be((PlanAccess.Seek, "n", "ix_note_customer", "over (customer_id < 5)", 0d, 0d));
        never.Properties.Should().ContainKey("Never executed");
        plan.Tables.Should().Equal((null, "o"), (null, "c"), (null, "n"));
    }

    [Fact]
    public void Several_top_level_operators_hang_under_one_root()
    {
        const string tree = """
            -> Table scan on a  (cost=1 rows=1)
            -> Table scan on b  (cost=1 rows=1)
            """;

        var root = MySqlPlanParser.Parse([("SELECT 1", tree)], PlanMode.Estimated).Statements[0].Root!;

        root.Operator.Should().Be("QUERY PLAN");
        root.Children.Select(child => child.Table).Should().Equal("a", "b");
    }
}
