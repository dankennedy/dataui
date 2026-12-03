using DataUi.Core.Connections;
using DataUi.Core.Execution;
using DataUi.Core.Schema;

namespace DataUi.Core.Storage;

public interface IConnectionStore
{
    Task<IReadOnlyList<ConnectionProfile>> GetConnectionsAsync(CancellationToken cancellationToken = default);

    Task SaveConnectionAsync(ConnectionProfile profile, CancellationToken cancellationToken = default);

    /// <summary>Deletes the profile and everything cached for it.</summary>
    Task DeleteConnectionAsync(Guid connectionId, CancellationToken cancellationToken = default);
}

/// <summary>Introspection results kept locally so the explorer and completion work without a round trip.</summary>
public interface ISchemaCache
{
    Task<DatabaseList?> GetDatabasesAsync(Guid connectionId, CancellationToken cancellationToken = default);

    Task SaveDatabasesAsync(Guid connectionId, DatabaseList databases, CancellationToken cancellationToken = default);

    Task<DatabaseSchema?> GetSchemaAsync(Guid connectionId, string database, CancellationToken cancellationToken = default);

    Task SaveSchemaAsync(Guid connectionId, DatabaseSchema schema, CancellationToken cancellationToken = default);
}

public interface IQueryHistoryStore
{
    /// <summary>Records an entry; returns its id for <see cref="CompleteAsync"/>.</summary>
    Task<long> AddAsync(QueryHistoryEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Records how a run that was added when it started finished.</summary>
    Task CompleteAsync(long id, string? database, TimeSpan duration, long rowsFetched, ExecutionStatus status, string? errorMessage, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QueryHistoryEntry>> GetRecentAsync(int count, CancellationToken cancellationToken = default);

    /// <summary>Deletes entries started before <paramref name="cutoff"/>; returns how many were deleted.</summary>
    Task<int> DeleteHistoryBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);
}

/// <summary>OS-protected storage for passwords and sign-in state.</summary>
public interface ISecretStore
{
    /// <summary>False when the OS offers no secure store; secrets then live only for the session.</summary>
    bool IsPersistent { get; }

    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);

    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

public static class SecretKeys
{
    public static string Password(Guid connectionId) => $"connection/{connectionId:N}/password";

    public static string EntraAuthenticationRecord(Guid connectionId) => $"connection/{connectionId:N}/entra-record";

    public static string Prefix(Guid connectionId) => $"connection/{connectionId:N}/";
}
