using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Formatting;
using DataUi.Core.Plans;
using DataUi.Core.Schema;

namespace DataUi.Tests;

public sealed class PlanAnalysisTests
{
    [Fact]
    public void Statements_split_at_semicolons_outside_strings_and_comments_and_drop_comment_only_ones()
    {
        const string sql = """
            -- leading comment
            SELECT 'a;b' AS x; /* ; */
            SELECT $$ ; $$;
            -- trailing comment only
            """;

        // The source file's line endings depend on the checkout, so compare with \n line breaks.
        SqlStatements.Split(sql, DatabasePlatformKind.PostgreSql).Select(statement => statement.ReplaceLineEndings("\n")).Should().Equal(
            "-- leading comment\nSELECT 'a;b' AS x",
            "/* ; */\nSELECT $$ ; $$");
    }

    [Fact]
    public void SQL_Server_splits_only_at_GO_lines_because_batches_run_whole()
    {
        const string sql = "SELECT 1; SELECT 2\nGO\nSELECT [go]\ngo";

        SqlStatements.Split(sql, DatabasePlatformKind.SqlServer).Should().Equal("SELECT 1; SELECT 2", "SELECT [go]");
    }

    [Theory]
    [InlineData("SELECT * FROM orders", false)]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x", false)]
    [InlineData("update orders set total = 0", true)]
    [InlineData("WITH x AS (SELECT 1) DELETE FROM orders", true)]
    [InlineData("SELECT * INTO #copy FROM orders", true)]
    [InlineData("EXEC dbo.usp_Load", true)]
    [InlineData("SELECT 'DELETE' AS word", false)]
    public void Statements_that_change_data_are_recognised(string sql, bool changes) =>
        SqlStatements.ChangesData(sql, DatabasePlatformKind.SqlServer).Should().Be(changes);

    private static ExecutionPlan Plan(PlanNode root, PlanMode mode = PlanMode.Estimated, Action<PlanStatement>? configure = null)
    {
        ExecutionPlan.Number(root);
        var statement = new PlanStatement { Text = "SELECT …", Root = root };
        configure?.Invoke(statement);
        return new ExecutionPlan { Mode = mode, Format = PlanFormat.SqlServerXml, Statements = [statement], Raw = "<ShowPlanXML />" };
    }

    private static PlanNode Node(string op, double cost, params PlanNode[] children)
    {
        var node = new PlanNode { Operator = op, EstimatedCost = cost };
        node.Children.AddRange(children);
        return node;
    }

    [Fact]
    public void Scans_that_filter_wrap_columns_in_functions_or_use_leading_wildcards_are_reported()
    {
        var scan = new PlanNode
        {
            Operator = "Clustered Index Scan", Access = PlanAccess.Scan, Schema = "dbo", Table = "Orders", EstimatedCost = 9,
            Predicate = "datepart(year,[shop].[dbo].[Orders].[PlacedAt])=(2026) AND [shop].[dbo].[Orders].[Note] like N'%gift%'",
        };
        var findings = PlanAnalyzer.Analyse(Plan(Node("Sort", 10, scan)));

        findings.Select(finding => finding.Title).Should().Contain([
            "Clustered Index Scan on dbo.Orders reads every row",
            "Function on a column in Clustered Index Scan on dbo.Orders",
            "LIKE with a leading wildcard in Clustered Index Scan on dbo.Orders",
            "Clustered Index Scan on dbo.Orders is 90% of the estimated cost",
        ]);
        findings.Should().OnlyContain(finding => finding.StatementIndex == 0);
        findings.Single(finding => finding.Title.StartsWith("Function", StringComparison.Ordinal)).NodeId.Should().Be(scan.Id);
    }

    [Fact]
    public void Engine_warnings_missing_indexes_and_repeated_lookups_become_findings_most_severe_first()
    {
        var lookup = new PlanNode { Operator = "Key Lookup", Access = PlanAccess.Lookup, Table = "Orders", EstimatedCost = 1, EstimatedExecutions = 5_000 };
        var seek = new PlanNode { Operator = "Index Seek", Access = PlanAccess.Seek, Table = "Orders", EstimatedCost = 1 };
        var join = Node("Nested Loops", 3, seek, lookup);
        var plan = Plan(join, configure: statement =>
        {
            statement.Warnings.Add(new PlanWarning(PlanWarningKind.ImplicitConversion, "CONVERT_IMPLICIT(nvarchar(20),[Orders].[Code],0) affects seek"));
            statement.MissingIndexes.Add(new MissingIndex("dbo", "Orders", ["[CustomerId]"], [], ["[Total]"], 81.5));
        });

        var findings = PlanAnalyzer.Analyse(plan);

        findings[0].Severity.Should().Be(PlanFindingSeverity.High);
        findings.Select(finding => finding.Title).Should().Contain([
            "Implicit conversion",
            "Missing index on dbo.Orders (estimated 82% improvement)",
            "Key Lookup on Orders runs 5,000 times",
        ]);
        findings.Single(finding => finding.Title.StartsWith("Missing", StringComparison.Ordinal)).Detail
            .Should().Contain("CREATE INDEX IX_Orders_CustomerId ON dbo.Orders ([CustomerId]) INCLUDE ([Total]);");
    }

    [Fact]
    public void A_bad_row_estimate_is_reported_where_it_starts_not_on_every_operator_above()
    {
        var scan = new PlanNode { Operator = "Seq Scan", Access = PlanAccess.Scan, Table = "orders", EstimatedRows = 10, ActualRows = 50_000, ActualExecutions = 1 };
        var hash = new PlanNode { Operator = "Hash", EstimatedRows = 10, ActualRows = 50_000, ActualExecutions = 1 };
        hash.Children.Add(scan);

        var findings = PlanAnalyzer.Analyse(Plan(hash, PlanMode.Actual));

        findings.Where(finding => finding.Title.Contains("estimated", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Title.Should().Be("Seq Scan on orders estimated 10 rows but returned 50,000");
    }

    [Fact]
    public void PostgreSQL_varchar_to_text_casts_are_free_but_other_column_casts_are_flagged()
    {
        var free = new PlanNode { Operator = "Seq Scan", Access = PlanAccess.Scan, Table = "t", Predicate = "((name)::text = 'x'::text)" };
        var costly = new PlanNode { Operator = "Seq Scan", Access = PlanAccess.Scan, Table = "u", Predicate = "((code)::integer = 5)" };

        PlanAnalyzer.Analyse(Plan(free)).Should().NotContain(finding => finding.Title.StartsWith("Column converted", StringComparison.Ordinal));
        PlanAnalyzer.Analyse(Plan(costly)).Should().Contain(finding => finding.Title == "Column converted to compare it in Seq Scan on u");
    }

    [Fact]
    public void Stale_and_never_updated_statistics_are_reported_but_unknown_update_times_are_not()
    {
        var plan = Plan(new PlanNode { Operator = "Table Scan", Access = PlanAccess.Scan, Table = "Orders" });
        TableStatistics[] statistics =
        [
            new("dbo", "Orders", 100_000, [
                new StatisticsEntry("IX_Orders_Customer", "CustomerId", new DateTimeOffset(2026, 1, 2, 3, 4, 0, TimeSpan.Zero), 100_000, 30_000, 45_000),
                new StatisticsEntry("_WA_Sys_Note", "Note", null, null, null, null),
            ]),
            new(null, "lines", 5_000, [new StatisticsEntry("PRIMARY", "id", null, null, null, null, UpdateTimeKnown: false)]),
        ];

        var titles = PlanAnalyzer.Analyse(plan, statistics).Select(finding => finding.Title).ToList();

        titles.Should().Contain("Statistics IX_Orders_Customer on dbo.Orders may be stale");
        titles.Should().Contain("Statistics _WA_Sys_Note on dbo.Orders have never been updated");
        titles.Should().NotContain(title => title.Contains("PRIMARY", StringComparison.Ordinal));
    }

    [Fact]
    public void The_AI_brief_holds_the_query_unredacted_findings_tables_operators_and_the_raw_plan()
    {
        var scan = new PlanNode { Operator = "Table Scan", Access = PlanAccess.Scan, Schema = "dbo", Table = "Orders", EstimatedCost = 1, EstimatedRows = 42 };
        ExecutionPlan.Number(scan);
        var plan = new ExecutionPlan
        {
            Mode = PlanMode.Actual,
            Format = PlanFormat.SqlServerXml,
            Statements = [new PlanStatement { Text = "SELECT * FROM dbo.Orders WHERE Email = 'someone@example.test'", Root = scan }],
            Raw = "<ShowPlanXML>```</ShowPlanXML>",
        };
        var tables = new[]
        {
            new PlanTableContext("dbo", "Orders", "CREATE TABLE dbo.Orders (Id int);",
                new TableStatistics("dbo", "Orders", 42, [new StatisticsEntry("PK_Orders", "Id", null, 42, 42, 0)])),
        };

        var brief = PlanReport.Build(
            plan, new PlanSource("SQL Server / Azure SQL", "16.0", "shop", new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero)),
            PlanAnalyzer.Analyse(plan), tables);

        brief.Should().StartWith("# Query plan review\n")
            .And.Contain("- Platform: SQL Server / Azure SQL 16.0")
            .And.Contain("actual (the statement was run)")
            .And.Contain("'someone@example.test'")
            .And.Contain("### dbo.Orders")
            .And.Contain("- Statistics PK_Orders (Id): never updated, 42 rows, 42 sampled, 0 modified since")
            .And.Contain("CREATE TABLE dbo.Orders (Id int);")
            .And.Contain("Table Scan on dbo.Orders | cost 100% | est 42 rows")
            .And.Contain("````xml\n<ShowPlanXML>```</ShowPlanXML>\n````");
    }

    [Fact]
    public void Plan_tables_resolve_aliases_against_the_schema()
    {
        var scan = new PlanNode { Operator = "Table scan", Access = PlanAccess.Scan, Table = "o" };
        ExecutionPlan.Number(scan);
        var plan = new ExecutionPlan
        {
            Mode = PlanMode.Estimated, Format = PlanFormat.MySqlTree, Raw = string.Empty,
            Statements = [new PlanStatement { Text = "SELECT * FROM `orders` AS o", Root = scan }],
        };
        var schema = new DatabaseSchema("shop", [new SchemaObject(null, "orders", SchemaObjectKind.Table, [])], DateTimeOffset.Now);

        PlanTables.Resolve(plan, schema).Should().ContainSingle().Which.Name.Should().Be("orders");
    }
}
