using DataUi.Core.Connections;
using DataUi.Platforms.Sqlite;
using DataUi.Storage;
using Microsoft.Data.Sqlite;

namespace DataUi.Tests;

/// <summary>A throwaway directory with a local store and a synthetic SQLite database to query.</summary>
public sealed class TestEnvironment : IAsyncDisposable
{
    private TestEnvironment(string directory, LocalStore store, string sampleDatabasePath)
    {
        Directory = directory;
        Store = store;
        SampleDatabasePath = sampleDatabasePath;
        Secrets = new InMemorySecretStore();
        Prompt = new FixedPasswordPrompt();
        Connections = new ConnectionFactory(new PlatformRegistry([new SqlitePlatform()]), Secrets, Prompt);
    }

    public string Directory { get; }

    public LocalStore Store { get; }

    public InMemorySecretStore Secrets { get; }

    public FixedPasswordPrompt Prompt { get; }

    public ConnectionFactory Connections { get; }

    public string SampleDatabasePath { get; }

    public ConnectionProfile SampleProfile => field ??= new()
    {
        Name = "Sample",
        Platform = DatabasePlatformKind.Sqlite,
        FilePath = SampleDatabasePath,
        Folder = "Local/Tests",
    };

    public static async Task<TestEnvironment> CreateAsync(int orderRows = 1_000)
    {
        var directory = Path.Combine(Path.GetTempPath(), "dataui-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        var store = await LocalStore.OpenAsync(Path.Combine(directory, "dataui.db"));
        var samplePath = Path.Combine(directory, "sample.db");
        await CreateSampleDatabaseAsync(samplePath, orderRows);
        return new TestEnvironment(directory, store, samplePath);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // A lingering file handle on Windows must not fail the test; the OS temp cleaner gets it.
        }

        return ValueTask.CompletedTask;
    }

    private static async Task CreateSampleDatabaseAsync(string path, int orderRows)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await using (var create = connection.CreateCommand())
        {
            create.CommandText =
                """
                CREATE TABLE customer (customer_id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT NULL);
                CREATE TABLE orders (order_id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL, total REAL NOT NULL, note TEXT NULL);
                CREATE VIEW order_summary AS SELECT customer_id, COUNT(*) AS order_count FROM orders GROUP BY customer_id;
                INSERT INTO customer (customer_id, name, email) VALUES (1, 'Ada', 'ada@example.test'), (2, 'Grace', NULL);
                """;
            await create.ExecuteNonQueryAsync();
        }

        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO orders (order_id, customer_id, total, note) VALUES ($id, $customer, $total, $note)";
            var id = insert.Parameters.Add("$id", SqliteType.Integer);
            var customer = insert.Parameters.Add("$customer", SqliteType.Integer);
            var total = insert.Parameters.Add("$total", SqliteType.Real);
            var note = insert.Parameters.Add("$note", SqliteType.Text);
            for (var i = 1; i <= orderRows; i++)
            {
                id.Value = i;
                customer.Value = (i % 2) + 1;
                total.Value = i * 1.5;
                note.Value = i % 10 == 0 ? DBNull.Value : $"note {i}";
                await insert.ExecuteNonQueryAsync();
            }
        }

        await transaction.CommitAsync();
    }
}

public sealed class FixedPasswordPrompt : IPasswordPrompt
{
    public string? Password { get; set; }

    public int PromptCount { get; private set; }

    public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken)
    {
        PromptCount++;
        return Task.FromResult(Password);
    }
}
