namespace DataUi.Core.Connections;

public enum DatabasePlatformKind
{
    SqlServer = 1,
    MySql = 2,
    Sqlite = 3,
    PostgreSql = 4,
    CloudflareD1 = 5,
}

public static class DatabasePlatformKinds
{
    /// <summary>True for engines that speak SQLite's SQL: SQLite itself and Cloudflare D1, which runs it.</summary>
    public static bool IsSqliteDialect(this DatabasePlatformKind kind) =>
        kind is DatabasePlatformKind.Sqlite or DatabasePlatformKind.CloudflareD1;
}

public enum AuthenticationKind
{
    None = 0,
    Password = 1,
    EntraInteractive = 2,
    AzureCli = 3,

    /// <summary>The Cloudflare account signed in to Wrangler (<c>wrangler login</c>).</summary>
    CloudflareLogin = 4,

    ApiToken = 5,

    /// <summary>A connection string that carries its own credential, so all of it is kept as the secret.</summary>
    ConnectionString = 6,
}

public static class AuthenticationKinds
{
    /// <summary>What the user calls the secret this kind signs in with; null when it needs none.</summary>
    public static string? SecretName(this AuthenticationKind kind) => kind switch
    {
        AuthenticationKind.Password => "password",
        AuthenticationKind.ApiToken => "API token",
        AuthenticationKind.ConnectionString => "connection string",
        _ => null,
    };

    /// <summary>Whether the user supplies a secret, kept in the <see cref="Storage.ISecretStore"/>.</summary>
    public static bool UsesSecret(this AuthenticationKind kind) => kind.SecretName() is not null;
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

    /// <summary>Cloudflare account; null uses the only account the credential can see.</summary>
    public string? AccountId { get; init; }

    /// <summary>Wrangler authentication profile for <see cref="AuthenticationKind.CloudflareLogin"/>; null uses Wrangler's default.</summary>
    public string? LoginProfile { get; init; }

    /// <summary>Whether the password (or API token, or connection string) is kept in the secure store between sessions.</summary>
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
