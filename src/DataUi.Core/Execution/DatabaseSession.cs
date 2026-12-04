using System.Data;
using System.Data.Common;
using System.Diagnostics;
using DataUi.Core.Connections;
using DataUi.Core.Export;
using DataUi.Core.Plans;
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
    // Rows are published in batches: big enough to keep locking cheap, flushed on a short timer so
    // a slow trickle of rows still reaches the grid promptly.
    private const int PublishBatchSize = 500;
    private static readonly TimeSpan PublishInterval = TimeSpan.FromMilliseconds(50);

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

    /// <summary>The server's version as the driver reports it, once connected.</summary>
    public string? ServerVersion { get; private set; }

    public bool IsOpen => connection?.State == ConnectionState.Open;

    /// <param name="onResultSet">
    /// Called on the reader thread as each result set starts, before its rows arrive, so callers can
    /// show rows while they stream in.
    /// </param>
    public Task<ExecutionResult> ExecuteAsync(
        string sql,
        ExecutionOptions options,
        Action<ExecutionMessage> onMessage,
        CancellationToken cancellationToken,
        Action<ResultSet>? onResultSet = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var resultSets = new List<ResultSet>();
        return RunBatchAsync(
            sql,
            onMessage,
            resultSets,
            () => CountRows(resultSets),
            async (reader, index, synchronous, report, token) =>
            {
                var resultSet = CreateResultSet(reader, index, platform);
                resultSets.Add(resultSet);
                onResultSet?.Invoke(resultSet);
                await ReadRowsAsync(reader, resultSet, options.RowLimit, synchronous, token).ConfigureAwait(false);
                resultSet.MarkComplete();
                report(ExecutionMessage.Info(resultSet.HasMoreRows
                    ? $"Result {resultSet.Index + 1}: {resultSet.RowCount:N0} rows fetched (limit reached; more rows available)."
                    : $"Result {resultSet.Index + 1}: {resultSet.RowCount:N0} rows."));
                return resultSet.RowCount;
            },
            cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="sql"/> and writes every row of each result to a file (no row limit):
    /// the first to <paramref name="path"/>, later ones to name-2, name-3 and so on.
    /// </summary>
    /// <param name="onProgress">Called on the reader thread with the total rows written so far, every thousand rows.</param>
    public Task<ExecutionResult> ExportAsync(
        string sql, string path, ExportOptions options, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken,
        Action<long>? onProgress = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        long exported = 0;
        return RunBatchAsync(
            sql,
            onMessage,
            [],
            () => Interlocked.Read(ref exported),
            async (reader, index, synchronous, report, token) =>
            {
                var file = ResultExporter.PathFor(path, index);
                long before = Interlocked.Read(ref exported);
                var rows = await ResultExporter.WriteAsync(
                    reader, file, options, platform, synchronous,
                    written =>
                    {
                        Interlocked.Exchange(ref exported, before + written);
                        onProgress?.Invoke(before + written);
                    },
                    token).ConfigureAwait(false);
                Interlocked.Exchange(ref exported, before + rows);
                onProgress?.Invoke(before + rows);
                report(ExecutionMessage.Info($"Result {index + 1}: {rows:N0} rows exported to {file}"));
                return rows;
            },
            cancellationToken);
    }

    // Runs a batch under the session's gate with history, live messages, cancellation and error
    // reporting; <paramref name="consume"/> handles each result that has columns.
    private async Task<ExecutionResult> RunBatchAsync(
        string sql,
        Action<ExecutionMessage> onMessage,
        List<ResultSet> resultSets,
        Func<long> rowsSoFar,
        ResultConsumer consume,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(onMessage);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var startedAt = DateTimeOffset.Now;

        // Recorded before it runs, so a query that hangs or is killed is still in history.
        var historyId = await RecordStartAsync(sql, startedAt).ConfigureAwait(false);
        var stopwatch = Stopwatch.StartNew();
        ExecutionResult result;

        // Platforms may report errors as messages while the batch runs (SQL Server does, so they
        // show as they happen); any such error fails the run.
        string? firstError = null;
        void Report(ExecutionMessage message)
        {
            if (message.Severity == MessageSeverity.Error)
            {
                Interlocked.CompareExchange(ref firstError, message.Text, null);
            }

            onMessage(message);
        }

        try
        {
            var open = await EnsureOpenAsync(onMessage, cancellationToken).ConfigureAwait(false);
            using var messages = platform.SubscribeToMessages(open, Report);
            var rows = await RunAsync(open, sql, Report, consume, cancellationToken).ConfigureAwait(false);
            Database = NullIfEmpty(open.Database) ?? Database;
            result = firstError is null
                ? new(ExecutionStatus.Succeeded, resultSets, stopwatch.Elapsed, rows, null, Database)
                : new(ExecutionStatus.Failed, resultSets, stopwatch.Elapsed, rows, firstError, Database);
        }
        catch (Exception exception) when (IsCancellation(exception, cancellationToken))
        {
            onMessage(ExecutionMessage.Warning("Execution cancelled."));
            result = new(ExecutionStatus.Cancelled, resultSets, stopwatch.Elapsed, rowsSoFar(), null, Database);
        }
        catch (DbException exception)
        {
            var description = platform.DescribeError(exception);
            onMessage(ExecutionMessage.Error(description));
            result = new(ExecutionStatus.Failed, resultSets, stopwatch.Elapsed, rowsSoFar(), description, Database);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Sign-in failures (Entra, Azure CLI not logged in) and file errors surface as non-DbException types.
            onMessage(ExecutionMessage.Error(exception.Message));
            result = new(ExecutionStatus.Failed, resultSets, stopwatch.Elapsed, rowsSoFar(), exception.Message, Database);
        }
        finally
        {
            foreach (var resultSet in resultSets)
            {
                resultSet.MarkComplete();
            }

            gate.Release();
        }

        await RecordCompletionAsync(historyId, result).ConfigureAwait(false);
        return result;
    }

    /// <summary>Handles one result: reads its rows and returns how many.</summary>
    private delegate Task<long> ResultConsumer(DbDataReader reader, int index, bool synchronous, Action<ExecutionMessage> report, CancellationToken cancellationToken);

    /// <summary>
    /// Captures the plan of <paramref name="sql"/> on this session (so its temp tables and options
    /// apply), then reads statistics and DDL for the tables the plan reads. Tables are matched
    /// against <paramref name="schema"/> when given. Not recorded in query history.
    /// </summary>
    public async Task<PlanCaptureResult> ExplainAsync(
        string sql, PlanMode mode, DataUi.Core.Schema.DatabaseSchema? schema, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(onMessage);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var open = await EnsureOpenAsync(onMessage, cancellationToken).ConfigureAwait(false);
            ExecutionPlan plan;
            string? firstError = null;
            using (platform.SubscribeToMessages(open, message =>
            {
                if (message.Severity == MessageSeverity.Error)
                {
                    Interlocked.CompareExchange(ref firstError, message.Text, null);
                }

                onMessage(message);
            }))
            using (cancellationToken.Register(() => platform.Interrupt(open)))
            {
                plan = await platform.ExplainAsync(open, sql, mode, onMessage, cancellationToken).ConfigureAwait(false);
            }

            Database = NullIfEmpty(open.Database) ?? Database;
            if (firstError is not null && plan.Statements.Count == 0)
            {
                return new(ExecutionStatus.Failed, null, [], stopwatch.Elapsed, firstError);
            }

            var tables = await ReadTableContextAsync(open, plan, schema, onMessage, cancellationToken).ConfigureAwait(false);
            return new(ExecutionStatus.Succeeded, plan, tables, stopwatch.Elapsed, firstError);
        }
        catch (Exception exception) when (IsCancellation(exception, cancellationToken))
        {
            onMessage(ExecutionMessage.Warning("Cancelled."));
            return new(ExecutionStatus.Cancelled, null, [], stopwatch.Elapsed, null);
        }
        catch (Exception exception) when (exception is DbException or NotSupportedException or System.Xml.XmlException or System.Text.Json.JsonException or FormatException)
        {
            var description = exception is DbException ? platform.DescribeError(exception) : exception.Message;
            onMessage(ExecutionMessage.Error(description));
            return new(ExecutionStatus.Failed, null, [], stopwatch.Elapsed, description);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            onMessage(ExecutionMessage.Error(exception.Message));
            return new(ExecutionStatus.Failed, null, [], stopwatch.Elapsed, exception.Message);
        }
        finally
        {
            gate.Release();
        }
    }

    // Statistics and DDL are extras for the report: a table that cannot be read (permissions, a
    // temp table) is reported and left out rather than failing the plan.
    private async Task<IReadOnlyList<PlanTableContext>> ReadTableContextAsync(
        DbConnection open, ExecutionPlan plan, DataUi.Core.Schema.DatabaseSchema? schema, Action<ExecutionMessage> onMessage, CancellationToken cancellationToken)
    {
        var objects = PlanTables.Resolve(plan, schema);
        if (objects.Count == 0)
        {
            return [];
        }

        IReadOnlyList<TableStatistics> statistics = [];
        try
        {
            statistics = await platform.GetTableStatisticsAsync(open, [.. objects.Select(item => (item.Schema, item.Name))], cancellationToken).ConfigureAwait(false);
        }
        catch (DbException exception)
        {
            onMessage(ExecutionMessage.Warning($"Could not read table statistics: {platform.DescribeError(exception)}"));
        }

        var tables = new List<PlanTableContext>();
        foreach (var item in objects)
        {
            string? ddl = null;
            try
            {
                ddl = await platform.GetDefinitionAsync(open, item, cancellationToken).ConfigureAwait(false);
            }
            catch (DbException exception)
            {
                onMessage(ExecutionMessage.Warning($"Could not read the DDL of {item.Name}: {platform.DescribeError(exception)}"));
            }

            var itemStatistics = statistics.FirstOrDefault(entry => string.Equals(entry.Table, item.Name, StringComparison.OrdinalIgnoreCase)
                && (entry.Schema is null || item.Schema is null || string.Equals(entry.Schema, item.Schema, StringComparison.OrdinalIgnoreCase)));
            tables.Add(new PlanTableContext(item.Schema ?? itemStatistics?.Schema, item.Name, ddl, itemStatistics));
        }

        return tables;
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
                    if (!platform.SupportsChangeDatabase)
                    {
                        throw new NotSupportedException();
                    }

                    await open.ChangeDatabaseAsync(database, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is DbException or NotSupportedException)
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
        ServerVersion = connection.ServerVersion;
        onMessage(ExecutionMessage.Info(hasConnectedBefore
            ? $"The session to {Profile.Name} was lost; reconnected. Session state was reset."
            : $"Connected to {Profile.Name}{(Database is null ? string.Empty : $" ({Database})")}, server {connection.ServerVersion}."));
        hasConnectedBefore = true;
        return connection;
    }

    private async Task<long> RunAsync(
        DbConnection open,
        string sql,
        Action<ExecutionMessage> onMessage,
        ResultConsumer consume,
        CancellationToken cancellationToken)
    {
        await using var command = open.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 0; // Runs until finished or cancelled by the user.
        using var commandHooks = platform.PrepareCommand(command, onMessage);
        using var interrupt = cancellationToken.Register(() => platform.Interrupt(open));

        // Drivers do not watch the token on their synchronous calls; Cancel tells the server to stop.
        var synchronous = platform.ExecutesSynchronously;
        using var cancelOnServer = synchronous ? cancellationToken.Register(() => CancelOnServer(command)) : default;
        cancellationToken.ThrowIfCancellationRequested();

        long rowsFetched = 0;
        var results = 0;
        int recordsAffected;
        var reader = synchronous
            ? command.ExecuteReader()
            : await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            do
            {
                if (reader.FieldCount == 0)
                {
                    continue;
                }

                rowsFetched += await consume(reader, results++, synchronous, onMessage, cancellationToken).ConfigureAwait(false);
            }
            while (synchronous ? reader.NextResult() : await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

            await reader.CloseAsync().ConfigureAwait(false);
            recordsAffected = reader.RecordsAffected;
        }
        catch when (cancellationToken.IsCancellationRequested)
        {
            // Closing a reader reads the rest of the batch to the end; cancelling first makes the
            // server stop it, so the close returns at once.
            CancelOnServer(command);
            throw;
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }

        if (!platform.ReportsRowsAffectedPerStatement && recordsAffected >= 0)
        {
            onMessage(ExecutionMessage.Info($"{recordsAffected:N0} rows affected."));
        }

        return rowsFetched;
    }

    private static ResultSet CreateResultSet(DbDataReader reader, int index, IDatabasePlatform platform)
    {
        var columns = new ResultColumn[reader.FieldCount];
        for (var ordinal = 0; ordinal < columns.Length; ordinal++)
        {
            columns[ordinal] = new ResultColumn(
                ordinal, reader.GetName(ordinal), reader.GetDataTypeName(ordinal), platform.GetFieldType(reader, ordinal));
        }

        return new ResultSet(index, columns, platform.ValueTypesVaryByRow, platform.TryReadValue);
    }

    private static async Task ReadRowsAsync(DbDataReader reader, ResultSet resultSet, int? rowLimit, bool synchronous, CancellationToken cancellationToken)
    {
        var limit = rowLimit ?? int.MaxValue;
        var sinceFlush = Stopwatch.StartNew();
        try
        {
            while (synchronous ? reader.Read() : await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (resultSet.WrittenCount >= limit)
                {
                    // Remaining rows are discarded by NextResult so later statements in the batch still run.
                    resultSet.MarkHasMoreRows();
                    break;
                }

                resultSet.AppendRow(reader);
                if (resultSet.WrittenCount - resultSet.RowCount >= PublishBatchSize || sinceFlush.Elapsed >= PublishInterval)
                {
                    resultSet.Publish();
                    sinceFlush.Restart();
                }
            }
        }
        finally
        {
            // Rows read before a cancel or error are kept and shown.
            resultSet.Publish();
        }
    }

    private async Task<long?> RecordStartAsync(string sql, DateTimeOffset startedAt)
    {
        try
        {
            return await history.AddAsync(new QueryHistoryEntry(
                Profile.Id, Database, sql, startedAt, TimeSpan.Zero, 0, ExecutionStatus.Running, null))
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or IOException)
        {
            Trace.TraceWarning($"Could not record query history: {exception.Message}");
            return null;
        }
    }

    private async Task RecordCompletionAsync(long? historyId, ExecutionResult result)
    {
        if (historyId is not { } id)
        {
            return;
        }

        try
        {
            await history.CompleteAsync(id, result.DatabaseAfter, result.Duration, result.RowsFetched, result.Status, result.ErrorMessage)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or IOException)
        {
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

    private static void CancelOnServer(DbCommand command)
    {
        try
        {
            command.Cancel();
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException or ObjectDisposedException)
        {
            // The command finished or its connection closed while the cancel was on its way.
            Trace.TraceWarning($"Could not cancel the command on the server: {exception.Message}");
        }
    }

    private static bool IsCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException || (cancellationToken.IsCancellationRequested && exception is DbException);

    private static long CountRows(List<ResultSet> resultSets) => resultSets.Sum(resultSet => (long)resultSet.RowCount);

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
