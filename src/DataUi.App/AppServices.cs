using System.Diagnostics;
using DataUi.Core.Connections;
using DataUi.Core.Schema;
using DataUi.Core.Storage;
using DataUi.Identity;
using DataUi.Platforms.CloudflareD1;
using DataUi.Platforms.MySql;
using DataUi.Platforms.PostgreSql;
using DataUi.Platforms.SqlServer;
using DataUi.Platforms.Sqlite;
using DataUi.Storage;

namespace DataUi.App;

/// <summary>Composition root: the app's long-lived services, built once at startup.</summary>
public sealed class AppServices
{
    private AppServices(LocalStore store, ISecretStore secrets, IPasswordPrompt passwordPrompt)
    {
        Store = store;
        Secrets = secrets;
        var tokens = new EntraTokenProvider(secrets);
        Platforms = new PlatformRegistry(
        [
            new SqlServerPlatform(tokens),
            new PostgreSqlPlatform(tokens),
            new MySqlPlatform(tokens),
            new SqlitePlatform(),
            new CloudflareD1Platform(),
        ]);
        Connections = new ConnectionFactory(Platforms, secrets, passwordPrompt);
        Schema = new SchemaService(Connections, store, TimeProvider.System);
        Restore = new DataUi.Core.Restore.RestoreService(Connections);
    }

    public LocalStore Store { get; }

    public ISecretStore Secrets { get; }

    public PlatformRegistry Platforms { get; }

    public ConnectionFactory Connections { get; }

    public SchemaService Schema { get; }

    public DataUi.Core.Restore.RestoreService Restore { get; }

    /// <summary>The plan later plans are compared with, shared by every console.</summary>
    public Services.PlanBaseline PlanBaseline { get; } = new();

    /// <summary>How long query history is kept.</summary>
    public const int HistoryRetentionMonths = 6;

    /// <summary>The startup trim of old query history; it runs in the background so startup does not wait.</summary>
    public Task HistoryTrimmed { get; private init; } = Task.CompletedTask;

    /// <summary>Per-user data folder; <c>DATAUI_HOME</c> overrides it (tests, portable installs).</summary>
    public static string DefaultHome =>
        Environment.GetEnvironmentVariable("DATAUI_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataUi");

    public static async Task<AppServices> CreateAsync(
        string home, ISecretStore? secrets, IPasswordPrompt passwordPrompt, CancellationToken cancellationToken = default)
    {
        var store = await LocalStore.OpenAsync(Path.Combine(home, "dataui.db"), cancellationToken).ConfigureAwait(false);
        return new AppServices(store, secrets ?? OsSecretStore.Create(home), passwordPrompt)
        {
            HistoryTrimmed = Task.Run(() => TrimHistoryAsync(store), CancellationToken.None),
        };
    }

    private static async Task TrimHistoryAsync(LocalStore store)
    {
        try
        {
            await store.DeleteHistoryBeforeAsync(DateTimeOffset.Now.AddMonths(-HistoryRetentionMonths)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            // Old history only costs disk space; the next start tries again.
            Trace.TraceWarning($"Could not trim query history: {exception.Message}");
        }
    }
}
