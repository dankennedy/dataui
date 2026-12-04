using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DataUi.Core.Plans;

/// <summary>
/// Reads SQLite <c>EXPLAIN QUERY PLAN</c> rows (id, parent, detail) into the common plan model.
/// SQLite gives no costs or row counts, so only the shape and access paths are known.
/// </summary>
public static partial class SqlitePlanParser
{
    public static ExecutionPlan Parse(IReadOnlyList<(string Statement, IReadOnlyList<(int Id, int Parent, string Detail)> Rows)> plans)
    {
        ArgumentNullException.ThrowIfNull(plans);
        var statements = new List<PlanStatement>();
        var raw = new StringBuilder();
        foreach (var (statement, rows) in plans)
        {
            raw.Append("-- ").AppendLine(PlanText.FirstLine(statement));
            foreach (var (id, parent, detail) in rows)
            {
                raw.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{id}|{parent}|{detail}"));
            }

            raw.AppendLine();
            var root = Build(rows);
            if (root is not null)
            {
                ExecutionPlan.Number(root);
            }

            statements.Add(new PlanStatement { Text = statement, Root = root });
        }

        return new ExecutionPlan
        {
            Mode = PlanMode.Estimated, Format = PlanFormat.SqliteQueryPlan, Statements = statements, Raw = raw.ToString().TrimEnd(),
        };
    }

    private static PlanNode? Build(IReadOnlyList<(int Id, int Parent, string Detail)> rows)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        var nodes = new Dictionary<int, PlanNode>();
        var tops = new List<PlanNode>();
        foreach (var (id, parent, detail) in rows)
        {
            var node = Create(detail);
            nodes[id] = node;
            if (nodes.TryGetValue(parent, out var parentNode) && parent != id)
            {
                parentNode.Children.Add(node);
            }
            else
            {
                tops.Add(node);
            }
        }

        if (tops is [var only])
        {
            return only;
        }

        var root = new PlanNode { Operator = "QUERY PLAN" };
        root.Children.AddRange(tops);
        return root;
    }

    private static PlanNode Create(string detail)
    {
        var access = PlanAccess.None;
        string? table = null, index = null, condition = null;
        if (AccessPattern().Match(detail) is { Success: true } match)
        {
            access = match.Groups["verb"].Value == "SEARCH" ? PlanAccess.Seek : PlanAccess.Scan;
            table = match.Groups["table"].Value;
            if (IndexPattern().Match(detail) is { Success: true } usingIndex)
            {
                index = usingIndex.Groups["index"].Value;
            }

            if (access == PlanAccess.Seek && ConditionPattern().Match(detail) is { Success: true } where)
            {
                condition = where.Groups["condition"].Value;
            }
        }

        var node = new PlanNode { Operator = detail, Access = access, Table = table, Index = index, IndexCondition = condition };
        if (detail.StartsWith("USE TEMP B-TREE", StringComparison.Ordinal))
        {
            node.Warnings.Add(new PlanWarning(
                PlanWarningKind.Other,
                $"{detail}: SQLite sorts or de-duplicates in a temporary b-tree because no index supplies the rows in that order."));
        }

        return node;
    }

    // Older SQLite versions say "SCAN TABLE orders"; newer ones "SCAN orders".
    [GeneratedRegex(@"^(?<verb>SCAN|SEARCH) (?:TABLE )?(?<table>[^\s(]+)")]
    private static partial Regex AccessPattern();

    [GeneratedRegex(@"USING (?:COVERING )?INDEX (?<index>\S+)")]
    private static partial Regex IndexPattern();

    [GeneratedRegex(@"\((?<condition>[^()]*)\)\s*$")]
    private static partial Regex ConditionPattern();
}
