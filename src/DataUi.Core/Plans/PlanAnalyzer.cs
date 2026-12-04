using System.Globalization;
using System.Text.RegularExpressions;

namespace DataUi.Core.Plans;

public enum PlanFindingSeverity
{
    High,
    Medium,
    Low,
}

/// <param name="StatementIndex">The statement the finding is about, from 0.</param>
/// <param name="NodeId">The operator it is about, if any (<see cref="PlanNode.Id"/>).</param>
public sealed record PlanFinding(PlanFindingSeverity Severity, string Title, string Detail, int StatementIndex, int? NodeId = null);

/// <summary>Row counts and statistics freshness for a table a plan reads.</summary>
public sealed record TableStatistics(string? Schema, string Table, double? Rows, IReadOnlyList<StatisticsEntry> Entries)
{
    public string QualifiedName => Schema is null ? Table : $"{Schema}.{Table}";
}

/// <summary>
/// One statistics object (SQL Server), index (MySQL) or the table itself (PostgreSQL's
/// table-level analyze). <see cref="Modifications"/> counts rows changed since it was last updated.
/// </summary>
/// <param name="UpdateTimeKnown">False where the engine does not say when statistics were updated (MySQL).</param>
public sealed record StatisticsEntry(
    string Name, string? Columns, DateTimeOffset? LastUpdated, double? Rows, double? RowsSampled, double? Modifications,
    bool UpdateTimeKnown = true);

/// <summary>
/// Rule-based checks over a plan in the common shape, so every engine gets the same advice:
/// engine warnings, missing indexes, expensive operators, filtering scans, predicates that cannot
/// use an index, repeated lookups, bad row estimates, sniffed parameters and stale statistics.
/// Deterministic and offline; an AI review builds on these rather than replacing them.
/// </summary>
public static partial class PlanAnalyzer
{
    // An operator costing at least this share of its statement is worth pointing at.
    private const double ExpensiveShare = 0.25;

    // Estimates this many times off, on at least MinRowsForSkew rows, mislead the optimiser.
    private const double SkewRatio = 10;
    private const double MinRowsForSkew = 1_000;

    /// <summary>Ends the title of a finding that only says how much of the cost an operator takes.</summary>
    public const string CostShareSuffix = " of the estimated cost";

    private const double ManyLookups = 100;
    private const double ManyRowsFiltered = 1_000;

    // Statistics whose table changed by this share since they were updated are likely stale.
    private const double StaleShare = 0.2;

    public static IReadOnlyList<PlanFinding> Analyse(ExecutionPlan plan, IReadOnlyList<TableStatistics>? statistics = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var findings = new List<PlanFinding>();
        for (var index = 0; index < plan.Statements.Count; index++)
        {
            AnalyseStatement(plan.Statements[index], index, findings);
        }

        if (statistics is not null)
        {
            AnalyseStatistics(plan, statistics, findings);
        }

        return [.. findings
            .Distinct()
            .OrderBy(finding => finding.Severity)
            .ThenBy(finding => finding.StatementIndex)
            .ThenBy(finding => finding.NodeId ?? -1)];
    }

    private static void AnalyseStatement(PlanStatement statement, int index, List<PlanFinding> findings)
    {
        foreach (var warning in statement.Warnings)
        {
            findings.Add(FromWarning(warning, index, null, null));
        }

        foreach (var missing in statement.MissingIndexes)
        {
            var impact = missing.Impact is { } value ? string.Create(CultureInfo.InvariantCulture, $" (estimated {value:0}% improvement)") : string.Empty;
            findings.Add(new(
                missing.Impact >= 50 ? PlanFindingSeverity.High : PlanFindingSeverity.Medium,
                $"Missing index on {Name(missing.Schema, missing.Table)}{impact}",
                $"The optimiser suggests: {missing.CreateStatement} Check it against the table's existing indexes before creating it.",
                index));
        }

        var total = statement.TotalCost;
        foreach (var node in statement.Nodes)
        {
            foreach (var warning in node.Warnings)
            {
                findings.Add(FromWarning(warning, index, node, Describe(node)));
            }

            CheckFilteringScan(node, total, index, findings);
            CheckSargability(node, index, findings);
            CheckLookups(node, index, findings);
        }

        if (total is > 0)
        {
            foreach (var node in statement.Nodes
                .Where(node => node.OwnCost / total >= ExpensiveShare)
                .OrderByDescending(node => node.OwnCost)
                .Take(3))
            {
                findings.Add(new(
                    PlanFindingSeverity.Low,
                    string.Create(CultureInfo.InvariantCulture, $"{Describe(node)} is {node.OwnCost / total * 100:0}%{CostShareSuffix}"),
                    "The most expensive operator is where a better index or a rewrite pays off most.",
                    index,
                    node.Id));
            }
        }

        CheckEstimates(statement, index, findings);

        foreach (var parameter in statement.Parameters.Where(parameter =>
            parameter is { CompiledValue: not null, RuntimeValue: not null }
            && !string.Equals(parameter.CompiledValue, parameter.RuntimeValue, StringComparison.Ordinal)))
        {
            findings.Add(new(
                PlanFindingSeverity.Low,
                $"Plan compiled for a different value of {parameter.Name}",
                $"Compiled for {parameter.CompiledValue}, run with {parameter.RuntimeValue}. If the values select very different numbers of rows, the cached plan may suit one and not the other (parameter sniffing).",
                index));
        }
    }

    private static PlanFinding FromWarning(PlanWarning warning, int statementIndex, PlanNode? node, string? where)
    {
        var at = where is null ? string.Empty : $" in {where}";
        return warning.Kind switch
        {
            PlanWarningKind.ImplicitConversion => new(
                PlanFindingSeverity.High,
                $"Implicit conversion{at}",
                $"{warning.Message}. Converting a column to compare it with a value of another type stops an index seek on it; give the parameter, variable or literal the column's type.",
                statementIndex,
                node?.Id),
            PlanWarningKind.Spill => new(
                PlanFindingSeverity.High,
                $"Spilled to disk{at}",
                $"{warning.Message}. The operator ran out of memory and wrote to disk; usually a row estimate far below the real count (check statistics), or a sort an index could provide.",
                statementIndex,
                node?.Id),
            PlanWarningKind.NoJoinPredicate => new(
                PlanFindingSeverity.High,
                $"No join predicate{at}",
                "Every row is joined to every row (a cross product). Check the join conditions.",
                statementIndex,
                node?.Id),
            PlanWarningKind.MissingStatistics => new(
                PlanFindingSeverity.Medium,
                $"No statistics{at}",
                $"{warning.Message}. Without statistics the optimiser guesses row counts.",
                statementIndex,
                node?.Id),
            PlanWarningKind.MemoryGrant => new(PlanFindingSeverity.Medium, $"Memory grant{at}", warning.Message, statementIndex, node?.Id),
            _ => new(PlanFindingSeverity.Low, $"Warning{at}", warning.Message, statementIndex, node?.Id),
        };
    }

    // A scan with its own filter, or a Filter operator directly over a scan (SQL Server when the
    // predicate cannot be pushed into the scan, MySQL always): either way every row is read.
    private static void CheckFilteringScan(PlanNode node, double? total, int index, List<PlanFinding> findings)
    {
        var (scan, predicate, removed, cost) = node switch
        {
            { Access: PlanAccess.Scan, Predicate: { } own, Table: not null } => (node, own, node.RowsRemovedByFilter, node.OwnCost),
            { Access: PlanAccess.None, Predicate: { } filter, Children: [{ Access: PlanAccess.Scan, Predicate: null, Table: not null } child] }
                when node.Operator.Equals("Filter", StringComparison.OrdinalIgnoreCase)
                => (child, filter, node.RowsRemovedByFilter ?? child.RowsRemovedByFilter, node.OwnCost + child.OwnCost),
            _ => (null, null, null, null),
        };
        if (scan is null)
        {
            return;
        }

        var share = total is > 0 && cost is { } spent ? spent / total.Value : 0;
        if (removed < ManyRowsFiltered || (removed is null && share < 0.1))
        {
            return;
        }

        var thrownAway = removed is { } count ? string.Create(CultureInfo.InvariantCulture, $" and discards {count:N0} rows") : string.Empty;
        findings.Add(new(
            PlanFindingSeverity.Medium,
            $"{Describe(scan)} reads every row{thrownAway}",
            $"Filter: {predicate}. An index on the filtered columns would let the engine seek to the matching rows instead.",
            index,
            scan.Id));
    }

    private static void CheckSargability(PlanNode node, int index, List<PlanFinding> findings)
    {
        if (node.Access == PlanAccess.Seek || (node.Predicate is null && node.IndexCondition is null))
        {
            return;
        }

        var text = $"{node.Predicate} {node.IndexCondition}";
        if (node.Warnings.All(warning => warning.Kind != PlanWarningKind.ImplicitConversion)
            && (text.Contains("CONVERT_IMPLICIT(", StringComparison.OrdinalIgnoreCase) || ColumnCast().IsMatch(text)))
        {
            findings.Add(new(
                PlanFindingSeverity.High,
                $"Column converted to compare it in {Describe(node)}",
                $"{text.Trim()}. The column's type does not match the value it is compared with, so no index on it can be used; compare with a value of the column's type.",
                index,
                node.Id));
        }

        if (WrappedColumn().Match(text) is { Success: true } wrapped)
        {
            findings.Add(new(
                PlanFindingSeverity.Medium,
                $"Function on a column in {Describe(node)}",
                $"{wrapped.Groups["function"].Value.ToUpperInvariant()}(…) around a column hides it from indexes. Rewrite so the bare column is compared (for example a date range instead of YEAR(column) = …), or index the expression.",
                index,
                node.Id));
        }

        if (LeadingWildcard().IsMatch(text))
        {
            findings.Add(new(
                PlanFindingSeverity.Medium,
                $"LIKE with a leading wildcard in {Describe(node)}",
                "A pattern that starts with % cannot seek an index; every value is tested. Consider a prefix search or full-text search.",
                index,
                node.Id));
        }
    }

    private static void CheckLookups(PlanNode node, int index, List<PlanFinding> findings)
    {
        var executions = node.ActualExecutions ?? node.EstimatedExecutions;
        if (node.Access != PlanAccess.Lookup || executions < ManyLookups)
        {
            return;
        }

        findings.Add(new(
            PlanFindingSeverity.Medium,
            string.Create(CultureInfo.InvariantCulture, $"{Describe(node)} runs {executions:N0} times"),
            "Each row found through the index fetches the rest of the row separately. Adding the columns it fetches to the index (INCLUDE columns, a covering index) removes the lookups.",
            index,
            node.Id));
    }

    // Reports where a bad estimate starts: operators above it inherit it and are not reported.
    private static void CheckEstimates(PlanStatement statement, int index, List<PlanFinding> findings)
    {
        foreach (var node in statement.Nodes.Where(node => IsSkewed(node) && !node.Children.Any(IsSkewed)).Take(5))
        {
            var estimated = EstimatedTotal(node)!.Value;
            findings.Add(new(
                PlanFindingSeverity.Medium,
                string.Create(CultureInfo.InvariantCulture, $"{Describe(node)} estimated {estimated:N0} rows but returned {node.ActualRows:N0}"),
                "Estimates this far off lead to the wrong join type, order and memory grant. Look at the statistics on the table, predicates the optimiser cannot estimate (functions, local variables, multi-column correlation) and parameter sniffing.",
                index,
                node.Id));
        }
    }

    private static bool IsSkewed(PlanNode node)
    {
        if (node.ActualRows is not { } actual || EstimatedTotal(node) is not { } estimated)
        {
            return false;
        }

        var high = Math.Max(actual, estimated);
        var low = Math.Max(1, Math.Min(actual, estimated));
        return high >= MinRowsForSkew && high / low >= SkewRatio;
    }

    private static double? EstimatedTotal(PlanNode node) =>
        node.EstimatedRows * (node.ActualExecutions ?? node.EstimatedExecutions ?? 1);

    private static void AnalyseStatistics(ExecutionPlan plan, IReadOnlyList<TableStatistics> statistics, List<PlanFinding> findings)
    {
        foreach (var table in statistics)
        {
            foreach (var entry in table.Entries)
            {
                var rows = entry.Rows ?? table.Rows;
                if (entry is { LastUpdated: null, UpdateTimeKnown: true } && rows > 0)
                {
                    findings.Add(new(
                        PlanFindingSeverity.Medium,
                        $"Statistics {entry.Name} on {table.QualifiedName} have never been updated",
                        "Update them (UPDATE STATISTICS, ANALYZE) so the optimiser knows the data.",
                        StatementReading(plan, table)));
                }
                else if (entry.Modifications is { } changed && rows >= MinRowsForSkew && changed / rows >= StaleShare)
                {
                    findings.Add(new(
                        PlanFindingSeverity.Medium,
                        string.Create(CultureInfo.InvariantCulture, $"Statistics {entry.Name} on {table.QualifiedName} may be stale"),
                        string.Create(CultureInfo.InvariantCulture,
                            $"{changed:N0} rows changed since they were updated{(entry.LastUpdated is { } at ? $" on {at:yyyy-MM-dd HH:mm}" : string.Empty)}, against {rows:N0} rows. Stale statistics give bad row estimates."),
                        StatementReading(plan, table)));
                }
            }
        }
    }

    private static int StatementReading(ExecutionPlan plan, TableStatistics table)
    {
        for (var index = 0; index < plan.Statements.Count; index++)
        {
            if (plan.Statements[index].Nodes.Any(node => string.Equals(node.Table, table.Table, StringComparison.OrdinalIgnoreCase)))
            {
                return index;
            }
        }

        return 0;
    }

    /// <summary>"Index Seek on dbo.Orders" or just the operator.</summary>
    public static string Describe(PlanNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        // SQLite's operators already name their table ("SCAN orders").
        var named = node.Table is null
            || $" {node.Operator} ".Contains($" {node.Table} ", StringComparison.OrdinalIgnoreCase);
        return named ? node.Operator : $"{node.Operator} on {Name(node.Schema, node.Table!)}";
    }

    private static string Name(string? schema, string table) => schema is null ? table : $"{schema}.{table}";

    // A function applied to something that starts like a column (a name or bracketed/quoted name,
    // possibly in extra parentheses), not to a parameter, variable or literal.
    [GeneratedRegex(@"\b(?<function>upper|lower|ltrim|rtrim|trim|substring|left|right|isnull|coalesce|datepart|datename|year|month|day|convert|cast|datediff|dateadd|format|replace|date_trunc|date|to_char|abs|round)\s*\(\s*\(*\s*(?:CONVERT_IMPLICIT\s*\([^,]*,\s*)?[\[""`]?[A-Za-z_]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WrappedColumn();

    // PostgreSQL shows a column cast to another type as (column)::type. Casts of varchar to text
    // appear on every string comparison and are free (indexes still apply), so they are ignored.
    [GeneratedRegex(@"\(\s*[A-Za-z_][\w.""]*\s*\)::(?!text\b|character varying|bpchar|name\b)[a-z]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ColumnCast();

    [GeneratedRegex(@"\blike\s+N?'%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingWildcard();
}
