namespace DataUi.Core.Connections;

public enum DatabasePlatformKind
{
    SqlServer = 1,
    MySql = 2,
    Sqlite = 3,
    PostgreSql = 4,
}

public enum AuthenticationKind
{
    None = 0,
    Password = 1,
    EntraInteractive = 2,
    AzureCli = 3,
}

/// <summary>
/// A saved connection. Holds no secrets: passwords and Entra sign-in state live in the
/// <see cref="Storage.ISecretStore"/>, keyed by <see cref="Id"/>.
/// </summary>
public sealed record ConnectionProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string Name { get; init; }

    /// <summary>Optional folder path, segments separated by '/', e.g. "Azure/Prod".</summary>
    public string? Folder { get; init; }

    public required DatabasePlatformKind Platform { get; init; }

    public AuthenticationKind Authentication { get; init; }

    public string? Host { get; init; }

    /// <summary>Null means the platform's default port.</summary>
    public int? Port { get; init; }

    /// <summary>Database to connect to initially; null uses the server default.</summary>
    public string? Database { get; init; }

    /// <summary>SQL/MySQL login, or the Entra login hint for interactive sign-in.</summary>
    public string? Username { get; init; }

    /// <summary>Whether the password is kept in the secure store between sessions.</summary>
    public bool SavePassword { get; init; } = true;

    /// <summary>Entra tenant; null lets the credential choose the account's home tenant.</summary>
    public string? TenantId { get; init; }

    /// <summary>Require an encrypted connection (SQL Server Encrypt, MySQL SslMode=Required).</summary>
    public bool Encrypt { get; init; } = true;

    public bool TrustServerCertificate { get; init; }

    /// <summary>SQLite database file.</summary>
    public string? FilePath { get; init; }

    public int ConnectTimeoutSeconds { get; init; } = 15;

    public IReadOnlyList<string> FolderSegments => ConnectionFolders.Split(Folder);
}

public static class ConnectionFolders
{
    public static IReadOnlyList<string> Split(string? folder) =>
        string.IsNullOrWhiteSpace(folder)
            ? []
            : folder.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Normalises user input ("Azure / Prod/") to the stored form ("Azure/Prod"), or null.</summary>
    public static string? Normalise(string? folder)
    {
        var segments = Split(folder);
        return segments.Count == 0 ? null : string.Join('/', segments);
    }
}
