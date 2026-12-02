using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DataUi.Core.Storage;
using Microsoft.Identity.Client.Extensions.Msal;

namespace DataUi.Storage;

/// <summary>
/// Secrets in the OS secure store (DPAPI-protected file on Windows, Keychain on macOS, libsecret
/// on Linux) through the MSAL extensions storage. All secrets are one JSON map in one entry.
/// </summary>
public sealed class OsSecretStore : ISecretStore, IDisposable
{
    private readonly Microsoft.Identity.Client.Extensions.Msal.Storage storage;
    private readonly SemaphoreSlim gate = new(1, 1);

    private OsSecretStore(Microsoft.Identity.Client.Extensions.Msal.Storage storage) => this.storage = storage;

    public bool IsPersistent => true;

    public void Dispose() => gate.Dispose();

    /// <summary>Returns the OS store, or an in-memory store when the OS offers none (e.g. Linux without a keyring).</summary>
    public static ISecretStore Create(string directory)
    {
        var properties = new StorageCreationPropertiesBuilder("dataui.secrets", directory)
            .WithMacKeyChain("DataUi", "secrets")
            .WithLinuxKeyring(
                "net.dataui.secrets",
                MsalCacheHelper.LinuxKeyRingDefaultCollection,
                "DataUi secrets",
                new KeyValuePair<string, string>("Version", "1"),
                new KeyValuePair<string, string>("Product", "DataUi"))
            .Build();

        try
        {
            var storage = Microsoft.Identity.Client.Extensions.Msal.Storage.Create(properties, new TraceSource("DataUi.Secrets"));
            storage.VerifyPersistence();
            return new OsSecretStore(storage);
        }
        catch (MsalCachePersistenceException exception)
        {
            Trace.TraceWarning($"No OS secure store available; secrets are kept for this session only. {exception.Message}");
            return new InMemorySecretStore();
        }
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Read().TryGetValue(key, out var value) ? value : null;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = Read();
            secrets[key] = value;
            Write(secrets);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var secrets = Read();
            if (secrets.Remove(key))
            {
                Write(secrets);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private Dictionary<string, string> Read()
    {
        var data = storage.ReadData();
        return data is { Length: > 0 }
            ? JsonSerializer.Deserialize(data, StoreJsonContext.Default.DictionaryStringString) ?? []
            : [];
    }

    private void Write(Dictionary<string, string> secrets) =>
        storage.WriteData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(secrets, StoreJsonContext.Default.DictionaryStringString)));
}

/// <summary>Session-only secrets; used when no OS store exists, and in tests.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> secrets = new();

    public bool IsPersistent => false;

    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(secrets.TryGetValue(key, out var value) ? value : null);

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        secrets[key] = value;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        secrets.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}
