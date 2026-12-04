using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DataUi.Core.Plans;

/// <summary>
/// Reads MySQL 8 <c>EXPLAIN FORMAT=TREE</c> and <c>EXPLAIN ANALYZE</c> text into the common plan
/// model. Each operator is a "-> " line; children are indented below their parent.
/// </summary>
public static partial class MySqlPlanParser
{
    public static ExecutionPlan Parse(IReadOnlyList<(string Statement, string Tree)> plans, PlanMode mode)
    {
        ArgumentNullException.ThrowIfNull(plans);
        var statements = new List<PlanStatement>();
        var raw = new StringBuilder();
        foreach (var (statement, tree) in plans)
        {
            raw.Append("-- ").AppendLine(PlanText.FirstLine(statement)).AppendLine(tree.TrimEnd()).AppendLine();
            var root = ParseTree(tree);
            if (root is not null)
            {
                ExecutionPlan.Number(root);
            }

            statements.Add(new PlanStatement { Text = statement, Root = root });
        }

        return new ExecutionPlan { Mode = mode, Format = PlanFormat.MySqlTree, Statements = statements, Raw = raw.ToString().TrimEnd() };
    }

    private sealed class Line(int indent, string text)
    {
        public int Indent { get; } = indent;

        public string Text { get; set; } = text;

        public List<Line> Children { get; } = [];
    }

    private static PlanNode? ParseTree(string tree)
    {
        var tops = new List<Line>();
        var stack = new Stack<Line>();
        Line? last = null;
        foreach (var rawLine in tree.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var content = line.TrimStart();
            if (content.Length == 0)
            {
                continue;
            }

            if (!content.StartsWith("->", StringComparison.Ordinal))
            {
                // A wrapped continuation of the previous operator's description.
                if (last is not null)
                {
                    last.Text += " " + content;
                }

                continue;
            }

            var node = new Line(line.Length - content.Length, content[2..].Trim());
            while (stack.Count > 0 && stack.Peek().Indent >= node.Indent)
            {
                stack.Pop();
            }

            (stack.Count > 0 ? stack.Peek().Children : tops).Add(node);
            stack.Push(node);
            last = node;
        }

        return tops switch
        {
            [] => null,
            [var only] => Build(only),
            _ => Wrap(tops.Select(Build)),
        };
    }

    private static PlanNode Wrap(IEnumerable<PlanNode> children)
    {
        var root = new PlanNode { Operator = "QUERY PLAN" };
        root.Children.AddRange(children);
        return root;
    }

    private static PlanNode Build(Line line)
    {
        var children = line.Children.Select(Build).ToList();
        var text = line.Text;

        double? estimatedCost = null, estimatedRows = null, actualRows = null, loops = null, actualTime = null;
        var metricsStart = text.Length;
        if (CostPattern().Match(text) is { Success: true } cost)
        {
            estimatedCost = Parse(cost.Groups["cost"].Value);
            estimatedRows = Parse(cost.Groups["rows"].Value);
            metricsStart = Math.Min(metricsStart, cost.Index);
        }

        var neverExecuted = false;
        if (ActualPattern().Match(text) is { Success: true } actual)
        {
            loops = Parse(actual.Groups["loops"].Value);
            actualRows = Parse(actual.Groups["rows"].Value) * loops;
            actualTime = Parse(actual.Groups["last"].Value) * loops;
            metricsStart = Math.Min(metricsStart, actual.Index);
        }
        else if (text.IndexOf("(never executed)", StringComparison.Ordinal) is var never and >= 0)
        {
            neverExecuted = true;
            loops = 0;
            actualRows = 0;
            actualTime = 0;
            metricsStart = Math.Min(metricsStart, never);
        }

        var description = text[..metricsStart].Trim();
        string op;
        string? detail = null, table = null, index = null, indexCondition = null, predicate = null;
        if (description.StartsWith("Filter:", StringComparison.Ordinal))
        {
            op = "Filter";
            predicate = description["Filter:".Length..].Trim();
        }
        else if (AccessPattern().Match(description) is { Success: true } access)
        {
            op = access.Groups["op"].Value.Trim();
            table = access.Groups["table"].Value;
            index = access.Groups["index"].Success ? access.Groups["index"].Value : null;
            detail = NullIfEmpty(access.Groups["rest"].Value.Trim());
        }
        else if (description.IndexOf(": ", StringComparison.Ordinal) is var colon and > 0)
        {
            op = description[..colon];
            detail = description[(colon + 2)..].Trim();
        }
        else
        {
            op = description;
        }

        var accessKind = AccessOf(op);
        if (accessKind == PlanAccess.Seek && detail is not null)
        {
            indexCondition = detail;
        }

        // A filter over one input throws away what it does not pass; MySQL does not report that itself.
        double? removed = predicate is not null && children is [{ ActualRows: { } read }] && actualRows is { } kept && read >= kept
            ? read - kept
            : null;

        var node = new PlanNode
        {
            Operator = op,
            Detail = detail,
            Access = accessKind,
            Table = table,
            Index = index,
            IndexCondition = indexCondition,
            Predicate = predicate,
            RowsRemovedByFilter = removed,
            EstimatedCost = estimatedCost,
            EstimatedRows = estimatedRows,
            ActualRows = actualRows,
            ActualExecutions = loops,
            ActualTimeMs = actualTime,
        };
        if (neverExecuted)
        {
            node.Properties["Never executed"] = "true";
        }

        node.Children.AddRange(children);
        return node;
    }

    private static PlanAccess AccessOf(string op)
    {
        if (op.StartsWith("Table scan", StringComparison.OrdinalIgnoreCase))
        {
            return PlanAccess.Scan;
        }

        if (op.Contains("lookup", StringComparison.OrdinalIgnoreCase) || op.Contains("range scan", StringComparison.OrdinalIgnoreCase))
        {
            return PlanAccess.Seek;
        }

        return op.Contains("index scan", StringComparison.OrdinalIgnoreCase) ? PlanAccess.Scan : PlanAccess.None;
    }

    private static double Parse(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    [GeneratedRegex(@"\(cost=(?<cost>[0-9.eE+-]+)(?:\.\.[0-9.eE+-]+)? rows=(?<rows>[0-9.eE+-]+)\)")]
    private static partial Regex CostPattern();

    [GeneratedRegex(@"\(actual time=(?<first>[0-9.eE+-]+)\.\.(?<last>[0-9.eE+-]+) rows=(?<rows>[0-9.eE+-]+) loops=(?<loops>[0-9]+)\)")]
    private static partial Regex ActualPattern();

    // "Index lookup on o using ix_customer (customer_id=c.id)", "Table scan on c".
    [GeneratedRegex(@"^(?<op>.+?) on (?<table>\S+)(?: using (?<index>\S+))?(?<rest>.*)$")]
    private static partial Regex AccessPattern();
}
