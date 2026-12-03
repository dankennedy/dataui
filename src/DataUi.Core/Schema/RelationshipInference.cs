using System.Text.RegularExpressions;

namespace DataUi.Core.Schema;

/// <summary>
/// Guesses relationships the database does not declare, from naming conventions: a column named
/// <c>customer_id</c> or <c>CustomerId</c> refers to the table <c>customer</c> (or <c>customers</c>)
/// when that table has a single-column primary key of the same data type. Columns already in a
/// declared foreign key and a table's own key are skipped.
/// </summary>
public static partial class RelationshipInference
{
    public static IReadOnlyList<SchemaRelationship> Infer(DatabaseSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var tables = schema.Objects.Where(item => item.Kind == SchemaObjectKind.Table).ToList();
        var byName = tables.ToLookup(table => table.Name, StringComparer.OrdinalIgnoreCase);
        var declared = schema.Relationships
            .SelectMany(relationship => relationship.FromColumns.Select(column => (relationship.FromSchema, relationship.FromTable, column)))
            .ToHashSet(new DeclaredComparer());

        var inferred = new List<SchemaRelationship>();
        foreach (var table in tables)
        {
            var ownKey = SingleKey(table);
            foreach (var column in table.Columns)
            {
                if (column == ownKey || declared.Contains((table.Schema, table.Name, column.Name))
                    || IdSuffix().Match(column.Name) is not { Success: true } match)
                {
                    continue;
                }

                var target = Target(byName, match.Groups["stem"].Value, table.Schema);
                if (target is null || ReferenceEquals(target, table) || SingleKey(target) is not { } key
                    || !string.Equals(BaseType(key.DataType), BaseType(column.DataType), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                inferred.Add(new SchemaRelationship(
                    $"inferred {table.Name}.{column.Name}", table.Schema, table.Name, [column.Name],
                    target.Schema, target.Name, [key.Name], IsInferred: true));
            }
        }

        return inferred;
    }

    // The table the stem names, preferring the referring table's schema when several match.
    private static SchemaObject? Target(ILookup<string, SchemaObject> byName, string stem, string? schema)
    {
        foreach (var candidate in Plurals(stem.TrimEnd('_')))
        {
            var matches = byName[candidate].ToList();
            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Find(table => string.Equals(table.Schema, schema, StringComparison.OrdinalIgnoreCase)) is { } sameSchema)
            {
                return sameSchema;
            }
        }

        return null;
    }

    private static IEnumerable<string> Plurals(string stem)
    {
        yield return stem;
        yield return stem + "s";
        yield return stem + "es";
        if (stem.EndsWith('y'))
        {
            yield return stem[..^1] + "ies";
        }
    }

    private static SchemaColumn? SingleKey(SchemaObject table)
    {
        var keys = table.Columns.Where(column => column.IsPrimaryKey).Take(2).ToList();
        return keys.Count == 1 ? keys[0] : null;
    }

    private static string BaseType(string dataType)
    {
        var bracket = dataType.IndexOf('(', StringComparison.Ordinal);
        return (bracket < 0 ? dataType : dataType[..bracket]).Trim();
    }

    // customer_id, CustomerId, CustomerID, customerid: the stem must be at least two characters.
    [GeneratedRegex("^(?<stem>[A-Za-z0-9_]{2,}?)_?(?:id|ID|Id)$")]
    private static partial Regex IdSuffix();

    private sealed class DeclaredComparer : IEqualityComparer<(string? Schema, string Table, string Column)>
    {
        public bool Equals((string? Schema, string Table, string Column) x, (string? Schema, string Table, string Column) y) =>
            string.Equals(x.Schema, y.Schema, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Column, y.Column, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string? Schema, string Table, string Column) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Schema ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Table),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Column));
    }
}
