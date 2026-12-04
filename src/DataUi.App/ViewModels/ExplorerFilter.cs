using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.App.ViewModels;

/// <summary>
/// One pass of the explorer filter: the text and every cached schema it was matched against.
/// Only cached databases are searched, so filtering never connects to a server. A newer pass
/// makes this one stale, and nodes stop applying it.
/// </summary>
internal sealed class ExplorerFilter
{
    // Opening more object folders than this would build thousands of tree rows at once.
    internal const int MaxMatchesToOpen = 300;

    private readonly Dictionary<(Guid Connection, string Database), DatabaseSchema> schemas;
    private readonly HashSet<Guid> connectionsWithMatches;
    private volatile bool stale;

    private ExplorerFilter(string text, Dictionary<(Guid, string), DatabaseSchema> schemas)
    {
        Text = text;
        this.schemas = schemas;
        connectionsWithMatches = [.. schemas.Where(pair => CountMatches(pair.Value.Objects) > 0).Select(pair => pair.Key.Item1)];
        TotalMatches = schemas.Values.Sum(schema => CountMatches(schema.Objects));
    }

    public string Text { get; }

    public int TotalMatches { get; }

    public bool OpensObjectFolders => TotalMatches <= MaxMatchesToOpen;

    public bool IsStale => stale;

    public void MarkStale() => stale = true;

    /// <summary>Reads the cached schemas of every connection, off the UI thread.</summary>
    public static async Task<ExplorerFilter> CreateAsync(
        string text, IEnumerable<ConnectionProfile> profiles, SchemaService schemaService, CancellationToken cancellationToken)
    {
        var schemas = new Dictionary<(Guid, string), DatabaseSchema>();
        foreach (var profile in profiles)
        {
            if (await schemaService.GetCachedDatabasesAsync(profile.Id, cancellationToken).ConfigureAwait(false) is not { } databases)
            {
                continue;
            }

            foreach (var database in databases.Databases)
            {
                if (await schemaService.GetCachedSchemaAsync(profile.Id, database, cancellationToken).ConfigureAwait(false) is { } schema)
                {
                    schemas[(profile.Id, database)] = schema;
                }
            }
        }

        return new ExplorerFilter(text, schemas);
    }

    /// <summary>
    /// Case-insensitive substring of the name; text with a dot also matches "schema.name", so
    /// "dbo.ord" finds dbo.Orders.
    /// </summary>
    public bool Matches(SchemaObject item) =>
        item.Name.Contains(Text, StringComparison.OrdinalIgnoreCase)
        || (Text.Contains('.', StringComparison.Ordinal) && item.Schema is { } schema
            && $"{schema}.{item.Name}".Contains(Text, StringComparison.OrdinalIgnoreCase));

    public int CountMatches(IEnumerable<SchemaObject> objects) => objects.Count(Matches);

    public bool HasMatchesIn(Guid connectionId) => connectionsWithMatches.Contains(connectionId);

    public DatabaseSchema? CachedSchema(Guid connectionId, string database) =>
        schemas.GetValueOrDefault((connectionId, database));
}
