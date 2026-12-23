using System.Data.Common;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Schema;

namespace DataUi.Core.Platforms;

/// <summary>Shared behaviour so a platform only supplies its driver, auth and introspection SQL.</summary>
public abstract class DatabasePlatformBase : IDatabasePlatform
{
    public abstract DatabasePlatformKind Kind { get; }

    public abstract string DisplayName { get; }

    public abstract IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; }

    public virtual int? DefaultPort => null;

    public virtual bool IsFileBased => false;

    public virtual bool HasSchemas => false;

    public virtual bool ReportsRowsAffectedPerStatement => false;

    public virtual bool SupportsChangeDatabase => true;

    public virtual bool ValueTypesVaryByRow => false;

    public virtual bool ExecutesSynchronously => false;

    /// <summary>Nothing by default: the server platforms' drivers cancel through the token.</summary>
    public virtual void Interrupt(DbConnection connection)
    {
    }

    public virtual Type GetFieldType(DbDataReader reader, int ordinal) => reader.GetFieldType(ordinal);

    public virtual bool TryReadValue(DbDataReader reader, int ordinal, out object? value)
    {
        value = null;
        return false;
    }

    public virtual string? CatalogDatabase => null;

    public virtual Plans.PlanSupport PlanSupport => Plans.PlanSupport.None;

    public virtual Task<Plans.ExecutionPlan> ExplainAsync(
        DbConnection connection, string sql, Plans.PlanMode mode, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Execution plans are not available for {DisplayName}.");

    public virtual Task<IReadOnlyList<Plans.TableStatistics>> GetTableStatisticsAsync(
        DbConnection connection, IReadOnlyList<(string? Schema, string Table)> tables, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Plans.TableStatistics>>([]);

    /// <summary>
    /// Explains each statement of <paramref name="sql"/> on its own, for engines whose EXPLAIN takes
    /// one statement. Statements EXPLAIN does not accept (first word not in <paramref name="explainable"/>)
    /// are run for an actual plan, so later statements see their effect, and skipped for an estimated one.
    /// </summary>
    protected async Task<List<(string Statement, T Plan)>> ExplainEachAsync<T>(
        DbConnection connection,
        string sql,
        Plans.PlanMode mode,
        IReadOnlySet<string> explainable,
        Func<string, string> explainSql,
        Func<DbDataReader, CancellationToken, Task<T>> readPlan,
        Action<ExecutionMessage> onMessage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(explainable);
        ArgumentNullException.ThrowIfNull(explainSql);
        ArgumentNullException.ThrowIfNull(readPlan);
        ArgumentNullException.ThrowIfNull(onMessage);
        var plans = new List<(string, T)>();
        foreach (var statement in Formatting.SqlStatements.Split(sql, Kind))
        {
            if (!explainable.Contains(Formatting.SqlStatements.FirstWord(statement, Kind)))
            {
                var summary = statement.Split('\n')[0].Trim();
                if (mode == Plans.PlanMode.Actual)
                {
                    await RunAndDiscardAsync(connection, statement, cancellationToken).ConfigureAwait(false);
                    onMessage(ExecutionMessage.Info($"Ran without a plan: {summary}"));
                }
                else
                {
                    onMessage(ExecutionMessage.Info($"No plan for: {summary}"));
                }

                continue;
            }

            await using var command = CreateCommand(connection, explainSql(statement));
            command.CommandTimeout = 0;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            plans.Add((statement, await readPlan(reader, cancellationToken).ConfigureAwait(false)));
        }

        return plans;
    }

    /// <summary>Reads the first column of every row as text, joined by line breaks (one-column EXPLAIN output).</summary>
    protected static async Task<string> ReadTextAsync(DbDataReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var lines = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lines.Add(reader.GetValue(0).ToString() ?? string.Empty);
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Runs one statement and reads every result to the end, discarding the rows, as an actual plan
    /// runs statements that have no plan of their own (SET, CREATE TEMP TABLE) so later ones see their effect.
    /// </summary>
    protected static async Task RunAndDiscardAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, sql);
        command.CommandTimeout = 0;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        do
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
            }
        }
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Lists objects in the current database. Columns, in order: schema (nullable), name, and a
    /// kind code: <c>T</c> table, <c>V</c> view, <c>P</c> procedure, <c>F</c> function, <c>R</c> function
    /// returning rows.
    /// </summary>
    protected abstract string ObjectsSql { get; }

    /// <summary>
    /// Lists table and view columns in the current database. Columns, in order: schema (nullable),
    /// object name, column name, display type, is nullable (bool or 0/1), ordinal.
    /// </summary>
    protected abstract string ColumnsSql { get; }

    protected abstract string DatabasesSql { get; }

    /// <summary>Lists primary key columns in the current database: schema (nullable), table, column.</summary>
    protected abstract string PrimaryKeysSql { get; }

    /// <summary>
    /// Lists foreign key columns in the current database: constraint name, schema (nullable), table,
    /// column, referenced schema (nullable), referenced table, referenced column, position in the key.
    /// </summary>
    protected abstract string ForeignKeysSql { get; }

    /// <summary>
    /// Lists indexes, keys and constraints, one row per column of each (one row with a null column
    /// when it has none), for the table given by the parameters <c>@schema</c> and <c>@table</c>, or
    /// for every table when <c>@table</c> is null. Columns, in order: schema (nullable), table, kind
    /// code, name, type in words, column (nullable), referenced column (nullable), is an included
    /// column (0/1), position, referenced table (nullable), detail (nullable). Kind codes: <c>I</c>
    /// index, <c>P</c> primary key, <c>U</c> unique key, <c>F</c> foreign key, <c>C</c> check,
    /// <c>D</c> default, <c>X</c> exclusion.
    /// </summary>
    protected abstract string TableItemsSql { get; }

    /// <summary>
    /// Lists the columns of the object given by the parameters <c>@schema</c> and <c>@table</c>, in
    /// order: name, display type, is nullable (bool or 0/1), default (nullable), identity or
    /// computed expression (nullable), collation (nullable).
    /// </summary>
    protected abstract string ColumnDetailsSql { get; }

    public abstract Task<DbConnection> OpenAsync(
        ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken);

    public virtual async Task<IReadOnlyList<string>> GetDatabasesAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var databases = new List<string>();
        await using var command = CreateCommand(connection, DatabasesSql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            databases.Add(reader.GetString(0));
        }

        return databases;
    }

    public virtual async Task<IReadOnlyList<SchemaObject>> GetSchemaObjectsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var columnsByObject = new Dictionary<(string? Schema, string Name), List<SchemaColumn>>();
        await using (var command = CreateCommand(connection, ColumnsSql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = (NullableString(reader, 0), reader.GetString(1));
                if (!columnsByObject.TryGetValue(key, out var columns))
                {
                    columns = [];
                    columnsByObject.Add(key, columns);
                }

                columns.Add(new SchemaColumn(
                    reader.GetString(2),
                    NullableString(reader, 3) ?? string.Empty,
                    Convert.ToBoolean(reader.GetValue(4), System.Globalization.CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(5), System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        var primaryKeys = new HashSet<(string? Schema, string Table, string Column)>();
        await using (var command = CreateCommand(connection, PrimaryKeysSql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                primaryKeys.Add((NullableString(reader, 0), reader.GetString(1), reader.GetString(2)));
            }
        }

        var objects = new List<SchemaObject>();
        await using (var command = CreateCommand(connection, ObjectsSql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var schema = NullableString(reader, 0);
                var name = reader.GetString(1);
                var kind = reader.GetString(2).Trim() switch
                {
                    "T" => SchemaObjectKind.Table,
                    "V" => SchemaObjectKind.View,
                    "P" => SchemaObjectKind.Procedure,
                    "R" => SchemaObjectKind.TableFunction,
                    _ => SchemaObjectKind.Function,
                };
                IReadOnlyList<SchemaColumn> columns = columnsByObject.TryGetValue((schema, name), out var found)
                    ? [.. found.OrderBy(column => column.Ordinal)
                        .Select(column => primaryKeys.Contains((schema, name, column.Name)) ? column with { IsPrimaryKey = true } : column)]
                    : [];
                objects.Add(new SchemaObject(schema, name, kind, columns));
            }
        }

        return objects;
    }

    public virtual Task<Restore.RestorePlan> CreateRestorePlanAsync(Restore.RestoreRequest request, string? password, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"Restoring is not available for {DisplayName}.");

    /// <summary>
    /// Writes a credential file only this user can read, for a tool that takes its secret from a
    /// file; the restore deletes it afterwards.
    /// </summary>
    protected static string WriteSecretFile(string contents, string extension)
    {
        var folder = Path.Combine(Path.GetTempPath(), "DataUi");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}{extension}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var writer = new StreamWriter(path, new System.Text.UTF8Encoding(false), options))
        {
            writer.Write(contents);
        }

        return path;
    }

    public virtual async Task<IReadOnlyList<SchemaRelationship>> GetRelationshipsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var rows = new List<(string Name, string? Schema, string Table, string Column, string? ToSchema, string ToTable, string ToColumn, long Position)>();
        await using (var command = CreateCommand(connection, ForeignKeysSql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetString(0), NullableString(reader, 1), reader.GetString(2), reader.GetString(3),
                    NullableString(reader, 4), reader.GetString(5), reader.GetString(6),
                    Convert.ToInt64(reader.GetValue(7), System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return [.. rows
            .GroupBy(row => (row.Name, row.Schema, row.Table))
            .Select(key =>
            {
                var ordered = key.OrderBy(row => row.Position).ToList();
                return new SchemaRelationship(
                    key.Key.Name, key.Key.Schema, key.Key.Table, [.. ordered.Select(row => row.Column)],
                    ordered[0].ToSchema, ordered[0].ToTable, [.. ordered.Select(row => row.ToColumn)]);
            })];
    }

    public Task<IReadOnlyList<TableItem>> GetTableItemsAsync(DbConnection connection, CancellationToken cancellationToken) =>
        ReadTableItemsAsync(connection, null, null, cancellationToken);

    public async Task<ObjectDetails> DescribeAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(schemaObject);
        var columns = new List<ColumnDetail>();
        if (schemaObject.Kind is SchemaObjectKind.Table or SchemaObjectKind.View or SchemaObjectKind.TableFunction)
        {
            await using var command = CreateCommand(connection, ColumnDetailsSql);
            AddParameter(command, "@schema", schemaObject.Schema);
            AddParameter(command, "@table", schemaObject.Name);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                columns.Add(new ColumnDetail(
                    reader.GetString(0),
                    NullableString(reader, 1) ?? string.Empty,
                    Convert.ToBoolean(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture),
                    NullableString(reader, 3),
                    NullableString(reader, 4),
                    NullableString(reader, 5)));
            }
        }

        var items = schemaObject.Kind is SchemaObjectKind.Table or SchemaObjectKind.View
            ? await ReadTableItemsAsync(connection, schemaObject.Schema, schemaObject.Name, cancellationToken).ConfigureAwait(false)
            : [];
        IReadOnlyList<SchemaRelationship> referencedBy = schemaObject.Kind == SchemaObjectKind.Table
            ? [.. (await GetRelationshipsAsync(connection, cancellationToken).ConfigureAwait(false))
                .Where(key => string.Equals(key.ToTable, schemaObject.Name, StringComparison.OrdinalIgnoreCase) && key.ToSchema == schemaObject.Schema)]
            : [];
        var definition = schemaObject.Kind == SchemaObjectKind.Table
            ? null
            : await GetDefinitionAsync(connection, schemaObject, cancellationToken).ConfigureAwait(false);
        return new ObjectDetails(columns, items, referencedBy, definition);
    }

    private async Task<IReadOnlyList<TableItem>> ReadTableItemsAsync(
        DbConnection connection, string? schema, string? table, CancellationToken cancellationToken)
    {
        var rows = new List<(string? Schema, string Table, string Code, string Name, string Type, string? Column, string? ToColumn, bool Included, long Position, string? ToTable, string? Detail)>();
        await using (var command = CreateCommand(connection, TableItemsSql))
        {
            AddParameter(command, "@schema", schema);
            AddParameter(command, "@table", table);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    NullableString(reader, 0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    NullableString(reader, 5), NullableString(reader, 6),
                    Convert.ToBoolean(reader.GetValue(7), System.Globalization.CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(8), System.Globalization.CultureInfo.InvariantCulture),
                    NullableString(reader, 9), NullableString(reader, 10)));
            }
        }

        return [.. rows
            .GroupBy(row => (row.Schema, row.Table, row.Code, row.Name))
            .Select(item =>
            {
                var first = item.First();
                var ordered = item.OrderBy(row => row.Position).ToList();
                var included = Join(ordered.Where(row => row.Included).Select(row => row.Column));
                string?[] details =
                [
                    first.ToTable is null ? null : $"references {first.ToTable} ({Join(ordered.Select(row => row.ToColumn))})",
                    included.Length == 0 ? null : $"include ({included})",
                    first.Detail?.Trim(),
                ];
                var detail = string.Join(' ', details.Where(part => !string.IsNullOrEmpty(part)));
                return new TableItem(
                    item.Key.Schema, item.Key.Table, item.Key.Name, KindOf(item.Key.Code), first.Type,
                    Join(ordered.Where(row => !row.Included).Select(row => row.Column)), detail.Length == 0 ? null : detail);
            })
            .OrderBy(item => item.Kind)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)];

        static string Join(IEnumerable<string?> columns) => string.Join(", ", columns.OfType<string>());

        static TableItemKind KindOf(string code) => code switch
        {
            "I" => TableItemKind.Index,
            "P" => TableItemKind.PrimaryKey,
            "U" => TableItemKind.UniqueKey,
            "F" => TableItemKind.ForeignKey,
            "C" => TableItemKind.Check,
            "D" => TableItemKind.Default,
            "X" => TableItemKind.Exclusion,
            _ => throw new InvalidOperationException($"Unknown table item code '{code}'."),
        };
    }

    public virtual IDisposable SubscribeToMessages(DbConnection connection, Action<ExecutionMessage> onMessage) =>
        NoopDisposable.Instance;

    public virtual IDisposable PrepareCommand(DbCommand command, Action<ExecutionMessage> onMessage) =>
        NoopDisposable.Instance;

    public virtual string DescribeError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Message;
    }

    public abstract Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken);

    /// <summary>Joins the non-null values of column <paramref name="ordinal"/>, one definition per row.</summary>
    protected static async Task<string?> ReadDefinitionsAsync(DbCommand command, int ordinal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var definitions = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(ordinal))
            {
                definitions.Add(reader.GetString(ordinal).Trim());
            }
        }

        return definitions.Count == 0 ? null : string.Join(Environment.NewLine + Environment.NewLine, definitions);
    }

    protected static void AddParameter(DbCommand command, string name, object? value)
    {
        ArgumentNullException.ThrowIfNull(command);
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    protected static DbCommand CreateCommand(DbConnection connection, string sql)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static string? NullableString(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    protected sealed class NoopDisposable : IDisposable
    {
        public static NoopDisposable Instance { get; } = new();

        public void Dispose()
        {
        }
    }

    /// <summary>Runs <see cref="Action"/> on dispose; used to unhook driver events.</summary>
    protected sealed class Unsubscriber(Action unsubscribe) : IDisposable
    {
        public void Dispose() => unsubscribe();
    }
}
