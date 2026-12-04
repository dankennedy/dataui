using System.Globalization;
using System.Text;

namespace DataUi.Core.Plans;

/// <summary>A table the plan reads: its DDL (with indexes) and statistics, when they could be read.</summary>
public sealed record PlanTableContext(string? Schema, string Table, string? Ddl, TableStatistics? Statistics)
{
    public string QualifiedName => Schema is null ? Table : $"{Schema}.{Table}";
}

/// <summary>Where a plan came from, for the report's header.</summary>
public sealed record PlanSource(string Platform, string? ServerVersion, string? Database, DateTimeOffset CapturedAt);

/// <summary>
/// Builds a self-contained Markdown brief for an AI assistant: what to do, the environment, the
/// query, the checks' findings, the tables with their DDL and statistics, a readable operator tree
/// and the engine's raw plan. Nothing is redacted: query text and parameter values go as they are,
/// because the reader needs them to reason about the plan.
/// </summary>
public static class PlanReport
{
    public static string Build(ExecutionPlan plan, PlanSource source, IReadOnlyList<PlanFinding> findings, IReadOnlyList<PlanTableContext> tables)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(tables);
        var text = new StringBuilder();
        var mode = plan.Mode == PlanMode.Actual ? "actual" : "estimated";
        Line(text, "# Query plan review");
        Line(text);
        Line(text, $"Review this {source.Platform} {mode} execution plan. Identify the most expensive operations and the causes "
            + "(missing or unsuitable indexes, predicates that cannot use an index, data type mismatches, bad row estimates, "
            + "stale statistics, spills, lookups), then suggest concrete improvements: index definitions, query rewrites, "
            + "statistics maintenance. Give the SQL for each change and explain why it helps. Say what further information "
            + "would settle anything uncertain.");
        Line(text);

        Line(text, "## Environment");
        Line(text);
        Line(text, $"- Platform: {source.Platform}{(source.ServerVersion is null ? string.Empty : $" {source.ServerVersion}")}");
        if (source.Database is not null)
        {
            Line(text, $"- Database: {source.Database}");
        }

        Line(text, $"- Plan: {mode}{(plan.Mode == PlanMode.Actual ? " (the statement was run)" : " (not run)")}, captured {source.CapturedAt:yyyy-MM-dd HH:mm}");
        Line(text);

        Line(text, "## Query");
        Line(text);
        Fence(text, "sql", string.Join("\n\n", plan.Statements.Select(statement => statement.Text)));

        Line(text, "## Findings from automated checks");
        Line(text);
        if (findings.Count == 0)
        {
            Line(text, "None.");
        }

        foreach (var finding in findings)
        {
            var statement = plan.Statements.Count > 1 ? $" (statement {finding.StatementIndex + 1})" : string.Empty;
            Line(text, $"- **{finding.Severity}**{statement}: {finding.Title}. {finding.Detail}");
        }

        Line(text);

        Line(text, "## Operators");
        Line(text);
        Line(text, "Cost is the operator's own share of its statement's estimated cost. Rows are estimated per execution, actual in total.");
        Line(text);
        for (var index = 0; index < plan.Statements.Count; index++)
        {
            var statement = plan.Statements[index];
            if (plan.Statements.Count > 1)
            {
                Line(text, $"Statement {index + 1}:");
                Line(text);
            }

            var tree = new StringBuilder();
            foreach (var (node, depth) in Flatten(statement))
            {
                tree.Append(' ', depth * 2).Append(Summarise(node, statement.TotalCost)).Append('\n');
            }

            Fence(text, "text", tree.Length == 0 ? "(no operators)" : tree.ToString().TrimEnd());
            var timings = new List<string>();
            if (statement.PlanningTimeMs is { } planning)
            {
                timings.Add(Format($"planning {planning:N1} ms"));
            }

            if (statement.ExecutionTimeMs is { } execution)
            {
                timings.Add(Format($"execution {execution:N1} ms"));
            }

            timings.AddRange(statement.Properties.Select(property => $"{property.Key}: {property.Value}"));
            if (timings.Count > 0)
            {
                Line(text, string.Join("; ", timings));
                Line(text);
            }
        }

        if (tables.Count > 0)
        {
            Line(text, "## Tables");
            Line(text);
            foreach (var table in tables)
            {
                Line(text, $"### {table.QualifiedName}");
                Line(text);
                if (table.Statistics is { } statistics)
                {
                    if (statistics.Rows is { } rows)
                    {
                        Line(text, Format($"Rows: {rows:N0}"));
                        Line(text);
                    }

                    foreach (var entry in statistics.Entries)
                    {
                        Line(text, $"- Statistics {entry.Name}{(entry.Columns is null ? string.Empty : $" ({entry.Columns})")}: {DescribeStatistics(entry)}");
                    }

                    if (statistics.Entries.Count > 0)
                    {
                        Line(text);
                    }
                }

                Fence(text, "sql", table.Ddl ?? "-- DDL not available");
            }
        }

        Line(text, "## Raw plan");
        Line(text);
        Fence(text, plan.Format switch
        {
            PlanFormat.SqlServerXml => "xml",
            PlanFormat.PostgreSqlJson => "json",
            _ => "text",
        }, plan.Raw);
        return text.ToString();
    }

    /// <summary>The operators of a statement in display order with their depth.</summary>
    public static IEnumerable<(PlanNode Node, int Depth)> Flatten(PlanStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        return statement.Root is null ? [] : Walk(statement.Root, 0);

        static IEnumerable<(PlanNode, int)> Walk(PlanNode node, int depth) =>
            node.Children.SelectMany(child => Walk(child, depth + 1)).Prepend((node, depth));
    }

    /// <summary>One line describing an operator: name, object, cost share, rows, time and conditions.</summary>
    public static string Summarise(PlanNode node, double? statementCost)
    {
        ArgumentNullException.ThrowIfNull(node);
        var parts = new List<string> { node.Detail is null ? PlanAnalyzer.Describe(node) : $"{PlanAnalyzer.Describe(node)} ({node.Detail})" };
        if (node.Index is not null)
        {
            parts.Add($"index {node.Index}");
        }

        if (statementCost is > 0 && node.OwnCost is { } own)
        {
            parts.Add(Format($"cost {own / statementCost.Value * 100:0}%"));
        }

        if (node.EstimatedRows is { } estimated)
        {
            parts.Add(Format($"est {estimated:N0} rows{(node.EstimatedExecutions is > 1 and var executions ? Format($" x {executions:N0}") : string.Empty)}"));
        }

        if (node.ActualRows is { } actual)
        {
            parts.Add(Format($"actual {actual:N0} rows{(node.ActualExecutions is { } loops ? Format($" in {loops:N0} executions") : string.Empty)}"));
        }

        if (node.ActualTimeMs is { } time)
        {
            parts.Add(Format($"{time:N1} ms"));
        }

        if (node.IndexCondition is not null)
        {
            parts.Add($"seek: {node.IndexCondition}");
        }

        if (node.Predicate is not null)
        {
            parts.Add($"filter: {node.Predicate}");
        }

        if (node.RowsRemovedByFilter is { } removed)
        {
            parts.Add(Format($"{removed:N0} rows removed by filter"));
        }

        parts.AddRange(node.Warnings.Select(warning => $"WARNING {warning.Kind}: {warning.Message}"));
        parts.AddRange(node.Properties.Select(property => $"{property.Key}: {property.Value}"));
        return string.Join(" | ", parts);
    }

    private static string DescribeStatistics(StatisticsEntry entry)
    {
        var parts = new List<string>
        {
            entry.LastUpdated is { } at ? Format($"updated {at:yyyy-MM-dd HH:mm}") : entry.UpdateTimeKnown ? "never updated" : "update time unknown",
        };
        if (entry.Rows is { } rows)
        {
            parts.Add(Format($"{rows:N0} rows"));
        }

        if (entry.RowsSampled is { } sampled)
        {
            parts.Add(Format($"{sampled:N0} sampled"));
        }

        if (entry.Modifications is { } changed)
        {
            parts.Add(Format($"{changed:N0} modified since"));
        }

        return string.Join(", ", parts);
    }

    private static string Format(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static void Line(StringBuilder text, string line = "") => text.Append(line).Append('\n');

    private static void Line(StringBuilder text, FormattableString line) => Line(text, Format(line));

    // A fence longer than any backtick run inside, so plans and DDL containing ``` stay intact.
    private static void Fence(StringBuilder text, string language, string body)
    {
        var longest = 0;
        var run = 0;
        foreach (var character in body)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', Math.Max(3, longest + 1));
        Line(text, fence + language);
        Line(text, body.TrimEnd());
        Line(text, fence);
        Line(text);
    }
}
