using DataUi.Core.Connections;
using DataUi.Core.Storage;

namespace DataUi.Core.Schema;

/// <summary>Introspection, served from the local cache unless a refresh is asked for or nothing is cached.</summary>
public sealed class SchemaService(ConnectionFactory connections, ISchemaCache cache, TimeProvider timeProvider)
{
    public async Task<DatabaseList> GetDatabasesAsync(ConnectionProfile profile, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!refresh && await cache.GetDatabasesAsync(profile.Id, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var platform = connections.Platforms.Get(profile.Platform);
        await using var connection = await connections.OpenAsync(profile, profile.Database, cancellationToken).ConfigureAwait(false);
        var names = await platform.GetDatabasesAsync(connection, cancellationToken).ConfigureAwait(false);
        var databases = new DatabaseList([.. names.Order(StringComparer.OrdinalIgnoreCase)], timeProvider.GetLocalNow());
        await cache.SaveDatabasesAsync(profile.Id, databases, cancellationToken).ConfigureAwait(false);
        return databases;
    }

    public async Task<DatabaseSchema> GetSchemaAsync(
        ConnectionProfile profile, string database, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!refresh && await cache.GetSchemaAsync(profile.Id, database, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var platform = connections.Platforms.Get(profile.Platform);
        await using var connection = await connections.OpenAsync(profile, database, cancellationToken).ConfigureAwait(false);
        var objects = await platform.GetSchemaObjectsAsync(connection, cancellationToken).ConfigureAwait(false);
        var schema = new DatabaseSchema(database, objects, timeProvider.GetLocalNow());
        await cache.SaveSchemaAsync(profile.Id, schema, cancellationToken).ConfigureAwait(false);
        return schema;
    }
}
