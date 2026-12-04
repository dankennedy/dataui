using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DataUi.Core.Plans;

/// <summary>Reads PostgreSQL <c>EXPLAIN (FORMAT JSON [, ANALYZE, BUFFERS])</c> output into the common plan model.</summary>
public static class PostgreSqlPlanParser
{
    private static readonly string[] PropertyNames =
    [
        "Parent Relationship", "Sort Method", "Sort Space Used", "Sort Space Type", "Shared Hit Blocks", "Shared Read Blocks",
        "Temp Read Blocks", "Temp Written Blocks", "Workers Planned", "Workers Launched", "Heap Fetches", "Peak Memory Usage",
        "Hash Buckets", "Hash Batches", "Original Hash Batches", "Hash Cond", "Merge Cond",
    ];

    /// <param name="plans">Each statement with the single JSON value its EXPLAIN returned.</param>
    public static ExecutionPlan Parse(IReadOnlyList<(string Statement, string Json)> plans, PlanMode mode)
    {
        ArgumentNullException.ThrowIfNull(plans);
        var statements = new List<PlanStatement>();
        var raw = new StringBuilder();
        foreach (var (statement, json) in plans)
        {
            raw.Append("-- ").AppendLine(PlanText.FirstLine(statement)).AppendLine(json.Trim()).AppendLine();
            using var document = JsonDocument.Parse(json);
            var top = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement[0] : document.RootElement;
            PlanNode? root = null;
            if (top.TryGetProperty("Plan", out var plan))
            {
                root = ReadNode(plan);
                ExecutionPlan.Number(root);
            }

            statements.Add(new PlanStatement
            {
                Text = statement,
                Root = root,
                PlanningTimeMs = Number(top, "Planning Time"),
                ExecutionTimeMs = Number(top, "Execution Time"),
            });
        }

        return new ExecutionPlan { Mode = mode, Format = PlanFormat.PostgreSqlJson, Statements = statements, Raw = raw.ToString().TrimEnd() };
    }

    private static PlanNode ReadNode(JsonElement element)
    {
        var nodeType = Text(element, "Node Type") ?? "?";
        // Loops multiply per-loop actuals into totals, as the model keeps totals.
        var loops = Number(element, "Actual Loops");
        var perLoop = loops ?? 1;
        double? removed = null;
        foreach (var name in (string[])["Rows Removed by Filter", "Rows Removed by Join Filter"])
        {
            if (Number(element, name) is { } value)
            {
                removed = (removed ?? 0) + (value * perLoop);
            }
        }

        var node = new PlanNode
        {
            Operator = nodeType,
            Detail = Join(
                Text(element, "Join Type") is { } join ? $"{join} join" : null,
                Text(element, "Strategy"),
                Text(element, "Scan Direction") is { } direction and not "Forward" ? direction : null,
                Text(element, "Hash Cond") ?? Text(element, "Merge Cond"),
                SortKey(element)),
            Access = AccessOf(nodeType),
            Schema = Text(element, "Schema"),
            Table = Text(element, "Relation Name") ?? Text(element, "CTE Name") ?? Text(element, "Function Name"),
            Index = Text(element, "Index Name"),
            IndexCondition = Text(element, "Index Cond") ?? Text(element, "Recheck Cond"),
            Predicate = Join(Text(element, "Filter"), Text(element, "Join Filter") is { } joinFilter ? $"join filter {joinFilter}" : null),
            RowsRemovedByFilter = removed,
            EstimatedRows = Number(element, "Plan Rows"),
            EstimatedCost = Number(element, "Total Cost"),
            ActualExecutions = loops,
            ActualRows = Number(element, "Actual Rows") is { } rows ? rows * perLoop : null,
            ActualTimeMs = Number(element, "Actual Total Time") is { } time ? time * perLoop : null,
        };

        foreach (var name in PropertyNames)
        {
            if (element.TryGetProperty(name, out var value))
            {
                node.Properties[name] = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            }
        }

        if (SpillMessage(element) is { } spill)
        {
            node.Warnings.Add(new PlanWarning(PlanWarningKind.Spill, spill));
        }

        if (element.TryGetProperty("Plans", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray())
            {
                node.Children.Add(ReadNode(child));
            }
        }

        return node;
    }

    private static PlanAccess AccessOf(string nodeType) => nodeType switch
    {
        "Seq Scan" or "Parallel Seq Scan" => PlanAccess.Scan,
        "Index Scan" or "Index Only Scan" or "Bitmap Index Scan" or "Bitmap Heap Scan" => PlanAccess.Seek,
        _ => PlanAccess.None,
    };

    private static string? SpillMessage(JsonElement element)
    {
        var sortMethod = Text(element, "Sort Method");
        if (string.Equals(Text(element, "Sort Space Type"), "Disk", StringComparison.Ordinal)
            || (sortMethod?.StartsWith("external", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            var used = Number(element, "Sort Space Used") is { } kb ? $" using {kb.ToString("N0", CultureInfo.InvariantCulture)} kB" : string.Empty;
            return $"Sort spilled to disk ({sortMethod ?? "external"}{used}); work_mem was too small for it.";
        }

        var batches = Number(element, "Hash Batches");
        var original = Number(element, "Original Hash Batches");
        if (batches > 1 || original > 1)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"Hash spilled to disk in {batches ?? original} batches (planned {original ?? batches}); work_mem was too small for it.");
        }

        return null;
    }

    private static string? SortKey(JsonElement element) =>
        element.TryGetProperty("Sort Key", out var keys) && keys.ValueKind == JsonValueKind.Array
            ? "by " + string.Join(", ", keys.EnumerateArray().Select(key => key.GetString()))
            : null;

    private static string? Join(params string?[] parts)
    {
        var present = parts.Where(part => !string.IsNullOrEmpty(part)).ToList();
        return present.Count == 0 ? null : string.Join("; ", present);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
}
