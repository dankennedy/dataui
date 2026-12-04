using System.Text.RegularExpressions;
using DataUi.Core.Schema;

namespace DataUi.Core.Plans;

/// <summary>Matches the tables a plan names to objects in the database's schema.</summary>
public static partial class PlanTables
{
    // Enough for any realistic query; a plan over hundreds of tables would make a report nobody reads.
    public const int MaxTables = 20;

    /// <summary>
    /// The tables and views the plan reads, as schema objects. Names are matched case-insensitively,
    /// with the schema when the plan gives one. Engines that name an alias rather than the table
    /// (MySQL's tree) are resolved through "table [AS] alias" in the statement text. Without a
    /// schema to match against, the plan's own names are used.
    /// </summary>
    public static IReadOnlyList<SchemaObject> Resolve(ExecutionPlan plan, DatabaseSchema? schema)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var statements = string.Join("\n", plan.Statements.Select(statement => statement.Text));
        var resolved = new List<SchemaObject>();
        foreach (var (tableSchema, name) in plan.Tables)
        {
            var found = schema is null
                ? new SchemaObject(tableSchema, name, SchemaObjectKind.Table, [])
                : Find(schema, tableSchema, name) ?? FindByAlias(schema, statements, name);
            if (found is not null && !resolved.Contains(found))
            {
                resolved.Add(found);
            }

            if (resolved.Count == MaxTables)
            {
                break;
            }
        }

        return resolved;
    }

    private static SchemaObject? Find(DatabaseSchema schema, string? tableSchema, string name) =>
        schema.Objects.FirstOrDefault(item =>
            item.Kind is SchemaObjectKind.Table or SchemaObjectKind.View
            && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)
            && (tableSchema is null || item.Schema is null || string.Equals(item.Schema, tableSchema, StringComparison.OrdinalIgnoreCase)));

    private static SchemaObject? FindByAlias(DatabaseSchema schema, string statements, string alias)
    {
        foreach (Match match in TableWithAlias().Matches(statements))
        {
            if (!string.Equals(match.Groups["alias"].Value.Trim('`', '"', '[', ']'), alias, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = match.Groups["table"].Value.Split('.').Select(part => part.Trim('`', '"', '[', ']')).ToArray();
            if (Find(schema, parts.Length > 1 ? parts[^2] : null, parts[^1]) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // A lookahead, so "FROM orders AS o" yields both "FROM orders" and "orders AS o" rather than
    // the first match swallowing the table name.
    [GeneratedRegex(@"(?<![\w`""\]])(?=(?<table>[\w`""\[\]]+(?:\.[\w`""\[\]]+)?)\s+(?:AS\s+)?(?<alias>[\w`""\[\]]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TableWithAlias();
}
