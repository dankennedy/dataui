using System.Text.Json;
using System.Text.Json.Serialization;
using DataUi.Core.Connections;

namespace DataUi.Storage;

/// <summary>The JSON written by Export connections: a marker, a version and the profiles.</summary>
public sealed record ConnectionFileContents(string Format, int Version, IReadOnlyList<ConnectionProfile> Connections);

/// <summary>
/// Moves connections between machines. Profiles hold no secrets (passwords and sign-in tokens live
/// in the OS store), so the file carries none and each password is asked for again on first use.
/// </summary>
public static class ConnectionFile
{
    public const string Format = "dataui-connections";
    public const int Version = 1;

    public static async Task WriteAsync(string path, IReadOnlyList<ConnectionProfile> connections, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connections);
        await using var file = File.Create(path);
        await JsonSerializer.SerializeAsync(file, new ConnectionFileContents(Format, Version, connections), ConnectionFileJsonContext.Default.ConnectionFileContents, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The profiles in a file written by <see cref="WriteAsync"/>.</summary>
    /// <exception cref="InvalidDataException">The file is not a DataUi connections file this version can read.</exception>
    public static async Task<IReadOnlyList<ConnectionProfile>> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ConnectionFileContents? contents;
        try
        {
            await using var file = File.OpenRead(path);
            contents = await JsonSerializer.DeserializeAsync(file, ConnectionFileJsonContext.Default.ConnectionFileContents, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("This is not a DataUi connections file.", exception);
        }

        if (contents is not { Format: Format } || contents.Connections is null)
        {
            throw new InvalidDataException("This is not a DataUi connections file.");
        }

        if (contents.Version > Version)
        {
            throw new InvalidDataException($"This connections file is from a newer DataUi (version {contents.Version}); update DataUi to import it.");
        }

        return contents.Connections;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ConnectionFileContents))]
internal sealed partial class ConnectionFileJsonContext : JsonSerializerContext;
