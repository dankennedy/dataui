using System.Data.Common;
using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Schema;

namespace DataUi.Core.Platforms;

/// <summary>
/// Everything that differs between database engines. Platforms are compiled in and registered in
/// the app's composition root (decision 0003); derive from <see cref="DatabasePlatformBase"/>.
/// </summary>
public interface IDatabasePlatform
{
    DatabasePlatformKind Kind { get; }

    string DisplayName { get; }

    IReadOnlyList<AuthenticationKind> AuthenticationKinds { get; }

    /// <summary>Null for file-based platforms.</summary>
    int? DefaultPort { get; }

    bool IsFileBased { get; }

    /// <summary>Whether objects are grouped in schemas below a database (SQL Server).</summary>
    bool HasSchemas { get; }

    /// <summary>Opens a connection on <paramref name="database"/> (or the profile's default).</summary>
    /// <param name="password">The resolved password for password authentication, else null.</param>
    Task<DbConnection> OpenAsync(ConnectionProfile profile, string? database, string? password, CancellationToken cancellationToken);

    /// <summary>
    /// The database to list databases from, when it differs from the one the profile connects to;
    /// null to use the profile's database.
    /// </summary>
    string? CatalogDatabase { get; }

    Task<IReadOnlyList<string>> GetDatabasesAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>Tables, views and routines (with columns) of the connection's current database.</summary>
    Task<IReadOnlyList<SchemaObject>> GetSchemaObjectsAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>
    /// How to restore a dump into a new database with this platform's own tool. Throws
    /// <see cref="NotSupportedException"/> where restoring is not offered (SQLite).
    /// </summary>
    Task<Restore.RestorePlan> CreateRestorePlanAsync(Restore.RestoreRequest request, string? password, CancellationToken cancellationToken);

    /// <summary>The current database's declared foreign keys.</summary>
    Task<IReadOnlyList<SchemaRelationship>> GetRelationshipsAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>The indexes, keys and constraints of every table in the connection's current database.</summary>
    Task<IReadOnlyList<TableItem>> GetTableItemsAsync(DbConnection connection, CancellationToken cancellationToken);

    /// <summary>Describes one object of the connection's current database from the server's catalog.</summary>
    Task<ObjectDetails> DescribeAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken);

    /// <summary>
    /// The source of a view or routine in the connection's current database, as a script that
    /// recreates it; null when the server will not show it (encrypted, or no permission). Overloaded
    /// routines return every overload.
    /// </summary>
    Task<string?> GetDefinitionAsync(DbConnection connection, SchemaObject schemaObject, CancellationToken cancellationToken);

    /// <summary>Routes server messages (PRINT, notices, warnings) to <paramref name="onMessage"/> until disposed.</summary>
    IDisposable SubscribeToMessages(DbConnection connection, Action<ExecutionMessage> onMessage);

    /// <summary>
    /// True when the driver's synchronous calls must be used to run a batch (on a background thread),
    /// because its asynchronous ones cannot be cancelled reliably.
    /// </summary>
    bool ExecutesSynchronously { get; }

    /// <summary>
    /// Stops the statement running on <paramref name="connection"/>, from another thread, for drivers
    /// that do not stop a running statement when its cancellation token fires.
    /// </summary>
    void Interrupt(DbConnection connection);

    /// <summary>Hooks per-statement events on a command (e.g. rows affected) until disposed.</summary>
    IDisposable PrepareCommand(DbCommand command, Action<ExecutionMessage> onMessage);

    /// <summary>
    /// Whether an open session can switch database in place and keep its state. When false, the
    /// session is reopened on the new database and the user is told its state was reset.
    /// </summary>
    bool SupportsChangeDatabase { get; }

    /// <summary>
    /// True when a column's values may differ in type from row to row (SQLite), so results must check
    /// each value's type rather than trust the column's declared type.
    /// </summary>
    bool ValueTypesVaryByRow { get; }

    /// <summary>The CLR type results store a column as; normally the provider's field type.</summary>
    Type GetFieldType(DbDataReader reader, int ordinal);

    /// <summary>
    /// Reads a non-null value the platform's own way where the provider's value is unusable (MySQL
    /// zero dates). Called only for columns stored as boxed values; false takes the provider's value.
    /// </summary>
    bool TryReadValue(DbDataReader reader, int ordinal, out object? value);

    /// <summary>True when <see cref="PrepareCommand"/> already reports rows affected per statement.</summary>
    bool ReportsRowsAffectedPerStatement { get; }

    /// <summary>Formats a driver error for the Messages output, including position where known.</summary>
    string DescribeError(Exception exception);

    /// <summary>Which plan modes <see cref="ExplainAsync"/> can capture.</summary>
    Plans.PlanSupport PlanSupport { get; }

    /// <summary>
    /// Captures the plan of every statement in <paramref name="sql"/> on the session's connection,
    /// leaving its options as they were. An actual plan runs the statements; their rows are read
    /// and discarded.
    /// </summary>
    Task<Plans.ExecutionPlan> ExplainAsync(
        DbConnection connection, string sql, Plans.PlanMode mode, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken);

    /// <summary>Row counts and statistics freshness for the given tables; tables it cannot read are left out.</summary>
    Task<IReadOnlyList<Plans.TableStatistics>> GetTableStatisticsAsync(
        DbConnection connection, IReadOnlyList<(string? Schema, string Table)> tables, CancellationToken cancellationToken);
}
