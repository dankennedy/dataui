using AwesomeAssertions;
using DataUi.Core.Plans;

namespace DataUi.Tests;

public sealed class PostgreSqlPlanParserTests
{
    private const string EstimatedJson = """
        [
          {
            "Plan": {
              "Node Type": "Nested Loop",
              "Parallel Aware": false,
              "Join Type": "Inner",
              "Startup Cost": 0.29,
              "Total Cost": 120.75,
              "Plan Rows": 12,
              "Plan Width": 40,
              "Plans": [
                {
                  "Node Type": "Seq Scan",
                  "Parent Relationship": "Outer",
                  "Relation Name": "orders",
                  "Alias": "o",
                  "Startup Cost": 0.00,
                  "Total Cost": 25.00,
                  "Plan Rows": 12,
                  "Plan Width": 16,
                  "Filter": "(total > '100'::numeric)"
                },
                {
                  "Node Type": "Index Scan",
                  "Parent Relationship": "Inner",
                  "Scan Direction": "Forward",
                  "Index Name": "customer_pkey",
                  "Relation Name": "customer",
                  "Alias": "c",
                  "Startup Cost": 0.29,
                  "Total Cost": 7.97,
                  "Plan Rows": 1,
                  "Plan Width": 24,
                  "Index Cond": "(customer_id = o.customer_id)"
                }
              ]
            }
          }
        ]
        """;

    private const string AnalyzedJson = """
        [
          {
            "Plan": {
              "Node Type": "Sort",
              "Startup Cost": 1500.10,
              "Total Cost": 1525.10,
              "Plan Rows": 10000,
              "Actual Startup Time": 40.1,
              "Actual Total Time": 52.5,
              "Actual Rows": 9000,
              "Actual Loops": 1,
              "Sort Key": ["o.total DESC", "o.order_id"],
              "Sort Method": "external merge",
              "Sort Space Used": 4096,
              "Sort Space Type": "Disk",
              "Shared Hit Blocks": 10,
              "Shared Read Blocks": 200,
              "Temp Read Blocks": 512,
              "Temp Written Blocks": 514,
              "Plans": [
                {
                  "Node Type": "Nested Loop",
                  "Parent Relationship": "Outer",
                  "Join Type": "Inner",
                  "Total Cost": 900.0,
                  "Plan Rows": 10000,
                  "Actual Total Time": 30.0,
                  "Actual Rows": 9000,
                  "Actual Loops": 1,
                  "Plans": [
                    {
                      "Node Type": "Seq Scan",
                      "Parent Relationship": "Outer",
                      "Relation Name": "customer",
                      "Total Cost": 20.0,
                      "Plan Rows": 30,
                      "Actual Total Time": 0.5,
                      "Actual Rows": 30,
                      "Actual Loops": 1
                    },
                    {
                      "Node Type": "Index Scan",
                      "Parent Relationship": "Inner",
                      "Index Name": "ix_orders_customer",
                      "Relation Name": "orders",
                      "Total Cost": 29.0,
                      "Plan Rows": 5,
                      "Actual Total Time": 0.9,
                      "Actual Rows": 300,
                      "Actual Loops": 30,
                      "Index Cond": "(customer_id = customer.customer_id)",
                      "Filter": "(status <> 'void'::text)",
                      "Rows Removed by Filter": 4
                    }
                  ]
                }
              ]
            },
            "Planning Time": 0.25,
            "Triggers": [],
            "Execution Time": 53.7
          }
        ]
        """;

    [Fact]
    public void An_estimated_plan_maps_operators_tables_conditions_and_costs()
    {
        var plan = PostgreSqlPlanParser.Parse([("SELECT *\nFROM orders o JOIN customer c USING (customer_id)", EstimatedJson)], PlanMode.Estimated);

        plan.Format.Should().Be(PlanFormat.PostgreSqlJson);
        plan.Mode.Should().Be(PlanMode.Estimated);
        plan.Raw.Should().StartWith("-- SELECT *\n".ReplaceLineEndings()).And.Contain("\"Node Type\": \"Nested Loop\"");
        var statement = plan.Statements.Should().ContainSingle().Subject;
        statement.ExecutionTimeMs.Should().BeNull();
        var root = statement.Root!;
        (root.Id, root.Operator, root.Detail, root.EstimatedCost, root.EstimatedRows).Should().Be((0, "Nested Loop", "Inner join", 120.75, 12d));
        root.ActualRows.Should().BeNull();

        var scan = root.Children[0];
        (scan.Id, scan.Access, scan.Table, scan.Predicate, scan.Properties["Parent Relationship"])
            .Should().Be((1, PlanAccess.Scan, "orders", "(total > '100'::numeric)", "Outer"));
        var seek = root.Children[1];
        (seek.Id, seek.Access, seek.Table, seek.Index, seek.IndexCondition, seek.Detail)
            .Should().Be((2, PlanAccess.Seek, "customer", "customer_pkey", "(customer_id = o.customer_id)", null));
        root.OwnCost.Should().BeApproximately(120.75 - 25 - 7.97, 1e-9);
        plan.Tables.Should().Equal((null, "orders"), (null, "customer"));
    }

    [Fact]
    public void An_analysed_plan_totals_actuals_over_loops_and_flags_a_sort_that_spilled()
    {
        var plan = PostgreSqlPlanParser.Parse([("SELECT ... ORDER BY total DESC", AnalyzedJson)], PlanMode.Actual);

        var statement = plan.Statements.Single();
        (statement.PlanningTimeMs, statement.ExecutionTimeMs).Should().Be((0.25, 53.7));
        var sort = statement.Root!;
        sort.Detail.Should().Be("by o.total DESC, o.order_id");
        sort.Warnings.Should().ContainSingle().Which.Kind.Should().Be(PlanWarningKind.Spill);
        sort.Warnings[0].Message.Should().Contain("external merge").And.Contain("4,096 kB");
        sort.Properties.Should().Contain("Temp Written Blocks", "514").And.Contain("Sort Space Type", "Disk");

        var inner = sort.Children[0].Children[1];
        (inner.ActualExecutions, inner.ActualRows, inner.ActualTimeMs, inner.RowsRemovedByFilter)
            .Should().Be((30d, 9000d, 27d, 120d));
        (inner.EstimatedRows, inner.Predicate).Should().Be((5d, "(status <> 'void'::text)"));
    }

    [Fact]
    public void Hash_batches_beyond_one_are_a_spill()
    {
        const string json = """
            [{"Plan": {"Node Type": "Hash", "Total Cost": 10, "Plan Rows": 100, "Actual Rows": 100000, "Actual Loops": 1,
              "Hash Buckets": 65536, "Hash Batches": 4, "Original Hash Batches": 1, "Peak Memory Usage": 4097}}]
            """;

        var node = PostgreSqlPlanParser.Parse([("SELECT 1", json)], PlanMode.Actual).Statements[0].Root!;

        node.Warnings.Should().ContainSingle().Which.Message.Should().Contain("4 batches");
        node.Properties.Should().Contain("Peak Memory Usage", "4097");
    }
}
