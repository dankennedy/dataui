using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using DataUi.Core.Connections;
using DataUi.Core.Formatting;

namespace DataUi.Platforms.CloudflareD1;

internal sealed class D1Command : DbCommand
{
    private readonly D1ParameterCollection parameters = new();

    [AllowNull]
    public override string CommandText { get; set => field = value ?? string.Empty; } = string.Empty;

    /// <summary>Not used: D1 stops a query itself after 30 seconds.</summary>
    public override int CommandTimeout { get; set; }

    public override CommandType CommandType { get; set; } = CommandType.Text;

    public override bool DesignTimeVisible { get; set; }

    public override UpdateRowSource UpdatedRowSource { get; set; }

    protected override DbConnection? DbConnection { get; set; }

    protected override DbParameterCollection DbParameterCollection => parameters;

    protected override DbTransaction? DbTransaction { get; set; }

    /// <summary>Nothing to do: cancelling the token drops the request, and D1 has no way to stop one.</summary>
    public override void Cancel()
    {
    }

    public override void Prepare()
    {
    }

    public override int ExecuteNonQuery() => throw D1Connection.SynchronousCall();

    public override object? ExecuteScalar() => throw D1Connection.SynchronousCall();

    public override async Task<int> ExecuteNonQueryAsync(CancellationToken cancellationToken)
    {
        await using var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        return reader.RecordsAffected;
    }

    public override async Task<object?> ExecuteScalarAsync(CancellationToken cancellationToken)
    {
        await using var reader = await ExecuteDbDataReaderAsync(CommandBehavior.Default, cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? reader.GetValue(0) : null;
    }

    protected override DbParameter CreateDbParameter() => new D1Parameter();

    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw D1Connection.SynchronousCall();

    protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
    {
        var connection = (D1Connection?)DbConnection ?? throw new InvalidOperationException("The command has no connection.");
        var (sql, values) = Bind(CommandText, parameters.Items);
        var response = await connection.Client.QueryAsync(connection.Account, connection.DatabaseId, sql, values, cancellationToken).ConfigureAwait(false);
        return new D1DataReader(response);
    }

    /// <summary>
    /// D1 has only numbered parameters, and its REST API only text values, so named ones become ?1,
    /// ?2 and nulls are written into the SQL. Names without a parameter are left for D1 to report.
    /// </summary>
    internal static (string Sql, IReadOnlyList<string> Values) Bind(string sql, IReadOnlyList<D1Parameter> parameters)
    {
        if (parameters.Count == 0)
        {
            return (sql, []);
        }

        var bound = new StringBuilder(sql.Length);
        var values = new List<string>();
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var copied = 0;
        foreach (var token in SqlTokenizer.Tokenize(sql, DatabasePlatformKind.CloudflareD1))
        {
            // Tokens are exact slices of the source, so each is found at or after the one before.
            var position = sql.IndexOf(token.Text, copied, StringComparison.Ordinal);
            bound.Append(sql, copied, position - copied);
            copied = position + token.Text.Length;
            var parameter = token.Kind == SqlTokenKind.Variable ? parameters.FirstOrDefault(item => item.ParameterName == token.Text) : null;
            switch (parameter?.Value)
            {
                case null when parameter is null:
                    bound.Append(token.Text);
                    break;
                case null or DBNull:
                    bound.Append("NULL");
                    break;
                case string text:
                    if (!numbers.TryGetValue(token.Text, out var number))
                    {
                        values.Add(text);
                        numbers.Add(token.Text, number = values.Count);
                    }

                    bound.Append('?').Append(number);
                    break;
                default:
                    throw new NotSupportedException($"D1 parameters are text or null; {token.Text} is neither.");
            }
        }

        bound.Append(sql, copied, sql.Length - copied);
        return (bound.ToString(), values);
    }
}
