using System.Collections.Concurrent;
using System.Data.Common;
using DataUi.Core.Connections;
using DataUi.Core.Platforms;
using DataUi.Core.Storage;

namespace DataUi.Core.Schema;

/// <summary>Introspection, served from the local cache unless a refresh is asked for or nothing is cached.</summary>
public sealed class SchemaService(ConnectionFactory connections, ISchemaCache cache, TimeProvider timeProvider)
{
    // The latest schema per connection and database, so completion reads it without the local
    // database on every keystroke. Every load and refresh passes through here and replaces it.
    private readonly ConcurrentDictionary<(Guid Connection, string Database), DatabaseSchema> loaded = new();

    public async Task<DatabaseList> GetDatabasesAsync(ConnectionProfile profile, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!refresh && await cache.GetDatabasesAsync(profile.Id, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var platform = connections.Platforms.Get(profile.Platform);
        var (connection, warning) = await OpenCatalogAsync(platform, profile, cancellationToken).ConfigureAwait(false);
        await using var _ = connection.ConfigureAwait(false);
        var names = await platform.GetDatabasesAsync(connection, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(profile.Database) && !names.Contains(profile.Database, StringComparer.OrdinalIgnoreCase))
        {
            names = [.. names, profile.Database];
        }

        var databases = new DatabaseList([.. names.Order(StringComparer.OrdinalIgnoreCase)], timeProvider.GetLocalNow());
        await cache.SaveDatabasesAsync(profile.Id, databases, cancellationToken).ConfigureAwait(false);
        return databases with { Warning = warning };
    }

    // A login may be able to open its own database but not the catalog database (a contained
    // database user), so fall back to the profile's database.
    private async Task<(DbConnection Connection, string? Warning)> OpenCatalogAsync(
        IDatabasePlatform platform, ConnectionProfile profile, CancellationToken cancellationToken)
    {
        string? warning = null;
        var catalog = platform.CatalogDatabase;
        if (catalog is not null && !string.Equals(catalog, profile.Database, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return (await connections.OpenAsync(profile, catalog, cancellationToken).ConfigureAwait(false), null);
            }
            catch (DbException exception) when (!string.IsNullOrEmpty(profile.Database))
            {
                warning = $"Could not open {catalog} to list every database, so only those visible from {profile.Database} are shown: {platform.DescribeError(exception)}";
            }
        }

        return (await connections.OpenAsync(profile, profile.Database, cancellationToken).ConfigureAwait(false), warning);
    }

    /// <summary>Reads the source of a view or routine; never cached, so it is always current.</summary>
    public async Task<string?> GetDefinitionAsync(
        ConnectionProfile profile, string database, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var platform = connections.Platforms.Get(profile.Platform);
        await using var connection = await connections.OpenAsync(profile, database, cancellationToken).ConfigureAwait(false);
        return await platform.GetDefinitionAsync(connection, schemaObject, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds the object a name refers to. A name the cache does not know may be newer than the
    /// cache, so the schema is read again from the server once before giving up.
    /// </summary>
    public async Task<SchemaObject?> FindObjectAsync(
        ConnectionProfile profile, string database, ObjectName name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(name);
        var hasSchemas = connections.Platforms.Get(profile.Platform).HasSchemas;
        if (await GetCachedSchemaAsync(profile.Id, database, cancellationToken).ConfigureAwait(false) is { } cached
            && name.FindIn(cached, hasSchemas) is { } found)
        {
            return found;
        }

        return name.FindIn(await GetSchemaAsync(profile, database, refresh: true, cancellationToken).ConfigureAwait(false), hasSchemas);
    }

    /// <summary>Describes an object from the server; never cached, so it is always current.</summary>
    public async Task<ObjectDetails> DescribeAsync(
        ConnectionProfile profile, string database, SchemaObject schemaObject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var platform = connections.Platforms.Get(profile.Platform);
        await using var connection = await connections.OpenAsync(profile, database, cancellationToken).ConfigureAwait(false);
        return await platform.DescribeAsync(connection, schemaObject, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The cached database list, or null if none is cached; never touches the server.</summary>
    public Task<DatabaseList?> GetCachedDatabasesAsync(Guid connectionId, CancellationToken cancellationToken) =>
        cache.GetDatabasesAsync(connectionId, cancellationToken);

    /// <summary>The cached schema of a database, or null if none is cached; never touches the server.</summary>
    public async Task<DatabaseSchema?> GetCachedSchemaAsync(Guid connectionId, string database, CancellationToken cancellationToken)
    {
        var key = (connectionId, database);
        if (loaded.TryGetValue(key, out var inMemory))
        {
            return inMemory;
        }

        return await cache.GetSchemaAsync(connectionId, database, cancellationToken).ConfigureAwait(false) is { } cached
            ? loaded[key] = cached
            : null;
    }

    public async Task<DatabaseSchema> GetSchemaAsync(
        ConnectionProfile profile, string database, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var key = (profile.Id, database);
        if (!refresh && loaded.TryGetValue(key, out var inMemory))
        {
            return inMemory;
        }

        if (!refresh && await cache.GetSchemaAsync(profile.Id, database, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return loaded[key] = cached;
        }

        var platform = connections.Platforms.Get(profile.Platform);
        await using var connection = await connections.OpenAsync(profile, database, cancellationToken).ConfigureAwait(false);
        var objects = await platform.GetSchemaObjectsAsync(connection, cancellationToken).ConfigureAwait(false);
        var relationships = await platform.GetRelationshipsAsync(connection, cancellationToken).ConfigureAwait(false);
        var tableItems = await platform.GetTableItemsAsync(connection, cancellationToken).ConfigureAwait(false);
        var schema = new DatabaseSchema(database, objects, timeProvider.GetLocalNow()) { Relationships = relationships, TableItems = tableItems };
        await cache.SaveSchemaAsync(profile.Id, schema, cancellationToken).ConfigureAwait(false);
        return loaded[key] = schema;
    }
}
