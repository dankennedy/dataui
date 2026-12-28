using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace DataUi.Platforms.CloudflareD1;

/// <summary>
/// An ADO.NET connection over D1's REST API. There is no server-side session: every command is a
/// request of its own, so nothing a command sets (PRAGMAs, temporary tables) lasts to the next.
/// </summary>
internal sealed class D1Connection : DbConnection
{
    private readonly D1Client client;
    private readonly string? requestedDatabase;
    private string? account;
    private D1Database? database;
    private ConnectionState state = ConnectionState.Closed;

    internal D1Connection(D1Client client, string? account, string? database)
    {
        this.client = client;
        this.account = account;
        requestedDatabase = database;
    }

    [AllowNull]
    public override string ConnectionString
    {
        get => string.Empty;
        set => throw new NotSupportedException();
    }

    /// <summary>The database's name, however it was asked for; empty when none is chosen.</summary>
    public override string Database => database?.Name ?? string.Empty;

    public override string DataSource => account ?? string.Empty;

    // D1 does not allow sqlite_version().
    public override string ServerVersion => "Cloudflare D1";

    public override ConnectionState State => state;

    /// <summary>Checks the credential and finds the database; with none asked for, takes the account's only one.</summary>
    public override async Task OpenAsync(CancellationToken cancellationToken)
    {
        account ??= await client.GetOnlyAccountAsync(cancellationToken).ConfigureAwait(false);
        if (requestedDatabase is not null)
        {
            database = await FindAsync(requestedDatabase, cancellationToken).ConfigureAwait(false);
        }
        else if (await client.GetDatabasesAsync(account, null, cancellationToken).ConfigureAwait(false) is [var only])
        {
            database = only;
        }

        state = ConnectionState.Open;
    }

    public override async Task ChangeDatabaseAsync(string databaseName, CancellationToken cancellationToken = default) =>
        database = await FindAsync(databaseName, cancellationToken).ConfigureAwait(false);

    public override void Open() => throw SynchronousCall();

    public override void ChangeDatabase(string databaseName) => throw SynchronousCall();

    public override void Close() => state = ConnectionState.Closed;

    internal D1Client Client => client;

    internal string Account => account ?? throw new InvalidOperationException("The connection is not open.");

    internal string DatabaseId => state != ConnectionState.Open
        ? throw new InvalidOperationException("The connection is not open.")
        : database?.Id ?? throw new D1Exception("Choose a database for this console first.");

    internal static NotSupportedException SynchronousCall() => new("D1 is reached over HTTP; use the asynchronous methods.");

    protected override DbCommand CreateDbCommand() => new D1Command { Connection = this };

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
        throw new NotSupportedException("D1 does not support transactions that span requests.");

    protected override void Dispose(bool disposing)
    {
        state = ConnectionState.Closed;
        base.Dispose(disposing);
    }

    private async Task<D1Database> FindAsync(string nameOrId, CancellationToken cancellationToken)
    {
        var isId = Guid.TryParse(nameOrId, out _);
        var databases = await client.GetDatabasesAsync(Account, isId ? null : nameOrId, cancellationToken).ConfigureAwait(false);
        return databases.FirstOrDefault(candidate => candidate.Name == nameOrId)
            ?? databases.FirstOrDefault(candidate => string.Equals(candidate.Id, nameOrId, StringComparison.OrdinalIgnoreCase))
            ?? throw new D1Exception($"There is no D1 database '{nameOrId}' in this account.");
    }
}
