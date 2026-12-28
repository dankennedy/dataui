using System.Data.Common;
using DataUi.Core.Execution;
using DataUi.Core.Plans;
using DataUi.Core.Schema;

namespace DataUi.Core.Platforms;

/// <summary>
/// Introspection and plans for engines that run SQLite, however they are reached: a local file, or
/// Cloudflare D1 over HTTP. Holds no driver, so each platform brings its own connection.
/// </summary>
public abstract class SqliteDialectPlatformBase : DatabasePlatformBase
{
    /// <summary>
    /// The condition on <c>sqlite_schema AS m</c> that keeps the engine's own tables out. Pragma
    /// functions are joined after it, so they are never called for a table it excludes.
    /// </summary>
    protected virtual string UserObjects => """m.name NOT LIKE 'sqlite\_%' ESCAPE '\'""";

    // EXPLAIN QUERY PLAN has no run-time counterpart, so only estimated plans are offered.
    public override PlanSupport PlanSupport => PlanSupport.Estimated;

    private static readonly HashSet<string> Explainable = new(StringComparer.Ordinal)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "REPLACE", "WITH", "VALUES",
    };

    public override async Task<ExecutionPlan> ExplainAsync(
        DbConnection connection, string sql, PlanMode mode, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        if (mode == PlanMode.Actual)
        {
            throw new NotSupportedException($"{DisplayName} has no actual plans; use the estimated plan.");
        }

        var plans = await ExplainEachAsync(
            connection, sql, mode, Explainable, statement => $"EXPLAIN QUERY PLAN {statement}", ReadRowsAsync, onMessage, cancellationToken)
            .ConfigureAwait(false);
        return SqlitePlanParser.Parse([.. plans.Select(plan => (plan.Statement, plan.Plan))]);

        static async Task<IReadOnlyList<(int Id, int Parent, string Detail)>> ReadRowsAsync(DbDataReader reader, CancellationToken cancellationToken)
        {
            var rows = new List<(int, int, string)>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((reader.GetInt32(0), reader.GetInt32(1), reader.GetString(3)));
            }

            return rows;
        }
    }

    // SQLite stores any value in any column; the declared type is only an affinity.
    public override bool ValueTypesVaryByRow => true;

    protected override string ObjectsSql =>
        $"""
        SELECT NULL, m.name, CASE m.type WHEN 'view' THEN 'V' ELSE 'T' END
        FROM sqlite_schema AS m
        WHERE m.type IN ('table', 'view') AND {UserObjects}
        """;

    protected override string ColumnsSql =>
        $"""
        SELECT NULL, m.name, p.name, p.type, CASE WHEN p."notnull" = 0 THEN 1 ELSE 0 END, p.cid + 1
        FROM sqlite_schema AS m
        JOIN pragma_table_info(m.name) AS p
        WHERE m.type IN ('table', 'view') AND {UserObjects}
        """;

    protected override string PrimaryKeysSql =>
        $"""
        SELECT NULL, m.name, p.name
        FROM sqlite_schema AS m
        JOIN pragma_table_info(m.name) AS p
        WHERE m.type = 'table' AND {UserObjects} AND p.pk > 0
        """;

    // A foreign key that names no columns references the target's primary key, in key order.
    protected override string ForeignKeysSql =>
        $"""
        SELECT m.name || '#' || f.id, NULL, m.name, f."from", NULL, f."table",
               coalesce(f."to", (SELECT t.name FROM pragma_table_info(f."table") AS t WHERE t.pk = f.seq + 1)), f.seq
        FROM sqlite_schema AS m
        JOIN pragma_foreign_key_list(m.name) AS f
        WHERE m.type = 'table' AND {UserObjects}
        """;

    // SQLite reports check constraints only inside the table's own CREATE statement, so none are
    // listed, and primary and foreign keys have no name to report.
    protected override string TableItemsSql =>
        $"""
        SELECT NULL, m.name, 'I', i.name, CASE i."unique" WHEN 1 THEN 'unique index' ELSE 'index' END,
               coalesce(c.name, '(expression)') || CASE c."desc" WHEN 1 THEN ' DESC' ELSE '' END, NULL, 0, c.seqno, NULL,
               CASE i.partial WHEN 1 THEN 'partial' END
        FROM sqlite_schema AS m
        JOIN pragma_index_list(m.name) AS i
        JOIN pragma_index_xinfo(i.name) AS c ON c."key" = 1
        WHERE m.type = 'table' AND {UserObjects} AND (@table IS NULL OR m.name = @table)
        UNION ALL
        SELECT NULL, m.name, 'P', 'PRIMARY KEY', 'primary key', p.name, NULL, 0, p.pk, NULL, NULL
        FROM sqlite_schema AS m
        JOIN pragma_table_info(m.name) AS p ON p.pk > 0
        WHERE m.type = 'table' AND {UserObjects} AND (@table IS NULL OR m.name = @table)
        UNION ALL
        SELECT NULL, m.name, 'U', i.name, 'unique key', c.name, NULL, 0, c.seqno, NULL, NULL
        FROM sqlite_schema AS m
        JOIN pragma_index_list(m.name) AS i ON i.origin = 'u'
        JOIN pragma_index_info(i.name) AS c
        WHERE m.type = 'table' AND {UserObjects} AND (@table IS NULL OR m.name = @table)
        UNION ALL
        SELECT NULL, m.name, 'F', m.name || '#' || f.id, 'foreign key', f."from",
               coalesce(f."to", (SELECT t.name FROM pragma_table_info(f."table") AS t WHERE t.pk = f.seq + 1)), 0, f.seq, f."table",
               CASE f.on_delete WHEN 'NO ACTION' THEN '' ELSE 'on delete ' || lower(f.on_delete) || ' ' END
               || CASE f.on_update WHEN 'NO ACTION' THEN '' ELSE 'on update ' || lower(f.on_update) || ' ' END
        FROM sqlite_schema AS m
        JOIN pragma_foreign_key_list(m.name) AS f
        WHERE m.type = 'table' AND {UserObjects} AND (@table IS NULL OR m.name = @table)
        """;

    protected override string ColumnDetailsSql =>
        """
        SELECT name, type, CASE "notnull" WHEN 0 THEN 1 ELSE 0 END, dflt_value,
               CASE hidden WHEN 2 THEN 'generated virtual' WHEN 3 THEN 'generated stored' END, NULL
        FROM pragma_table_xinfo(@table) WHERE hidden <> 1 ORDER BY cid
        """;

    public override async Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
        await using var command = CreateCommand(connection, schemaObject.Kind == SchemaObjectKind.Table
            ? """
              SELECT sql || ';' FROM sqlite_schema
              WHERE tbl_name = @name AND type IN ('table', 'index', 'trigger') AND sql IS NOT NULL
              ORDER BY CASE type WHEN 'table' THEN 0 WHEN 'index' THEN 1 ELSE 2 END, name
              """
            : "SELECT sql || ';' FROM sqlite_schema WHERE type = 'view' AND name = @name");
        AddParameter(command, "@name", schemaObject.Name);
        return await ReadDefinitionsAsync(command, 0, cancellationToken).ConfigureAwait(false);
    }
}
