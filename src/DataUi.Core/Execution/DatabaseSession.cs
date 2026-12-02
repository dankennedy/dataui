using System.Data;
using System.Data.Common;
using System.Diagnostics;
using DataUi.Core.Connections;
using DataUi.Core.Platforms;
using DataUi.Core.Results;
using DataUi.Core.Storage;

namespace DataUi.Core.Execution;

/// <summary>
/// One console's database session: a single connection opened on first use and kept until the
/// console closes, so temp tables, variables and SET options survive between runs (decision 0008).
/// Runs are serialised; callers get messages through a callback on a background thread.
/// </summary>
public sealed class DatabaseSession : IAsyncDisposable
{
    private readonly ConnectionFactory connections;
    private readonly IQueryHistoryStore history;
    private readonly IDatabasePlatform platform;
    private readonly SemaphoreSlim gate = new(1, 1);
    private DbConnection? connection;
    private bool hasConnectedBefore;

    public DatabaseSession(ConnectionProfile profile, string? database, ConnectionFactory connections, IQueryHistoryStore history)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(connections);
        Profile = profile;
        Database = database ?? profile.Database;
        this.connections = connections;
        this.history = history;
        platform = connections.Platforms.Get(profile.Platform);
    }

    public ConnectionProfile Profile { get; }

    /// <summary>The database runs target; follows <c>USE</c> statements after each run.</summary>
    public string? Database { get; private set; }

    public bool IsOpen => connection?.State == ConnectionState.Open;

    public async Task<ExecutionResult> ExecuteAsync(
        string sql, ExecutionOptions options, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onMessage);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();
        var resultSets = new List<ResultSet>();
        long rowsFetched = 0;
        ExecutionResult result;
        try
        {
            var open = await EnsureOpenAsync(onMessage, cancellationToken).ConfigureAwait(false);
            using var messages = platform.SubscribeToMessages(open, onMessage);
            rowsFetched = await RunAsync(open, sql, options, resultSets, onMessage, cancellationToken).ConfigureAwait(false);
            Database = NullIfEmpty(open.Database) ?? Database;
            result = new(ExecutionStatus.Succeeded, resultSets, stopwatch.Elapsed, rowsFetched, null, Database);
        }
        catch (Exception exception) when (IsCancellation(exception, cancellationToken))
        {
            onMessage(ExecutionMessage.Warning("Execution cancelled."));
            result = new(ExecutionStatus.Cancelled, resultSets, stopwatch.Elapsed, CountRows(resultSets), null, Database);
        }
        catch (DbException exception)
        {
            var description = platform.DescribeError(exception);
            onMessage(ExecutionMessage.Error(description));
            result = new(ExecutionStatus.Failed, resultSets, stopwatch.Elapsed, CountRows(resultSets), description, Database);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Sign-in failures (Entra, Azure CLI not logged in) surface as non-DbException types.
            onMessage(ExecutionMessage.Error(exception.Message));
            result = new(ExecutionStatus.Failed, resultSets, stopwatch.Elapsed, CountRows(resultSets), exception.Message, Database);
        }
        finally
        {
            gate.Release();
        }

        await RecordHistoryAsync(sql, startedAt, result).ConfigureAwait(false);
        return result;
    }

    /// <summary>Points the session at another database, reopening it if the server will not switch in place.</summary>
    public async Task ChangeDatabaseAsync(string database, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        ArgumentNullException.ThrowIfNull(onMessage);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connection is { State: ConnectionState.Open } open)
            {
                try
                {
                    await open.ChangeDatabaseAsync(database, cancellationToken).ConfigureAwait(false);
                }
                catch (DbException)
                {
                    await CloseAsync().ConfigureAwait(false);
                    Database = database;
                    await EnsureOpenAsync(onMessage, cancellationToken).ConfigureAwait(false);
                    onMessage(ExecutionMessage.Warning(
                        $"The server cannot switch database on an open session; opened a new session on {database}. Session state was reset."));
                    return;
                }
            }

            Database = database;
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        gate.Dispose();
    }

    private async Task<DbConnection> EnsureOpenAsync(Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        if (connection is { State: ConnectionState.Open } open)
        {
            return open;
        }

        if (connection is not null)
        {
            await CloseAsync().ConfigureAwait(false);
        }

        connection = await connections.OpenAsync(Profile, Database, cancellationToken).ConfigureAwait(false);
        Database = NullIfEmpty(connection.Database) ?? Database;
        onMessage(ExecutionMessage.Info(hasConnectedBefore
            ? $"The session to {Profile.Name} was lost; reconnected. Session state was reset."
            : $"Connected to {Profile.Name}{(Database is null ? string.Empty : $" ({Database})")}, server {connection.ServerVersion}."));
        hasConnectedBefore = true;
        return connection;
    }

    private async Task<long> RunAsync(
        DbConnection open,
        string sql,
        ExecutionOptions options,
        List<ResultSet> resultSets,
        Action<ExecutionMessage> onMessage,
        CancellationToken cancellationToken)
    {
        await using var command = open.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 0; // Runs until finished or cancelled by the user.
        using var commandHooks = platform.PrepareCommand(command, onMessage);

        long rowsFetched = 0;
        int recordsAffected;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            do
            {
                if (reader.FieldCount == 0)
                {
                    continue;
                }

                var resultSet = await ReadResultSetAsync(reader, resultSets.Count, options.RowLimit, cancellationToken).ConfigureAwait(false);
                resultSets.Add(resultSet);
                rowsFetched += resultSet.RowCount;
                onMessage(ExecutionMessage.Info(resultSet.HasMoreRows
                    ? $"Result {resultSet.Index + 1}: {resultSet.RowCount:N0} rows fetched (limit reached; more rows available)."
                    : $"Result {resultSet.Index + 1}: {resultSet.RowCount:N0} rows."));
            }
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

            await reader.CloseAsync().ConfigureAwait(false);
            recordsAffected = reader.RecordsAffected;
        }

        if (!platform.ReportsRowsAffectedPerStatement && recordsAffected >= 0)
        {
            onMessage(ExecutionMessage.Info($"{recordsAffected:N0} rows affected."));
        }

        return rowsFetched;
    }

    private static async Task<ResultSet> ReadResultSetAsync(
        DbDataReader reader, int index, int? rowLimit, CancellationToken cancellationToken)
    {
        var fieldCount = reader.FieldCount;
        var columns = new ResultColumn[fieldCount];
        for (var ordinal = 0; ordinal < fieldCount; ordinal++)
        {
            columns[ordinal] = new ResultColumn(
                ordinal, reader.GetName(ordinal), reader.GetDataTypeName(ordinal), reader.GetFieldType(ordinal));
        }

        var resultSet = new ResultSet(index, columns);
        var limit = rowLimit ?? int.MaxValue;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (resultSet.RowCount >= limit)
            {
                // Remaining rows are discarded by NextResult so later statements in the batch still run.
                resultSet.MarkHasMoreRows();
                break;
            }

            resultSet.AddRow(ReadRow(reader, columns));
        }

        return resultSet;
    }

    private static object?[] ReadRow(DbDataReader reader, ResultColumn[] columns)
    {
        var values = new object?[columns.Length];
        try
        {
            reader.GetValues(values!);
        }
        catch (Exception exception) when (exception is InvalidCastException or NotSupportedException or FileNotFoundException or InvalidOperationException)
        {
            // Some provider types (e.g. SQL Server spatial UDTs) need assemblies we do not ship.
            for (var ordinal = 0; ordinal < values.Length; ordinal++)
            {
                try
                {
                    values[ordinal] = reader.GetValue(ordinal);
                }
                catch (Exception columnException) when (columnException is InvalidCastException or NotSupportedException or FileNotFoundException or InvalidOperationException)
                {
                    values[ordinal] = $"<unreadable {columns[ordinal].DataTypeName}>";
                }
            }
        }

        for (var ordinal = 0; ordinal < values.Length; ordinal++)
        {
            if (values[ordinal] is DBNull)
            {
                values[ordinal] = null;
            }
        }

        return values;
    }

    private async Task RecordHistoryAsync(string sql, DateTimeOffset startedAt, ExecutionResult result)
    {
        try
        {
            await history.AddAsync(new QueryHistoryEntry(
                Profile.Id, result.DatabaseAfter, sql, startedAt, result.Duration, result.RowsFetched, result.Status, result.ErrorMessage))
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or IOException)
        {
            // History is a convenience; failing to record it must not fail the user's query.
            Trace.TraceWarning($"Could not record query history: {exception.Message}");
        }
    }

    private async Task CloseAsync()
    {
        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            connection = null;
        }
    }

    private static bool IsCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException || (cancellationToken.IsCancellationRequested && exception is DbException);

    private static long CountRows(List<ResultSet> resultSets) => resultSets.Sum(resultSet => (long)resultSet.RowCount);

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
