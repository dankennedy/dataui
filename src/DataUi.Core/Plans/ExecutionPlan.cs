namespace DataUi.Core.Plans;

public enum PlanMode
{
    /// <summary>The optimiser's plan; the statement is not run.</summary>
    Estimated,

    /// <summary>The statement is run and the plan carries what really happened (rows, time, loops).</summary>
    Actual,
}

/// <summary>Which plan modes a platform can capture.</summary>
[Flags]
public enum PlanSupport
{
    None = 0,
    Estimated = 1,
    Actual = 2,
}

public enum PlanFormat
{
    /// <summary>SQL Server showplan XML (SHOWPLAN_XML or STATISTICS XML).</summary>
    SqlServerXml,

    /// <summary>PostgreSQL <c>EXPLAIN (FORMAT JSON)</c>.</summary>
    PostgreSqlJson,

    /// <summary>MySQL <c>EXPLAIN FORMAT=TREE</c> or <c>EXPLAIN ANALYZE</c> text.</summary>
    MySqlTree,

    /// <summary>SQLite <c>EXPLAIN QUERY PLAN</c> rows rendered as "id|parent|detail" lines.</summary>
    SqliteQueryPlan,
}

/// <summary>How an operator reaches a table's rows, so rules need not know each engine's operator names.</summary>
public enum PlanAccess
{
    None,

    /// <summary>Reads every row of a table or index (Table Scan, Clustered Index Scan, Seq Scan, full table scan).</summary>
    Scan,

    /// <summary>Navigates an index to the rows it needs.</summary>
    Seek,

    /// <summary>Fetches the rest of a row by key after an index seek (Key Lookup, RID Lookup).</summary>
    Lookup,
}

public enum PlanWarningKind
{
    /// <summary>A conversion that changes the plan, typically a column converted to match a value of another type.</summary>
    ImplicitConversion,

    /// <summary>A sort or hash ran out of memory and wrote to disk (tempdb).</summary>
    Spill,

    /// <summary>A join with no join predicate: a cross product.</summary>
    NoJoinPredicate,

    /// <summary>Columns the optimiser had no statistics for.</summary>
    MissingStatistics,

    /// <summary>A memory grant far larger or smaller than used.</summary>
    MemoryGrant,

    Other,
}

public sealed record PlanWarning(PlanWarningKind Kind, string Message);

/// <summary>
/// One operator of a plan, in a shape common to every engine. Row counts are normalised:
/// <see cref="EstimatedRows"/> is per execution (as engines estimate it) and
/// <see cref="ActualRows"/> is the total over all executions.
/// </summary>
public sealed class PlanNode
{
    /// <summary>Depth-first position within its statement, from 0; stable for display and reports.</summary>
    public int Id { get; set; }

    /// <summary>The engine's operator name: "Clustered Index Seek", "Hash Join", "Seq Scan", "Table scan".</summary>
    public required string Operator { get; init; }

    /// <summary>Extra words that qualify the operator (logical operator, join type, sort keys); may be null.</summary>
    public string? Detail { get; init; }

    public PlanAccess Access { get; init; }

    /// <summary>Schema of the table the operator reads, if any; null on engines without schemas.</summary>
    public string? Schema { get; init; }

    /// <summary>The table (or view, or CTE) the operator reads, if any.</summary>
    public string? Table { get; init; }

    public string? Index { get; init; }

    /// <summary>The condition used to navigate an index (seek predicate, Index Cond).</summary>
    public string? IndexCondition { get; init; }

    /// <summary>The residual filter applied to each row read (Predicate, Filter).</summary>
    public string? Predicate { get; init; }

    /// <summary>Rows read and then thrown away by <see cref="Predicate"/>, where the engine reports it.</summary>
    public double? RowsRemovedByFilter { get; init; }

    public double? EstimatedRows { get; init; }

    /// <summary>Estimated number of executions (rebinds and rewinds plus one, or loops); null means one.</summary>
    public double? EstimatedExecutions { get; init; }

    /// <summary>Estimated cost of this operator and everything below it, in the engine's own units.</summary>
    public double? EstimatedCost { get; init; }

    public double? ActualRows { get; init; }

    public double? ActualExecutions { get; init; }

    /// <summary>Elapsed time of this operator and everything below it, over all executions.</summary>
    public double? ActualTimeMs { get; init; }

    public List<PlanWarning> Warnings { get; } = [];

    public List<PlanNode> Children { get; } = [];

    /// <summary>Further engine-specific facts worth showing or sending to an AI (sort method, buffers, memory).</summary>
    public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// This operator's cost without its children's; null without costs. Clamped at zero because
    /// engines round subtree costs.
    /// </summary>
    public double? OwnCost =>
        EstimatedCost is { } cost ? Math.Max(0, cost - Children.Sum(child => child.EstimatedCost ?? 0)) : null;

    public IEnumerable<PlanNode> SelfAndDescendants() => Children.SelectMany(child => child.SelfAndDescendants()).Prepend(this);
}

public sealed record PlanParameter(string Name, string? CompiledValue, string? RuntimeValue);

/// <summary>An index the optimiser says would have helped (SQL Server's missing index hints).</summary>
public sealed record MissingIndex(
    string? Schema,
    string Table,
    IReadOnlyList<string> EqualityColumns,
    IReadOnlyList<string> InequalityColumns,
    IReadOnlyList<string> IncludeColumns,
    double? Impact)
{
    public string CreateStatement
    {
        get
        {
            var keys = string.Join(", ", EqualityColumns.Concat(InequalityColumns));
            var include = IncludeColumns.Count > 0 ? $" INCLUDE ({string.Join(", ", IncludeColumns)})" : string.Empty;
            var table = Schema is null ? Table : $"{Schema}.{Table}";
            var name = string.Join('_', EqualityColumns.Concat(InequalityColumns).Prepend(Table).Prepend("IX")
                .Select(part => part.Trim('[', ']', '"', '`')));
            return $"CREATE INDEX {name} ON {table} ({keys}){include};";
        }
    }
}

/// <summary>The plan of one statement.</summary>
public sealed class PlanStatement
{
    public required string Text { get; init; }

    /// <summary>Null for statements with no operators (SET, DECLARE, a plan the engine did not return).</summary>
    public PlanNode? Root { get; init; }

    /// <summary>The whole statement's estimated cost, where the engine reports it apart from the root.</summary>
    public double? EstimatedCost { get; init; }

    public double? PlanningTimeMs { get; init; }

    public double? ExecutionTimeMs { get; init; }

    public List<PlanParameter> Parameters { get; } = [];

    public List<MissingIndex> MissingIndexes { get; } = [];

    /// <summary>Warnings about the statement as a whole (SQL Server puts plan-affecting conversions here).</summary>
    public List<PlanWarning> Warnings { get; } = [];

    /// <summary>Statement-level facts (optimisation level, cardinality estimator version, memory grant).</summary>
    public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

    public double? TotalCost => EstimatedCost ?? Root?.EstimatedCost;

    public IEnumerable<PlanNode> Nodes => Root?.SelfAndDescendants() ?? [];
}

/// <summary>A captured plan: every statement's plan plus the engine's raw output, kept for saving and AI help.</summary>
public sealed class ExecutionPlan
{
    public required PlanMode Mode { get; init; }

    public required PlanFormat Format { get; init; }

    public required IReadOnlyList<PlanStatement> Statements { get; init; }

    /// <summary>
    /// The engine's own output, unchanged; for SQL Server one showplan XML document per batch
    /// joined by blank lines, for PostgreSQL a JSON array per statement.
    /// </summary>
    public required string Raw { get; init; }

    /// <summary>Tables the plan reads, distinct, in first-seen order.</summary>
    public IReadOnlyList<(string? Schema, string Table)> Tables =>
        [.. Statements.SelectMany(statement => statement.Nodes)
            .Where(node => node.Table is not null)
            .Select(node => (node.Schema, node.Table!))
            .Distinct()];

    /// <summary>Gives every operator its depth-first <see cref="PlanNode.Id"/> within its statement.</summary>
    public static void Number(PlanNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var next = 0;
        foreach (var node in root.SelfAndDescendants())
        {
            node.Id = next++;
        }
    }
}
