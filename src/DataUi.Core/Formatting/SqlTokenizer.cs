using DataUi.Core.Connections;

namespace DataUi.Core.Formatting;

public enum SqlTokenKind
{
    Word,
    QuotedIdentifier,
    StringLiteral,
    Number,
    Variable,
    LineComment,
    BlockComment,
    Operator,
    Punctuation,
}

/// <param name="StartsLine">First token on its line in the source.</param>
/// <param name="BlankLineBefore">An empty line separated it from the previous token in the source.</param>
/// <param name="IsUnary">A + or - sign that belongs to what follows (-1), not a binary operator.</param>
public sealed record SqlToken(SqlTokenKind Kind, string Text, bool StartsLine, bool BlankLineBefore, bool IsUnary = false);

/// <summary>
/// Splits SQL into tokens for the formatter, with each dialect's quoting: T-SQL [names] and N'…',
/// PostgreSQL E'…' and $tag$ bodies, MySQL backticks, # comments and backslash escapes. Whitespace
/// is not a token; where it held a line break or an empty line is recorded on the next token.
/// </summary>
public static class SqlTokenizer
{
    private static readonly string[] Operators =
        ["::", "<=", ">=", "<>", "!=", "||", "->>", "->", "#>>", "#>", "@>", "<@", ":=", "+=", "-=", "*=", "/=", "%=", "&&", "=>"];

    // Words after which + or - is a sign, not addition or subtraction.
    private static readonly HashSet<string> SignAfter = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WHERE", "AND", "OR", "NOT", "THEN", "ELSE", "WHEN", "RETURN", "ON", "SET", "VALUES", "IS", "LIKE", "BETWEEN",
        "CASE", "IN", "BY", "HAVING", "LIMIT", "OFFSET", "TOP", "DEFAULT",
    };

    public static List<SqlToken> Tokenize(string sql, DatabasePlatformKind platform)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var tokens = new List<SqlToken>();
        var index = 0;
        var startsLine = true;
        var blankLine = false;
        while (index < sql.Length)
        {
            var character = sql[index];
            if (char.IsWhiteSpace(character))
            {
                var newlines = 0;
                while (index < sql.Length && char.IsWhiteSpace(sql[index]))
                {
                    newlines += sql[index] == '\n' ? 1 : 0;
                    index++;
                }

                startsLine |= newlines > 0;
                blankLine |= newlines > 1;
                continue;
            }

            var start = index;
            var kind = Scan(sql, ref index, platform);
            var text = sql[start..index];
            var unary = kind == SqlTokenKind.Operator && text is "-" or "+" && IsSignPosition(tokens);
            tokens.Add(new SqlToken(kind, text, startsLine || tokens.Count == 0, blankLine, unary));
            startsLine = false;
            blankLine = false;
        }

        return tokens;
    }

    private static bool IsSignPosition(List<SqlToken> tokens) =>
        tokens.Count == 0 || tokens[^1] switch
        {
            { Kind: SqlTokenKind.Operator } => true,
            { Kind: SqlTokenKind.Punctuation, Text: "(" or "," or ";" } => true,
            { Kind: SqlTokenKind.Word } word => SignAfter.Contains(word.Text),
            _ => false,
        };

    private static SqlTokenKind Scan(string sql, ref int index, DatabasePlatformKind platform)
    {
        var character = sql[index];
        var next = index + 1 < sql.Length ? sql[index + 1] : '\0';

        if (character == '-' && next == '-')
        {
            return ToLineEnd(sql, ref index);
        }

        if (character == '#' && platform == DatabasePlatformKind.MySql)
        {
            return ToLineEnd(sql, ref index);
        }

        if (character == '/' && next == '*')
        {
            var end = sql.IndexOf("*/", index + 2, StringComparison.Ordinal);
            index = end < 0 ? sql.Length : end + 2;
            return SqlTokenKind.BlockComment;
        }

        // String prefixes: N'…' (T-SQL), E'…' (PostgreSQL), X'…' and B'…' literals.
        if (character is 'N' or 'n' or 'E' or 'e' or 'X' or 'x' or 'B' or 'b' && next == '\'')
        {
            var escapes = character is 'E' or 'e' || platform == DatabasePlatformKind.MySql;
            index++;
            Quoted(sql, ref index, '\'', escapes);
            return SqlTokenKind.StringLiteral;
        }

        switch (character)
        {
            case '\'':
                Quoted(sql, ref index, '\'', platform == DatabasePlatformKind.MySql);
                return SqlTokenKind.StringLiteral;
            case '"':
                Quoted(sql, ref index, '"', platform == DatabasePlatformKind.MySql);
                return platform == DatabasePlatformKind.MySql ? SqlTokenKind.StringLiteral : SqlTokenKind.QuotedIdentifier;
            case '`':
                Quoted(sql, ref index, '`', escapes: false);
                return SqlTokenKind.QuotedIdentifier;
            case '[' when platform is DatabasePlatformKind.SqlServer or DatabasePlatformKind.Sqlite:
                var close = sql.IndexOf(']', index + 1);
                while (close >= 0 && close + 1 < sql.Length && sql[close + 1] == ']')
                {
                    close = sql.IndexOf(']', close + 2);
                }

                index = close < 0 ? sql.Length : close + 1;
                return SqlTokenKind.QuotedIdentifier;
            case '$' when platform == DatabasePlatformKind.PostgreSql && DollarTag(sql, index) is { } tag:
                var bodyEnd = sql.IndexOf(tag, index + tag.Length, StringComparison.Ordinal);
                index = bodyEnd < 0 ? sql.Length : bodyEnd + tag.Length;
                return SqlTokenKind.StringLiteral;
            case '@' when char.IsLetter(next) || next is '_' or '@':
            case '$' when char.IsDigit(next):
            case ':' when (char.IsLetter(next) || next == '_') && platform != DatabasePlatformKind.SqlServer:
                index++;
                while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '@' or '$' or '#'))
                {
                    index++;
                }

                return SqlTokenKind.Variable;
            case '?':
                index++;
                while (index < sql.Length && char.IsDigit(sql[index]))
                {
                    index++;
                }

                return SqlTokenKind.Variable;
        }

        if (char.IsDigit(character) || (character == '.' && char.IsDigit(next)))
        {
            index++;
            while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] == '.'
                || (sql[index] is '+' or '-' && sql[index - 1] is 'e' or 'E' && !sql[..index].StartsWith("0x", StringComparison.OrdinalIgnoreCase))))
            {
                index++;
            }

            return SqlTokenKind.Number;
        }

        if (char.IsLetter(character) || character is '_' or '#')
        {
            while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '$' or '#' or '@'))
            {
                index++;
            }

            return SqlTokenKind.Word;
        }

        if (character is '(' or ')' or ',' or ';' or '.')
        {
            index++;
            return SqlTokenKind.Punctuation;
        }

        foreach (var symbol in Operators)
        {
            if (string.CompareOrdinal(sql, index, symbol, 0, symbol.Length) == 0)
            {
                index += symbol.Length;
                return SqlTokenKind.Operator;
            }
        }

        index++;
        return SqlTokenKind.Operator;
    }

    private static SqlTokenKind ToLineEnd(string sql, ref int index)
    {
        var end = sql.IndexOf('\n', index);
        index = end < 0 ? sql.Length : end;
        while (index > 0 && sql[index - 1] == '\r')
        {
            index--;
        }

        return SqlTokenKind.LineComment;
    }

    // A doubled quote stays inside; with escapes, a backslash escapes the next character.
    private static void Quoted(string sql, ref int index, char quote, bool escapes)
    {
        index++;
        while (index < sql.Length)
        {
            if (escapes && sql[index] == '\\')
            {
                index += 2;
                continue;
            }

            if (sql[index] == quote)
            {
                if (index + 1 < sql.Length && sql[index + 1] == quote)
                {
                    index += 2;
                    continue;
                }

                index++;
                return;
            }

            index++;
        }
    }

    private static string? DollarTag(string sql, int index)
    {
        var end = index + 1;
        while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_'))
        {
            end++;
        }

        return end < sql.Length && sql[end] == '$' && (end == index + 1 || !char.IsDigit(sql[index + 1])) ? sql[index..(end + 1)] : null;
    }
}
