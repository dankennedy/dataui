using System.Data.Common;
using System.Globalization;
using System.Text;

namespace DataUi.Platforms.SqlServer;

/// <summary>
/// Scripts a SQL Server table from the catalog views, as SSMS does with SMO: CREATE TABLE with its
/// columns (types, identity, computed columns, defaults) and primary key, unique and check
/// constraints; then its foreign keys, so the tables they reference can be created first; then its
/// other indexes (sort order, included columns, filters). XML and spatial indexes are noted, not scripted.
/// </summary>
internal static class SqlServerTableScript
{
    public const string Sql =
        """
        DECLARE @id int = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name));
        SELECT c.name, t.name, SCHEMA_NAME(t.schema_id), t.is_user_defined, c.max_length, c.precision, c.scale, c.is_nullable,
               c.is_identity, CAST(ic.seed_value AS bigint), CAST(ic.increment_value AS bigint),
               cc.definition, ISNULL(cc.is_persisted, 0), dc.name, dc.definition
        FROM sys.columns AS c
        JOIN sys.types AS t ON t.user_type_id = c.user_type_id
        LEFT JOIN sys.identity_columns AS ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
        LEFT JOIN sys.computed_columns AS cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
        LEFT JOIN sys.default_constraints AS dc ON dc.object_id = c.default_object_id
        WHERE c.object_id = @id ORDER BY c.column_id;

        SELECT i.index_id, i.name, i.type_desc, i.is_unique, i.is_primary_key, i.is_unique_constraint, i.filter_definition
        FROM sys.indexes AS i WHERE i.object_id = @id AND i.type > 0 AND i.is_hypothetical = 0 ORDER BY i.index_id;

        SELECT ic.index_id, c.name, ic.is_descending_key, ic.is_included_column
        FROM sys.index_columns AS ic JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id = @id ORDER BY ic.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id;

        SELECT name, definition FROM sys.check_constraints WHERE parent_object_id = @id ORDER BY name;

        SELECT fk.object_id, fk.name, SCHEMA_NAME(rt.schema_id), rt.name, fk.delete_referential_action_desc, fk.update_referential_action_desc
        FROM sys.foreign_keys AS fk JOIN sys.tables AS rt ON rt.object_id = fk.referenced_object_id
        WHERE fk.parent_object_id = @id ORDER BY fk.name;

        SELECT fkc.constraint_object_id, pc.name, rc.name
        FROM sys.foreign_key_columns AS fkc
        JOIN sys.columns AS pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
        JOIN sys.columns AS rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        WHERE fkc.parent_object_id = @id ORDER BY fkc.constraint_object_id, fkc.constraint_column_id;
        """;

    public static async Task<string?> ReadAsync(DbDataReader reader, string schema, string name, CancellationToken cancellationToken)
    {
        var table = $"{Quote(schema)}.{Quote(name)}";
        var columns = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            columns.Add(Column(reader));
        }

        if (columns.Count == 0)
        {
            return null;
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var indexes = new List<(int Id, string Name, string Type, bool Unique, bool Primary, bool UniqueConstraint, string? Filter)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            indexes.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var indexColumns = new List<(int Index, string Column, bool Descending, bool Included)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            indexColumns.Add((reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2), reader.GetBoolean(3)));
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var checks = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            checks.Add($"CONSTRAINT {Quote(reader.GetString(0))} CHECK {reader.GetString(1)}");
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var foreignKeys = new List<(int Id, string Name, string Schema, string Table, string OnDelete, string OnUpdate)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            foreignKeys.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var foreignKeyColumns = new List<(int Key, string Column, string Referenced)>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            foreignKeyColumns.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        }

        string Keys(int index) => string.Join(", ", indexColumns.Where(column => column.Index == index && !column.Included)
            .Select(column => $"{Quote(column.Column)} {(column.Descending ? "DESC" : "ASC")}"));

        var lines = new List<string>(columns);
        foreach (var index in indexes.Where(index => index.Primary || index.UniqueConstraint))
        {
            lines.Add($"CONSTRAINT {Quote(index.Name)} {(index.Primary ? "PRIMARY KEY" : "UNIQUE")} {Kind(index.Type)} ({Keys(index.Id)})");
        }

        lines.AddRange(checks);
        var script = new StringBuilder();
        script.Append(CultureInfo.InvariantCulture, $"CREATE TABLE {table} (\n    {string.Join(",\n    ", lines)}\n);\n");

        foreach (var key in foreignKeys)
        {
            var pairs = foreignKeyColumns.Where(column => column.Key == key.Id).ToList();
            script.Append(CultureInfo.InvariantCulture,
                $"\nALTER TABLE {table} ADD CONSTRAINT {Quote(key.Name)} FOREIGN KEY ({string.Join(", ", pairs.Select(pair => Quote(pair.Column)))}) " +
                $"REFERENCES {Quote(key.Schema)}.{Quote(key.Table)} ({string.Join(", ", pairs.Select(pair => Quote(pair.Referenced)))})" +
                $"{Action("DELETE", key.OnDelete)}{Action("UPDATE", key.OnUpdate)};\n");
        }

        foreach (var index in indexes.Where(index => !index.Primary && !index.UniqueConstraint))
        {
            var included = indexColumns.Where(column => column.Index == index.Id && column.Included).Select(column => Quote(column.Column)).ToList();
            script.Append('\n').Append(index.Type switch
            {
                "CLUSTERED" or "NONCLUSTERED" =>
                    $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}{index.Type} INDEX {Quote(index.Name)} ON {table} ({Keys(index.Id)})" +
                    (included.Count > 0 ? $" INCLUDE ({string.Join(", ", included)})" : string.Empty) +
                    (index.Filter is null ? string.Empty : $" WHERE {index.Filter}") + ";",
                "CLUSTERED COLUMNSTORE" => $"CREATE CLUSTERED COLUMNSTORE INDEX {Quote(index.Name)} ON {table};",
                "NONCLUSTERED COLUMNSTORE" => $"CREATE NONCLUSTERED COLUMNSTORE INDEX {Quote(index.Name)} ON {table} ({string.Join(", ", included)});",
                _ => $"-- {index.Type} index {Quote(index.Name)} is not scripted.",
            }).Append('\n');
        }

        return script.ToString().TrimEnd() + "\n";
    }

    private static string Column(DbDataReader reader)
    {
        var name = Quote(reader.GetString(0));
        if (!reader.IsDBNull(11))
        {
            return $"{name} AS {reader.GetString(11)}{(reader.GetBoolean(12) ? " PERSISTED" : string.Empty)}";
        }

        var type = reader.GetBoolean(3) ? $"{Quote(reader.GetString(2))}.{Quote(reader.GetString(1))}" : TypeName(reader.GetString(1), reader.GetInt16(4), reader.GetByte(5), reader.GetByte(6));
        var identity = reader.GetBoolean(8) ? string.Create(CultureInfo.InvariantCulture, $" IDENTITY({reader.GetInt64(9)},{reader.GetInt64(10)})") : string.Empty;
        var nullable = reader.GetBoolean(7) ? " NULL" : " NOT NULL";
        var defaultValue = reader.IsDBNull(13) ? string.Empty : $" CONSTRAINT {Quote(reader.GetString(13))} DEFAULT {reader.GetString(14)}";
        return name + " " + type + identity + nullable + defaultValue;
    }

    private static string TypeName(string type, short maxLength, byte precision, byte scale) => type switch
    {
        "varchar" or "char" or "varbinary" or "binary" => $"{type}({(maxLength == -1 ? "max" : maxLength.ToString(CultureInfo.InvariantCulture))})",
        "nvarchar" or "nchar" => $"{type}({(maxLength == -1 ? "max" : (maxLength / 2).ToString(CultureInfo.InvariantCulture))})",
        "decimal" or "numeric" => string.Create(CultureInfo.InvariantCulture, $"{type}({precision},{scale})"),
        "datetime2" or "time" or "datetimeoffset" => string.Create(CultureInfo.InvariantCulture, $"{type}({scale})"),
        _ => type,
    };

    private static string Kind(string type) => type.StartsWith("CLUSTERED", StringComparison.Ordinal) ? "CLUSTERED" : "NONCLUSTERED";

    private static string Action(string verb, string action) =>
        action == "NO_ACTION" ? string.Empty : $" ON {verb} {action.Replace('_', ' ')}";

    public static string Quote(string name) => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";
}
