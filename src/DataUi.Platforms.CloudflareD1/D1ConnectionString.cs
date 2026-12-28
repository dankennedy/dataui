using System.Data.Common;

namespace DataUi.Platforms.CloudflareD1;

/// <summary>
/// <c>AccountId=…;Database=…;ApiToken=…</c>. Cloudflare defines no connection string for D1, so this
/// is DataUi's own, in the usual ADO.NET form. Database is a name or an id; it and the account may
/// be left out, as in the connection dialog.
/// </summary>
internal sealed record D1ConnectionString(string? AccountId, string? Database, string ApiToken)
{
    /// <exception cref="D1Exception">The text is not a usable connection string. The message never repeats its values.</exception>
    public static D1ConnectionString Parse(string text)
    {
        var builder = new DbConnectionStringBuilder();
        try
        {
            builder.ConnectionString = text;
        }
        catch (ArgumentException)
        {
            throw Invalid("it is not a list of name=value pairs");
        }

        string? account = null, database = null, token = null;
        foreach (string key in builder.Keys)
        {
            var value = builder[key] as string;
            value = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            switch (key.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).ToUpperInvariant())
            {
                case "ACCOUNTID":
                    account = value;
                    break;
                case "DATABASE" or "DATABASEID":
                    database = value;
                    break;
                case "APITOKEN":
                    token = value;
                    break;
                default:
                    throw Invalid("it has a setting that is not AccountId, Database or ApiToken");
            }
        }

        return new D1ConnectionString(account, database, token ?? throw Invalid("it has no ApiToken"));
    }

    private static D1Exception Invalid(string reason) =>
        new($"The D1 connection string cannot be used: {reason}. Expected AccountId=…;Database=…;ApiToken=…");
}
