using System.Collections.Concurrent;
using System.Text;
using Azure.Core;
using Azure.Identity;
using DataUi.Core.Connections;
using DataUi.Core.Storage;

namespace DataUi.Identity;

/// <summary>
/// Microsoft Entra tokens for database connections (decisions 0006, 0014). Interactive sign-in
/// uses a persistent MSAL token cache plus a per-connection authentication record, so the browser
/// is only needed the first time or when the refresh token expires. One sign-in serves every
/// scope (Azure SQL, Azure Database for PostgreSQL/MySQL) for that connection.
/// </summary>
public sealed class EntraTokenProvider(ISecretStore secrets) : IAccessTokenSource
{
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, CredentialEntry> credentials = new();

    public async Task<AccessTokenResult> GetTokenAsync(ConnectionProfile profile, string scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        var entry = credentials.AddOrUpdate(
            profile.Id,
            _ => new CredentialEntry(profile),
            (_, existing) => existing.Matches(profile) ? existing : new CredentialEntry(profile));

        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (entry.Tokens.TryGetValue(scope, out var cached) && cached.ExpiresOn - RefreshMargin > DateTimeOffset.UtcNow)
            {
                return new AccessTokenResult(cached.Token, cached.ExpiresOn);
            }

            entry.Credential ??= await CreateCredentialAsync(profile, scope, cancellationToken).ConfigureAwait(false);
            var token = await entry.Credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false);
            entry.Tokens[scope] = token;
            return new AccessTokenResult(token.Token, token.ExpiresOn);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private async Task<TokenCredential> CreateCredentialAsync(ConnectionProfile profile, string scope, CancellationToken cancellationToken)
    {
        if (profile.Authentication == AuthenticationKind.AzureCli)
        {
            return new AzureCliCredential(new AzureCliCredentialOptions { TenantId = NullIfBlank(profile.TenantId) });
        }

        var recordKey = SecretKeys.EntraAuthenticationRecord(profile.Id);
        var options = new InteractiveBrowserCredentialOptions
        {
            TenantId = NullIfBlank(profile.TenantId),
            LoginHint = NullIfBlank(profile.Username),
            TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "DataUi" },
        };

        if (await secrets.GetAsync(recordKey, cancellationToken).ConfigureAwait(false) is { } serialized)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(serialized));
            options.AuthenticationRecord = await AuthenticationRecord.DeserializeAsync(stream, cancellationToken).ConfigureAwait(false);
            return new InteractiveBrowserCredential(options);
        }

        var credential = new InteractiveBrowserCredential(options);
        var record = await credential.AuthenticateAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false);
        using (var stream = new MemoryStream())
        {
            await record.SerializeAsync(stream, cancellationToken).ConfigureAwait(false);
            await secrets.SetAsync(recordKey, Encoding.UTF8.GetString(stream.ToArray()), cancellationToken).ConfigureAwait(false);
        }

        return credential;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class CredentialEntry(ConnectionProfile profile)
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public TokenCredential? Credential { get; set; }

        public Dictionary<string, AccessToken> Tokens { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Matches(ConnectionProfile other) =>
            other.Authentication == profile.Authentication
            && string.Equals(other.TenantId, profile.TenantId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(other.Username, profile.Username, StringComparison.OrdinalIgnoreCase);
    }
}
