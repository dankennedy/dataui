using DataUi.Core.Connections;

namespace DataUi.Core.Formatting;

/// <summary>Splits a script into statements, and tells which statements change data.</summary>
public static class SqlStatements
{
    // Words that start a statement which writes, when they open it (after any WITH clause).
    private static readonly HashSet<string> WritingWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "REPLACE", "TRUNCATE", "CREATE", "ALTER", "DROP", "RENAME",
        "GRANT", "REVOKE", "EXEC", "EXECUTE", "CALL", "DO", "COPY", "LOAD", "VACUUM", "REINDEX", "CLUSTER",
        "BULK", "DBCC", "SP_RENAME",
    };

    /// <summary>
    /// The statements of <paramref name="sql"/>, as written (comments kept, outer whitespace trimmed):
    /// split at semicolons outside strings, comments and quoted names, and for SQL Server at GO lines
    /// instead, since T-SQL batches run whole. Statements holding only comments are dropped.
    /// </summary>
    public static IReadOnlyList<string> Split(string sql, DatabasePlatformKind platform)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var statements = new List<string>();
        var tokens = SqlTokenizer.Tokenize(sql, platform);
        var start = 0;
        var offset = 0;
        var hasCode = false;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];

            // Tokens are exact slices of the source separated only by whitespace, so each is found
            // at or after the end of the one before.
            var position = sql.IndexOf(token.Text, offset, StringComparison.Ordinal);
            offset = position + token.Text.Length;
            var separator = platform == DatabasePlatformKind.SqlServer
                ? IsGo(tokens, index)
                : token is { Kind: SqlTokenKind.Punctuation, Text: ";" };
            if (separator)
            {
                Add(position);
                start = offset;
                hasCode = false;
            }
            else if (token.Kind is not (SqlTokenKind.LineComment or SqlTokenKind.BlockComment))
            {
                hasCode = true;
            }
        }

        Add(sql.Length);
        return statements;

        void Add(int end)
        {
            if (hasCode)
            {
                statements.Add(sql[start..end].Trim());
            }
        }
    }

    /// <summary>
    /// True when the statement may change data or schema: it starts (after a WITH clause) with a
    /// writing word, or is a SELECT … INTO. Running it to get an actual plan would make the change.
    /// </summary>
    public static bool ChangesData(string statement, DatabasePlatformKind platform)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var words = SqlTokenizer.Tokenize(statement, platform)
            .Where(token => token.Kind == SqlTokenKind.Word)
            .Select(token => token.Text)
            .ToList();
        if (words.Count == 0)
        {
            return false;
        }

        if (WritingWords.Contains(words[0]))
        {
            return true;
        }

        // WITH … then the statement proper; and SELECT … INTO creates a table (SQL Server) or fills
        // variables (MySQL, harmless but still run), so treat both as writing.
        return words.Skip(1).Any(word => word.Equals("INTO", StringComparison.OrdinalIgnoreCase))
            || (words[0].Equals("WITH", StringComparison.OrdinalIgnoreCase)
                && words.Any(word => WritingWords.Contains(word) && !word.Equals("DO", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The statement's first keyword, upper-cased; empty when it has none.</summary>
    public static string FirstWord(string statement, DatabasePlatformKind platform) =>
        SqlTokenizer.Tokenize(statement, platform).FirstOrDefault(token => token.Kind == SqlTokenKind.Word)?.Text.ToUpperInvariant()
        ?? string.Empty;

    private static bool IsGo(List<SqlToken> tokens, int index) =>
        tokens[index] is { Kind: SqlTokenKind.Word, StartsLine: true } token
        && token.Text.Equals("GO", StringComparison.OrdinalIgnoreCase)
        && (index + 1 == tokens.Count || tokens[index + 1].StartsLine);
}
