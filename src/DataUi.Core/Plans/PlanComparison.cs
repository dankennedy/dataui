using System.Globalization;

namespace DataUi.Core.Plans;

public enum PlanVerdict
{
    Better,
    Worse,
    Similar,

    /// <summary>The figures cannot be weighed against each other (different engines, or missing on one side).</summary>
    NotComparable,
}

/// <summary>Headline figures of a plan, summed over its statements.</summary>
/// <param name="EstimatedCost">The optimiser's cost, in the engine's own units.</param>
/// <param name="ElapsedMs">Run time, actual plans only.</param>
/// <param name="PagesRead">Logical reads (SQL Server) or shared buffers hit and read (PostgreSQL), actual plans only.</param>
/// <param name="RowsRead">Rows table and index accesses read, including those filtered out, actual plans only.</param>
public sealed record PlanMetrics(
    double? EstimatedCost, double? ElapsedMs, double? PagesRead, double? RowsRead, int Scans, int Seeks, int Lookups, int Operators)
{
    public static PlanMetrics For(ExecutionPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var nodes = plan.Statements.SelectMany(statement => statement.Nodes).ToList();
        var actual = plan.Mode == PlanMode.Actual;
        return new PlanMetrics(
            SumOrNull(plan.Statements.Select(statement => statement.TotalCost)),
            actual ? Elapsed(plan) : null,
            actual ? PagesReadBy(plan) : null,
            actual ? SumOrNull(nodes.Where(node => node.Access != PlanAccess.None)
                .Select(node => node.ActualRows is { } rows ? rows + (node.RowsRemovedByFilter ?? 0) : (double?)null)) : null,
            nodes.Count(node => node.Access == PlanAccess.Scan),
            nodes.Count(node => node.Access == PlanAccess.Seek),
            nodes.Count(node => node.Access == PlanAccess.Lookup),
            nodes.Count);
    }

    // The engine's own statement time where it gives one, else the top operators' inclusive time.
    private static double? Elapsed(ExecutionPlan plan) =>
        plan.Statements.All(statement => statement.ExecutionTimeMs is not null)
            ? plan.Statements.Sum(statement => statement.ExecutionTimeMs!.Value)
            : SumOrNull(plan.Statements.Select(statement => statement.Root?.ActualTimeMs));

    // SQL Server reports reads per operator; PostgreSQL's buffer counts already include the
    // operators below, so only each statement's top operator is counted.
    private static double? PagesReadBy(ExecutionPlan plan) => plan.Format switch
    {
        PlanFormat.SqlServerXml => SumOrNull(plan.Statements.SelectMany(statement => statement.Nodes)
            .Where(node => node.Properties.ContainsKey("ActualLogicalReads"))
            .Select(node => Number(node.Properties["ActualLogicalReads"]))),
        PlanFormat.PostgreSqlJson => SumOrNull(plan.Statements.Select(statement => statement.Root)
            .OfType<PlanNode>()
            .Select(root => Number(root.Properties.GetValueOrDefault("Shared Hit Blocks")) + Number(root.Properties.GetValueOrDefault("Shared Read Blocks")))),
        _ => null,
    };

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? SumOrNull(IEnumerable<double?> values)
    {
        var known = values.ToList();
        return known.Count > 0 && known.All(value => value is not null) ? known.Sum() : null;
    }
}

/// <summary>One figure before and after; lower is better for every figure compared.</summary>
public sealed record MetricChange(string Name, double? Before, double? After)
{
    // Changes smaller than this are noise: costs are rounded and timings vary run to run.
    public const double Threshold = 0.1;

    /// <summary>After relative to before: -0.8 is 80% lower. Null when either is missing or before is zero.</summary>
    public double? Change => Before is > 0 && After is { } after ? (after - Before.Value) / Before.Value : null;

    public PlanVerdict Verdict => (Before, After) switch
    {
        (null, _) or (_, null) => PlanVerdict.NotComparable,
        (0, 0) => PlanVerdict.Similar,
        (0, > 0) => PlanVerdict.Worse,
        _ => Change switch
        {
            <= -Threshold => PlanVerdict.Better,
            >= Threshold => PlanVerdict.Worse,
            _ => PlanVerdict.Similar,
        },
    };
}

/// <summary>How a table is reached in each plan, such as "Scan (PK_orders)" becoming "Seek (IX_orders_customer)".</summary>
public sealed record TableAccessChange(string Table, string Before, string After, PlanVerdict Verdict);

/// <summary>
/// A plan against a baseline plan: headline figures, how each table is reached, and which
/// findings went away or appeared. The verdict follows the most telling figure both plans have:
/// elapsed time, then pages read, then estimated cost.
/// </summary>
public sealed class PlanComparison
{
    private PlanComparison(
        PlanVerdict verdict, string headline, IReadOnlyList<MetricChange> metrics, IReadOnlyList<TableAccessChange> tables,
        IReadOnlyList<PlanFinding> resolved, IReadOnlyList<PlanFinding> introduced, IReadOnlyList<string> notes)
    {
        Verdict = verdict;
        Headline = headline;
        Metrics = metrics;
        Tables = tables;
        ResolvedFindings = resolved;
        NewFindings = introduced;
        Notes = notes;
    }

    public PlanVerdict Verdict { get; }

    public string Headline { get; }

    public IReadOnlyList<MetricChange> Metrics { get; }

    public IReadOnlyList<TableAccessChange> Tables { get; }

    /// <summary>Findings of the baseline that this plan no longer has.</summary>
    public IReadOnlyList<PlanFinding> ResolvedFindings { get; }

    /// <summary>Findings this plan has that the baseline did not.</summary>
    public IReadOnlyList<PlanFinding> NewFindings { get; }

    /// <summary>Caveats about the comparison itself, such as estimated against actual.</summary>
    public IReadOnlyList<string> Notes { get; }

    public static PlanComparison Compare(
        ExecutionPlan baseline, IReadOnlyList<PlanFinding> baselineFindings, ExecutionPlan candidate, IReadOnlyList<PlanFinding> candidateFindings)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(baselineFindings);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(candidateFindings);
        var notes = new List<string>();
        var sameEngine = baseline.Format == candidate.Format;
        if (!sameEngine)
        {
            notes.Add("The plans come from different engines, so their costs are not comparable.");
        }

        if (baseline.Mode != candidate.Mode)
        {
            notes.Add("One plan is estimated and the other actual; only estimated figures are compared. Capture both the same way for timings.");
        }

        var before = PlanMetrics.For(baseline);
        var after = PlanMetrics.For(candidate);
        MetricChange[] metrics =
        [
            new("Elapsed time (ms)", before.ElapsedMs, after.ElapsedMs),
            new("Pages read", before.PagesRead, after.PagesRead),
            new("Rows read", before.RowsRead, after.RowsRead),
            new("Estimated cost", sameEngine ? before.EstimatedCost : null, sameEngine ? after.EstimatedCost : null),
            new("Scans", before.Scans, after.Scans),
            new("Key lookups", before.Lookups, after.Lookups),
            new("High findings", Count(baselineFindings, PlanFindingSeverity.High), Count(candidateFindings, PlanFindingSeverity.High)),
            new("Medium findings", Count(baselineFindings, PlanFindingSeverity.Medium), Count(candidateFindings, PlanFindingSeverity.Medium)),
        ];

        var tables = CompareTables(baseline, candidate);
        var deciding = metrics.Take(4).FirstOrDefault(metric => metric.Verdict != PlanVerdict.NotComparable);
        var (verdict, headline) = deciding is not null
            ? (deciding.Verdict, Describe(deciding))
            : JudgeByAccess(tables);

        var resolved = Unmatched(baselineFindings, candidateFindings);
        var introduced = Unmatched(candidateFindings, baselineFindings);
        return new PlanComparison(verdict, headline, metrics, tables, resolved, introduced, notes);
    }

    // Without costs or timings (SQLite), how the tables are reached is the only evidence.
    private static (PlanVerdict, string) JudgeByAccess(List<TableAccessChange> tables)
    {
        var better = tables.Where(table => table.Verdict == PlanVerdict.Better).ToList();
        var worse = tables.Where(table => table.Verdict == PlanVerdict.Worse).ToList();
        static string List(List<TableAccessChange> changes) => string.Join("; ", changes.Select(table => $"{table.Table}: {table.Before} → {table.After}"));
        return (better.Count, worse.Count) switch
        {
            (> 0, 0) => (PlanVerdict.Better, $"Better: {List(better)}"),
            (0, > 0) => (PlanVerdict.Worse, $"Worse: {List(worse)}"),
            (> 0, > 0) => (PlanVerdict.Similar, $"Mixed: better {List(better)}; worse {List(worse)}"),
            _ => (PlanVerdict.NotComparable, "No figure both plans share; compare the operators and findings below."),
        };
    }

    private static string Describe(MetricChange metric)
    {
        var name = metric.Name.Replace(" (ms)", string.Empty, StringComparison.Ordinal);
        var figures = string.Create(CultureInfo.InvariantCulture, $"{Format(metric.Before)} → {Format(metric.After)}");
        return metric.Verdict switch
        {
            PlanVerdict.Better => string.Create(CultureInfo.InvariantCulture, $"Better: {name.ToLowerInvariant()} down {-metric.Change!.Value * 100:0}% ({figures})"),
            PlanVerdict.Worse when metric.Change is { } change => string.Create(CultureInfo.InvariantCulture, $"Worse: {name.ToLowerInvariant()} up {change * 100:0}% ({figures})"),
            PlanVerdict.Worse => $"Worse: {name.ToLowerInvariant()} up ({figures})",
            _ => $"About the same: {name.ToLowerInvariant()} {figures}",
        };
    }

    /// <summary>A figure for display: whole numbers with separators, small ones with significant digits.</summary>
    public static string Format(double? value) => value switch
    {
        null => "-",
        >= 100 or 0 => value.Value.ToString("N0", CultureInfo.InvariantCulture),
        _ => value.Value.ToString("G3", CultureInfo.InvariantCulture),
    };

    private static double Count(IReadOnlyList<PlanFinding> findings, PlanFindingSeverity severity) =>
        findings.Count(finding => finding.Severity == severity);

    // Findings match by title, which names the issue and the operator and table it is on. Every
    // plan has a most expensive operator, so those cost-share notes are not changes worth listing.
    private static List<PlanFinding> Unmatched(IReadOnlyList<PlanFinding> findings, IReadOnlyList<PlanFinding> others)
    {
        var titles = others.Select(finding => finding.Title).ToHashSet(StringComparer.Ordinal);
        return [.. findings.Where(finding => !titles.Contains(finding.Title)
            && !finding.Title.EndsWith(PlanAnalyzer.CostShareSuffix, StringComparison.Ordinal))];
    }

    private static List<TableAccessChange> CompareTables(ExecutionPlan baseline, ExecutionPlan candidate)
    {
        var before = Accesses(baseline);
        var after = Accesses(candidate);
        return [.. before.Keys.Union(after.Keys, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(table =>
            {
                var old = before.GetValueOrDefault(table) ?? [];
                var now = after.GetValueOrDefault(table) ?? [];
                return new TableAccessChange(table, Text(old), Text(now), Judge(old, now));
            })];
    }

    private static Dictionary<string, List<PlanNode>> Accesses(ExecutionPlan plan) =>
        plan.Statements.SelectMany(statement => statement.Nodes)
            .Where(node => node is { Access: not PlanAccess.None, Table: not null })
            .GroupBy(node => node.Schema is null ? node.Table! : $"{node.Schema}.{node.Table}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

    private static string Text(List<PlanNode> nodes) =>
        nodes.Count == 0
            ? "not read"
            : string.Join(", ", nodes.Select(node => node.Index is null ? $"{node.Access}" : $"{node.Access} ({node.Index})").Distinct(StringComparer.Ordinal));

    // Scans cost most and lookups next; a table read fewer of the expensive ways is better.
    private static PlanVerdict Judge(List<PlanNode> before, List<PlanNode> after)
    {
        static int Weight(List<PlanNode> nodes) => nodes.Sum(node => node.Access switch
        {
            PlanAccess.Scan => 4,
            PlanAccess.Lookup => 2,
            _ => 1,
        });

        if (before.Count == 0 || after.Count == 0)
        {
            return PlanVerdict.NotComparable;
        }

        var difference = Weight(after) - Weight(before);
        return difference < 0 ? PlanVerdict.Better : difference > 0 ? PlanVerdict.Worse : PlanVerdict.Similar;
    }
}
