using System.Collections.Concurrent;
using System.Data.Common;
using DataUi.Core.Platforms;
using DataUi.Core.Storage;

namespace DataUi.Core.Connections;

/// <summary>Asks the user for a password (or API token, or connection string) when none is saved. Returns null if they cancel.</summary>
public interface IPasswordPrompt
{
    Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken);
}

public sealed class PlatformRegistry
{
    private readonly Dictionary<DatabasePlatformKind, IDatabasePlatform> platforms;

    public PlatformRegistry(IEnumerable<IDatabasePlatform> platforms)
    {
        ArgumentNullException.ThrowIfNull(platforms);
        this.platforms = platforms.ToDictionary(platform => platform.Kind);
        All = [.. platforms];
    }

    public IReadOnlyList<IDatabasePlatform> All { get; }

    public IDatabasePlatform Get(DatabasePlatformKind kind) =>
        platforms.TryGetValue(kind, out var platform)
            ? platform
            : throw new NotSupportedException($"Platform {kind} is not registered.");
}

/// <summary>Opens connections for a profile, resolving its password from the session, the secure store or the user.</summary>
public sealed class ConnectionFactory(PlatformRegistry platforms, ISecretStore secrets, IPasswordPrompt prompt)
{
    private readonly ConcurrentDictionary<Guid, string> sessionPasswords = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> promptGates = new();

    public PlatformRegistry Platforms => platforms;

    public async Task<DbConnection> OpenAsync(ConnectionProfile profile, string? database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var platform = platforms.Get(profile.Platform);
        var password = profile.Authentication.UsesSecret()
            ? await ResolvePasswordAsync(profile, cancellationToken).ConfigureAwait(false)
            : null;

        try
        {
            return await platform.OpenAsync(profile, database, password, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            // A rejected password typed at the prompt should be asked for again next time.
            if (!profile.SavePassword)
            {
                sessionPasswords.TryRemove(profile.Id, out _);
            }

            throw;
        }
    }

    /// <summary>Stores the password entered in the connection dialog according to the profile's save setting.</summary>
    public async Task SetPasswordAsync(ConnectionProfile profile, string? password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var key = SecretKeys.Password(profile.Id);
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        sessionPasswords[profile.Id] = password;
        if (profile.SavePassword && secrets.IsPersistent)
        {
            await secrets.SetAsync(key, password, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await secrets.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Removes the password, API token or connection string held for the connection.</summary>
    public async Task ForgetPasswordAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        sessionPasswords.TryRemove(connectionId, out _);
        await secrets.DeleteAsync(SecretKeys.Password(connectionId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes every secret held for the connection.</summary>
    public async Task ForgetAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        await ForgetPasswordAsync(connectionId, cancellationToken).ConfigureAwait(false);
        await secrets.DeleteAsync(SecretKeys.EntraAuthenticationRecord(connectionId), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The profile's secret for tools that sign in themselves; null when it signs in another way.</summary>
    public async Task<string?> GetPasswordAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.Authentication.UsesSecret()
            ? await ResolvePasswordAsync(profile, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private async Task<string> ResolvePasswordAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        if (sessionPasswords.TryGetValue(profile.Id, out var cached))
        {
            return cached;
        }

        // One prompt per connection at a time, even if several explorer nodes connect at once.
        var gate = promptGates.GetOrAdd(profile.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (sessionPasswords.TryGetValue(profile.Id, out cached))
            {
                return cached;
            }

            var password = profile.SavePassword
                ? await secrets.GetAsync(SecretKeys.Password(profile.Id), cancellationToken).ConfigureAwait(false)
                : null;
            password ??= await prompt.PromptAsync(profile, cancellationToken).ConfigureAwait(false)
                ?? throw new OperationCanceledException($"Entry of the {profile.Authentication.SecretName()} was cancelled.");

            await SetPasswordAsync(profile, password, cancellationToken).ConfigureAwait(false);
            return password;
        }
        finally
        {
            gate.Release();
        }
    }
}
