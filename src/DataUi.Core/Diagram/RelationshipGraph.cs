using DataUi.Core.Schema;

namespace DataUi.Core.Diagram;

/// <summary>
/// An expandable link on a table in the diagram: the foreign keys leaving one of its columns
/// (<see cref="Column"/> set), or the tables that reference it (<see cref="Column"/> null).
/// </summary>
public sealed record RelationshipToggle(SchemaObject Table, string? Column)
{
    public bool IsIncoming => Column is null;
}

/// <summary>
/// Which tables a relationship diagram shows. Tables the user adds are roots; expanding a toggle
/// shows the tables it relates to. What is visible is always what can be reached from the roots
/// through expanded toggles, so collapsing one removes only the tables nothing else still reaches,
/// and with them whatever was expanded from those tables.
/// </summary>
public sealed class RelationshipGraph
{
    private readonly DatabaseSchema schema;
    private readonly Dictionary<(string Schema, string Name), SchemaObject> tables;
    private readonly List<SchemaObject> roots = [];
    private readonly HashSet<RelationshipToggle> expanded = [];
    private readonly HashSet<SchemaObject> hidden = [];
    private readonly List<SchemaObject> visible = [];
    private readonly HashSet<SchemaObject> visibleSet = [];
    private IReadOnlyList<SchemaRelationship> relationships;

    public RelationshipGraph(DatabaseSchema schema, bool includeInferred = true)
    {
        ArgumentNullException.ThrowIfNull(schema);
        this.schema = schema;
        tables = schema.Objects
            .Where(item => item.Kind is SchemaObjectKind.Table or SchemaObjectKind.View)
            .GroupBy(Key)
            .ToDictionary(group => group.Key, group => group.First());
        relationships = Relationships(includeInferred);
    }

    /// <summary>Visible tables, in the order they appeared.</summary>
    public IReadOnlyList<SchemaObject> Tables => [.. visible];

    /// <summary>Relationships between visible tables.</summary>
    public IReadOnlyList<SchemaRelationship> Edges =>
        [.. relationships.Where(relationship => Find(relationship.FromSchema, relationship.FromTable) is { } from && visibleSet.Contains(from)
            && Find(relationship.ToSchema, relationship.ToTable) is { } to && visibleSet.Contains(to))];

    public IReadOnlyList<SchemaObject> Roots => roots;

    /// <summary>Tables that can be added: tables and views, by schema then name.</summary>
    public IEnumerable<SchemaObject> Candidates => tables.Values.OrderBy(item => item.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Shows or hides relationships guessed from column names.</summary>
    public void SetIncludeInferred(bool include)
    {
        relationships = Relationships(include);
        expanded.RemoveWhere(toggle => Targets(toggle).Count == 0);
        Recompute();
    }

    public void Add(SchemaObject table)
    {
        ArgumentNullException.ThrowIfNull(table);
        hidden.Remove(table);
        if (!roots.Contains(table))
        {
            roots.Add(table);
        }

        Recompute();
    }

    /// <summary>Adds every table (not views), so every relationship between tables shows.</summary>
    public void AddAllTables()
    {
        foreach (var table in Candidates.Where(item => item.Kind == SchemaObjectKind.Table))
        {
            hidden.Remove(table);
            if (!roots.Contains(table))
            {
                roots.Add(table);
            }
        }

        Recompute();
    }

    /// <summary>
    /// Hides a table, and anything only it led to, until it is added again or a toggle that reaches
    /// it is expanded afresh.
    /// </summary>
    public void Remove(SchemaObject table)
    {
        roots.Remove(table);
        hidden.Add(table);
        Recompute();
    }

    /// <summary>The toggles a table offers: one per column with outgoing foreign keys, then one for incoming references.</summary>
    public IReadOnlyList<RelationshipToggle> TogglesFor(SchemaObject table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var toggles = table.Columns
            .Select(column => new RelationshipToggle(table, column.Name))
            .Where(toggle => Targets(toggle).Count > 0)
            .ToList();
        var incoming = new RelationshipToggle(table, null);
        if (Targets(incoming).Count > 0)
        {
            toggles.Add(incoming);
        }

        return toggles;
    }

    /// <summary>The relationships a toggle covers.</summary>
    public IReadOnlyList<SchemaRelationship> RelationshipsOf(RelationshipToggle toggle)
    {
        ArgumentNullException.ThrowIfNull(toggle);
        return toggle.Column is { } column
            ? [.. relationships.Where(relationship => Is(relationship.FromSchema, relationship.FromTable, toggle.Table)
                && relationship.FromColumns.Contains(column, StringComparer.OrdinalIgnoreCase))]
            : [.. relationships.Where(relationship => Is(relationship.ToSchema, relationship.ToTable, toggle.Table))];
    }

    public bool IsExpanded(RelationshipToggle toggle) => expanded.Contains(toggle);

    public void Toggle(RelationshipToggle toggle)
    {
        ArgumentNullException.ThrowIfNull(toggle);
        if (!expanded.Remove(toggle))
        {
            expanded.Add(toggle);
            hidden.ExceptWith(Targets(toggle));
        }

        Recompute();
    }

    /// <summary>Expands every toggle of the table, or collapses them all if all are expanded.</summary>
    public void ToggleAll(SchemaObject table)
    {
        var toggles = TogglesFor(table);
        if (toggles.All(expanded.Contains))
        {
            expanded.ExceptWith(toggles);
        }
        else
        {
            expanded.UnionWith(toggles);
            foreach (var toggle in toggles)
            {
                hidden.ExceptWith(Targets(toggle));
            }
        }

        Recompute();
    }

    public SchemaObject? Find(string? schemaName, string name) =>
        tables.TryGetValue(((schemaName ?? string.Empty).ToUpperInvariant(), name.ToUpperInvariant()), out var table) ? table : null;

    private List<SchemaObject> Targets(RelationshipToggle toggle) =>
        [.. RelationshipsOf(toggle)
            .Select(relationship => toggle.IsIncoming ? Find(relationship.FromSchema, relationship.FromTable) : Find(relationship.ToSchema, relationship.ToTable))
            .OfType<SchemaObject>()
            .Distinct()];

    private void Recompute()
    {
        var reached = new List<SchemaObject>();
        var seen = new HashSet<SchemaObject>();
        var queue = new Queue<SchemaObject>(roots);
        while (queue.TryDequeue(out var table))
        {
            if (hidden.Contains(table) || !seen.Add(table))
            {
                continue;
            }

            reached.Add(table);
            foreach (var toggle in expanded.Where(toggle => toggle.Table == table).ToList())
            {
                foreach (var target in Targets(toggle))
                {
                    queue.Enqueue(target);
                }
            }
        }

        // Expansions on tables no longer shown are forgotten, so showing them again starts collapsed.
        expanded.RemoveWhere(toggle => !seen.Contains(toggle.Table));

        // Keep earlier tables in their order, then append new ones.
        visible.RemoveAll(table => !seen.Contains(table));
        visible.AddRange(reached.Where(table => !visibleSet.Contains(table)));
        visibleSet.Clear();
        visibleSet.UnionWith(visible);
    }

    private List<SchemaRelationship> Relationships(bool includeInferred) =>
        includeInferred ? [.. schema.Relationships, .. RelationshipInference.Infer(schema)] : [.. schema.Relationships];

    private bool Is(string? schemaName, string name, SchemaObject table) => Find(schemaName, name) == table;

    private static (string Schema, string Name) Key(SchemaObject item) =>
        ((item.Schema ?? string.Empty).ToUpperInvariant(), item.Name.ToUpperInvariant());
}
