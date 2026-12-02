namespace DataUi.Core.Connections;

public readonly record struct AccessTokenResult(string Token, DateTimeOffset ExpiresOn);

/// <summary>
/// Microsoft Entra access tokens for a connection using <see cref="AuthenticationKind.EntraInteractive"/>
/// or <see cref="AuthenticationKind.AzureCli"/>. Platforms depend on this rather than on Azure.Identity.
/// </summary>
public interface IAccessTokenSource
{
    Task<AccessTokenResult> GetTokenAsync(ConnectionProfile profile, string scope, CancellationToken cancellationToken);
}

public static class EntraScopes
{
    public const string AzureSql = "https://database.windows.net/.default";

    /// <summary>Azure Database for PostgreSQL and MySQL.</summary>
    public const string OpenSourceDatabases = "https://ossrdbms-aad.database.windows.net/.default";

    public static bool IsEntra(AuthenticationKind kind) =>
        kind is AuthenticationKind.EntraInteractive or AuthenticationKind.AzureCli;
}
