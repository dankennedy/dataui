namespace DataUi.Core.Schema;

public enum SchemaObjectKind
{
    Table = 1,
    View = 2,
    Procedure = 3,
    Function = 4,

    /// <summary>A function that returns rows, usable in FROM (SQL Server table-valued, PostgreSQL set-returning).</summary>
    TableFunction = 5,
}

public sealed record SchemaColumn(string Name, string DataType, bool IsNullable, int Ordinal);

/// <summary>A table, view or routine. <see cref="Schema"/> is null on platforms without schemas.</summary>
public sealed record SchemaObject(string? Schema, string Name, SchemaObjectKind Kind, IReadOnlyList<SchemaColumn> Columns);

/// <summary>Introspection result for one database, as loaded from the server or the local cache.</summary>
public sealed record DatabaseSchema(string Database, IReadOnlyList<SchemaObject> Objects, DateTimeOffset LoadedAt);

/// <summary>The databases visible on a connection, as loaded from the server or the local cache.</summary>
/// <param name="Warning">Why the list may be incomplete, for this load only; not cached.</param>
public sealed record DatabaseList(IReadOnlyList<string> Databases, DateTimeOffset LoadedAt, string? Warning = null);
