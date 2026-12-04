using AwesomeAssertions;
using DataUi.Core.Plans;

namespace DataUi.Tests;

public sealed class PlanComparisonTests
{
    private static ExecutionPlan Plan(PlanMode mode, PlanFormat format, params PlanNode[] roots)
    {
        var statements = roots.Select(root =>
        {
            ExecutionPlan.Number(root);
            return new PlanStatement { Text = "SELECT * FROM dbo.Orders WHERE CustomerId = 7", Root = root };
        }).ToList();
        return new ExecutionPlan { Mode = mode, Format = format, Statements = statements, Raw = "raw" };
    }

    private static PlanNode Scan(double cost, double? reads = null, double? time = null)
    {
        var node = new PlanNode
        {
            Operator = "Clustered Index Scan", Access = PlanAccess.Scan, Schema = "dbo", Table = "Orders", Index = "PK_Orders",
            EstimatedCost = cost, ActualRows = time is null ? null : 3, RowsRemovedByFilter = time is null ? null : 99_997, ActualTimeMs = time,
            Predicate = "[CustomerId]=(7)",
        };
        if (reads is { } value)
        {
            node.Properties["ActualLogicalReads"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return node;
    }

    private static PlanNode Seek(double cost, double? reads = null, double? time = null)
    {
        var node = new PlanNode
        {
            Operator = "Index Seek", Access = PlanAccess.Seek, Schema = "dbo", Table = "Orders", Index = "IX_Orders_CustomerId",
            EstimatedCost = cost, ActualRows = time is null ? null : 3, ActualTimeMs = time,
        };
        if (reads is { } value)
        {
            node.Properties["ActualLogicalReads"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return node;
    }

    [Fact]
    public void Adding_an_index_shows_as_better_by_time_with_reads_rows_and_the_table_now_sought()
    {
        var before = Plan(PlanMode.Actual, PlanFormat.SqlServerXml, Scan(12.5, reads: 1_200, time: 80));
        var after = Plan(PlanMode.Actual, PlanFormat.SqlServerXml, Seek(0.0066, reads: 3, time: 0.4));
        var beforeFindings = PlanAnalyzer.Analyse(before);

        var comparison = PlanComparison.Compare(before, beforeFindings, after, PlanAnalyzer.Analyse(after));

        comparison.Verdict.Should().Be(PlanVerdict.Better);
        comparison.Headline.Should().Be("Better: elapsed time down 100% (80 → 0.4)");
        comparison.Metrics.Single(metric => metric.Name == "Pages read").Should().Be(new MetricChange("Pages read", 1_200, 3));
        comparison.Metrics.Single(metric => metric.Name == "Rows read").Change.Should().BeApproximately(-0.99997, 0.00001);
        comparison.Tables.Should().ContainSingle().Which.Should().Be(
            new TableAccessChange("dbo.Orders", "Scan (PK_Orders)", "Seek (IX_Orders_CustomerId)", PlanVerdict.Better));
        comparison.ResolvedFindings.Select(finding => finding.Title).Should().Contain("Clustered Index Scan on dbo.Orders reads every row and discards 99,997 rows");
        comparison.NewFindings.Should().BeEmpty();
    }

    [Fact]
    public void A_small_change_is_similar_and_a_rise_is_worse()
    {
        var baseline = Plan(PlanMode.Estimated, PlanFormat.PostgreSqlJson, Scan(100));

        PlanComparison.Compare(baseline, [], Plan(PlanMode.Estimated, PlanFormat.PostgreSqlJson, Scan(95)), []).Verdict.Should().Be(PlanVerdict.Similar);
        var worse = PlanComparison.Compare(baseline, [], Plan(PlanMode.Estimated, PlanFormat.PostgreSqlJson, Scan(250)), []);
        worse.Verdict.Should().Be(PlanVerdict.Worse);
        worse.Headline.Should().Be("Worse: estimated cost up 150% (100 → 250)");
    }

    [Fact]
    public void Mixed_modes_and_engines_are_flagged_and_fall_back_to_how_tables_are_reached()
    {
        var estimated = Plan(PlanMode.Estimated, PlanFormat.SqliteQueryPlan, Scan(1));
        var actual = Plan(PlanMode.Actual, PlanFormat.MySqlTree, Seek(1, time: 1));

        var comparison = PlanComparison.Compare(estimated, [], actual, []);

        comparison.Notes.Should().HaveCount(2);
        comparison.Metrics.Single(metric => metric.Name == "Estimated cost").Verdict.Should().Be(PlanVerdict.NotComparable);
        comparison.Verdict.Should().Be(PlanVerdict.Better);
        comparison.Headline.Should().Be("Better: dbo.Orders: Scan (PK_Orders) → Seek (IX_Orders_CustomerId)");
    }

    [Fact]
    public void PostgreSQL_pages_read_come_from_the_top_operator_because_its_buffers_include_the_rest()
    {
        var root = new PlanNode { Operator = "Hash Join", EstimatedCost = 10 };
        root.Properties["Shared Hit Blocks"] = "40";
        root.Properties["Shared Read Blocks"] = "2";
        var child = Scan(5);
        child.Properties["Shared Hit Blocks"] = "30";
        root.Children.Add(child);

        PlanMetrics.For(Plan(PlanMode.Actual, PlanFormat.PostgreSqlJson, root)).PagesRead.Should().Be(42);
    }

    [Fact]
    public void The_comparison_brief_asks_whether_the_change_helped_and_nests_both_plans()
    {
        var before = Plan(PlanMode.Estimated, PlanFormat.SqlServerXml, Scan(12.5));
        var after = Plan(PlanMode.Estimated, PlanFormat.SqlServerXml, Seek(0.5));
        var source = new PlanSource("SQL Server / Azure SQL", "16.0", "shop", new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        var comparison = PlanComparison.Compare(before, [], after, []);

        var brief = PlanReport.BuildComparison(
            comparison,
            "console_1 at 10:00",
            PlanReport.Build(before, source, [], [], "Baseline: console_1 at 10:00"),
            "console_2 at 10:05",
            PlanReport.Build(after, source, [], [], "This plan: console_2 at 10:05"));

        brief.Should().StartWith("# Query plan comparison\n")
            .And.Contain("- Verdict: Better: estimated cost down 96% (12.5 → 0.5)")
            .And.Contain("| Estimated cost | 12.5 | 0.5 | -96% |")
            .And.Contain("| dbo.Orders | Scan (PK_Orders) | Seek (IX_Orders_CustomerId) |")
            .And.Contain("## Baseline: console_1 at 10:00\n")
            .And.Contain("### Raw plan")
            .And.Contain("## This plan: console_2 at 10:05\n")
            .And.NotContain("# Query plan review");
    }
}
