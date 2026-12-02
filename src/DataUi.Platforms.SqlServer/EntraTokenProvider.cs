using System.Collections.Concurrent;
using System.Text;
using Azure.Core;
using Azure.Identity;
using DataUi.Core.Connections;
using DataUi.Core.Storage;
using Microsoft.Data.SqlClient;

namespace DataUi.Platforms.SqlServer;

/// <summary>
/// Microsoft Entra tokens for SQL Server connections (decision 0006). Interactive sign-in uses a
/// persistent MSAL token cache plus a per-connection authentication record, so the browser is
/// only needed the first time or when the refresh token expires.
/// </summary>
public sealed class EntraTokenProvider(ISecretStore secrets)
{
    private const string DefaultScope = "https://database.windows.net/.default";
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<Guid, CredentialEntry> credentials = new();

    public Func<SqlAuthenticationParameters, CancellationToken, Task<SqlAuthenticationToken>> CreateCallback(ConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return async (parameters, cancellationToken) =>
        {
            var scope = string.IsNullOrEmpty(parameters.Resource)
                ? DefaultScope
                : parameters.Resource.TrimEnd('/') + "/.default";
            var token = await GetTokenAsync(profile, scope, cancellationToken).ConfigureAwait(false);
            return new SqlAuthenticationToken(token.Token, token.ExpiresOn);
        };
    }

    private async Task<AccessToken> GetTokenAsync(ConnectionProfile profile, string scope, CancellationToken cancellationToken)
    {
        var entry = credentials.AddOrUpdate(
            profile.Id,
            _ => new CredentialEntry(profile),
            (_, existing) => existing.Matches(profile) ? existing : new CredentialEntry(profile));

        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (entry.Token is { } cached && cached.ExpiresOn - RefreshMargin > DateTimeOffset.UtcNow)
            {
                return cached;
            }

            entry.Credential ??= await CreateCredentialAsync(profile, scope, cancellationToken).ConfigureAwait(false);
            entry.Token = await entry.Credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken).ConfigureAwait(false);
            return entry.Token.Value;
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

        public AccessToken? Token { get; set; }

        public bool Matches(ConnectionProfile other) =>
            other.Authentication == profile.Authentication
            && string.Equals(other.TenantId, profile.TenantId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(other.Username, profile.Username, StringComparison.OrdinalIgnoreCase);
    }
}
