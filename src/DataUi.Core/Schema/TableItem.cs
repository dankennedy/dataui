namespace DataUi.Core.Schema;

public enum TableItemKind
{
    Index = 1,
    PrimaryKey = 2,
    UniqueKey = 3,
    ForeignKey = 4,
    Check = 5,
    Default = 6,
    Exclusion = 7,
}

/// <summary>An index, key or constraint of a table (or an index of a view), described for reading.</summary>
/// <param name="Type">What it is in words, such as "unique nonclustered" or "foreign key".</param>
/// <param name="Columns">Its columns in key order, descending ones marked; empty when it names none.</param>
/// <param name="Detail">Whatever else defines it: referenced columns, included columns, filter or expression.</param>
public sealed record TableItem(
    string? Schema, string Table, string Name, TableItemKind Kind, string Type, string Columns, string? Detail);

/// <param name="Extra">Identity, auto-increment or the expression of a computed column.</param>
public sealed record ColumnDetail(string Name, string DataType, bool IsNullable, string? Default, string? Extra, string? Collation);

/// <summary>One object as the server describes it now, in the manner of SQL Server's sp_help and sp_helptext.</summary>
/// <param name="ReferencedBy">Foreign keys of other tables (or its own) that point at this table.</param>
/// <param name="Definition">The source of a view or routine; null for tables, or when the server will not show it.</param>
public sealed record ObjectDetails(
    IReadOnlyList<ColumnDetail> Columns,
    IReadOnlyList<TableItem> Items,
    IReadOnlyList<SchemaRelationship> ReferencedBy,
    string? Definition);
