namespace DataUi.Core.Execution;

/// <summary>What a batch's DDL may have changed, so cached introspection can be refreshed.</summary>
/// <param name="DatabaseListChanged">A database (or a MySQL schema, which is a database) was created, altered or dropped.</param>
public sealed record SchemaChange(bool DatabaseListChanged);

public static class SchemaChanges
{
    private static readonly HashSet<string> DdlWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "CREATE", "ALTER", "DROP", "RENAME", "SP_RENAME",
    };

    /// <summary>
    /// Looks for DDL keywords outside comments, strings and quoted names. A false positive only costs
    /// a refresh; DDL run through dynamic SQL is not seen.
    /// </summary>
    public static SchemaChange? Detect(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var changed = false;
        var databaseListChanged = false;
        string? previousWord = null;
        var index = 0;
        while (index < sql.Length)
        {
            var character = sql[index];
            if (character == '-' && Next(sql, index) == '-')
            {
                index = SkipPast(sql, index + 2, "\n");
            }
            else if (character == '/' && Next(sql, index) == '*')
            {
                index = SkipPast(sql, index + 2, "*/");
            }
            else if (character is '\'' or '"' or '`')
            {
                index = SkipPast(sql, index + 1, character.ToString());
            }
            else if (character == '[')
            {
                index = SkipPast(sql, index + 1, "]");
            }
            else if (character == '$' && DollarTag(sql, index) is { } tag)
            {
                index = SkipPast(sql, index + tag.Length, tag);
            }
            else if (char.IsLetter(character) || character == '_')
            {
                var start = index;
                while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '$' or '@' or '#'))
                {
                    index++;
                }

                var word = sql[start..index];
                if (DdlWords.Contains(word))
                {
                    changed = true;
                }
                else if (previousWord is not null
                    && (word.Equals("DATABASE", StringComparison.OrdinalIgnoreCase) || word.Equals("SCHEMA", StringComparison.OrdinalIgnoreCase))
                    && (previousWord.Equals("CREATE", StringComparison.OrdinalIgnoreCase)
                        || previousWord.Equals("ALTER", StringComparison.OrdinalIgnoreCase)
                        || previousWord.Equals("DROP", StringComparison.OrdinalIgnoreCase)))
                {
                    databaseListChanged = true;
                }

                previousWord = word;
            }
            else
            {
                index++;
            }
        }

        return changed ? new SchemaChange(databaseListChanged) : null;
    }

    private static char Next(string sql, int index) => index + 1 < sql.Length ? sql[index + 1] : '\0';

    // A quote doubled inside a string ends one string and starts the next, which skips the same text.
    private static int SkipPast(string sql, int from, string terminator)
    {
        var end = sql.IndexOf(terminator, from, StringComparison.Ordinal);
        return end < 0 ? sql.Length : end + terminator.Length;
    }

    // PostgreSQL dollar quoting: $$ or $tag$.
    private static string? DollarTag(string sql, int index)
    {
        var end = index + 1;
        while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_'))
        {
            end++;
        }

        return end < sql.Length && sql[end] == '$' && (end == index + 1 || !char.IsDigit(sql[index + 1]))
            ? sql[index..(end + 1)]
            : null;
    }
}
