using System.Text;
using DataUi.Core.Connections;

namespace DataUi.Core.Formatting;

/// <summary>
/// Lays out SQL: keywords in upper case, each clause keyword on its own line with its content
/// indented below, one list item per line, joins and AND/OR conditions on new lines, CASE blocks
/// and subqueries indented, function calls and short lists inline, a blank line between statements.
/// Only whitespace and keyword case change: comments, strings and quoted names are kept exactly, and
/// the result is checked token by token against the input, so anything else returns null.
/// </summary>
public static class SqlFormatter
{
    private const string Indent = "    ";

    // Clauses that start a line and put their content on the lines below.
    private static readonly HashSet<string> Clauses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "HAVING", "VALUES", "UPDATE", "RETURNING", "WINDOW", "QUALIFY",
        "GROUP BY", "ORDER BY", "INSERT INTO", "INSERT", "DELETE FROM", "DELETE", "MERGE INTO", "MERGE",
    };

    // Clauses that start a line but keep their content beside them.
    private static readonly HashSet<string> InlineClauses = new(StringComparer.OrdinalIgnoreCase) { "LIMIT", "OFFSET", "FETCH" };

    private static readonly HashSet<string> SetOperators = new(StringComparer.OrdinalIgnoreCase) { "UNION", "UNION ALL", "EXCEPT", "INTERSECT", "MINUS" };

    // Clauses whose commas separate items that each get a line.
    private static readonly HashSet<string> ListClauses = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "GROUP BY", "ORDER BY", "SET", "VALUES", "WITH", "RETURNING", "FROM", "WINDOW",
    };

    private static readonly string[][] Phrases =
    [
        ["GROUP", "BY"], ["ORDER", "BY"], ["UNION", "ALL"], ["INSERT", "INTO"], ["DELETE", "FROM"], ["MERGE", "INTO"],
        ["LEFT", "OUTER", "JOIN"], ["RIGHT", "OUTER", "JOIN"], ["FULL", "OUTER", "JOIN"], ["LEFT", "JOIN"], ["RIGHT", "JOIN"],
        ["FULL", "JOIN"], ["INNER", "JOIN"], ["CROSS", "JOIN"], ["CROSS", "APPLY"], ["OUTER", "APPLY"], ["NATURAL", "JOIN"],
    ];

    private static readonly HashSet<string> Joins = new(StringComparer.OrdinalIgnoreCase)
    {
        "JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN", "INNER JOIN", "CROSS JOIN", "LEFT OUTER JOIN", "RIGHT OUTER JOIN",
        "FULL OUTER JOIN", "CROSS APPLY", "OUTER APPLY", "NATURAL JOIN",
    };

    // Words after which INSERT, UPDATE and DELETE are not statements: ON DELETE CASCADE, AFTER INSERT.
    private static readonly HashSet<string> ActionContext = new(StringComparer.OrdinalIgnoreCase) { "ON", "FOR", "AFTER", "BEFORE", "OF", "OR", "INSTEAD", "," };

    private static readonly HashSet<string> TransactSqlStatements = new(StringComparer.OrdinalIgnoreCase)
    {
        "DECLARE", "SET", "PRINT", "EXEC", "EXECUTE", "IF", "WHILE", "CREATE", "ALTER", "DROP", "TRUNCATE", "USE", "GRANT",
        "RAISERROR", "THROW",
    };

    // Words after a table name that are followed by its column list: INSERT INTO t (a, b).
    private static readonly HashSet<string> ColumnListAfter = new(StringComparer.OrdinalIgnoreCase)
    {
        "INTO", "INSERT INTO", "MERGE INTO", "TABLE", "REFERENCES", "ON", "INDEX", "VIEW",
    };

    // Keywords used as functions or types take no space before "(": LEFT(x, 2), varchar(10).
    private static readonly HashSet<string> CallableKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "LEFT", "RIGHT", "REPLACE", "COALESCE", "CAST", "CONVERT", "NULLIF", "IIF", "IF", "COUNT", "SUM", "MIN", "MAX", "AVG",
        "EXTRACT", "TRIM", "SUBSTRING", "POSITION", "OVERLAY", "CHAR", "VARCHAR", "NVARCHAR", "NCHAR", "DECIMAL", "NUMERIC",
        "DATETIME2", "DATETIMEOFFSET", "TIME", "TIMESTAMP", "FLOAT", "BINARY", "VARBINARY", "INTERVAL", "ROW", "ARRAY",
        "GROUPING", "OBJECT_ID", "ISNULL", "FORMAT", "CHARACTER", "BIT", "IDENTITY",
    };

    /// <summary>
    /// The formatted SQL, or null when it cannot be formatted safely: a mysql client DELIMITER
    /// script, or a result that would differ from the input in more than whitespace and keyword case.
    /// </summary>
    /// <param name="keywords">The dialect's keywords, which are written in upper case.</param>
    public static string? Format(string sql, DatabasePlatformKind platform, IReadOnlySet<string> keywords)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(keywords);
        if (sql.Split('\n').Any(line => line.TrimStart().StartsWith("DELIMITER ", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var tokens = SqlTokenizer.Tokenize(sql, platform);
        var formatted = new Layout(tokens, platform, keywords).Write();
        return Same(tokens, SqlTokenizer.Tokenize(formatted, platform)) ? formatted : null;
    }

    // The safety net: the same tokens in the same order, ignoring whitespace and keyword case.
    private static bool Same(List<SqlToken> before, List<SqlToken> after) =>
        before.Count == after.Count
        && before.Zip(after).All(pair => pair.First.Kind == pair.Second.Kind
            && (pair.First.Kind == SqlTokenKind.Word
                ? string.Equals(pair.First.Text, pair.Second.Text, StringComparison.OrdinalIgnoreCase)
                : pair.First.Text == pair.Second.Text));

    private enum FrameKind
    {
        Inline,
        Subquery,
        Block,
    }

    /// <summary>An open parenthesis and the clause state to restore when it closes.</summary>
    private sealed record Frame(FrameKind Kind, int OpenIndent, int ClauseIndent, string? Clause, bool InJoinCondition);

    private sealed class Layout(List<SqlToken> tokens, DatabasePlatformKind platform, IReadOnlySet<string> keywords)
    {
        private readonly StringBuilder output = new();
        private readonly Stack<Frame> frames = new();
        private readonly Stack<int> cases = new();
        private int clauseIndent;
        private string? clause;
        private bool lineStart = true;
        private int lineBegin;
        private int lineIndent;
        private bool betweenPending;
        private bool inJoinCondition;
        private bool tablePending;
        private int statementWords;
        private SqlToken? previous;
        private SqlToken? beforePrevious;
        private string? lastKeyword;
        private string? statementStart;

        private bool InInline => frames.Count > 0 && frames.Peek().Kind == FrameKind.Inline;

        private int ContentIndent => clauseIndent + 1;

        public string Write()
        {
            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index];
                if (token.BlankLineBefore && frames.Count == 0 && cases.Count == 0)
                {
                    BlankLine();
                }

                switch (token)
                {
                    case { Kind: SqlTokenKind.LineComment or SqlTokenKind.BlockComment }:
                        Comment(token, index);
                        break;
                    case { Kind: SqlTokenKind.Punctuation, Text: ";" }:
                        Emit(";", token, space: false);
                        EndStatement();
                        break;
                    case { Kind: SqlTokenKind.Punctuation, Text: "(" }:
                        Open(token, index);
                        break;
                    case { Kind: SqlTokenKind.Punctuation, Text: ")" }:
                        Close(token);
                        break;
                    case { Kind: SqlTokenKind.Punctuation, Text: "," }:
                        Emit(",", token, space: false);
                        if (frames.Count > 0 && frames.Peek().Kind == FrameKind.Block)
                        {
                            NewLine(ContentIndent);
                        }
                        else if (!InInline && cases.Count == 0 && clause is not null && ListClauses.Contains(clause))
                        {
                            NewLine(ContentIndent);
                        }

                        break;
                    case { Kind: SqlTokenKind.Word }:
                        index = Word(index);
                        break;
                    default:
                        Emit(token.Text, token);
                        break;
                }
            }

            var lines = output.ToString().Split('\n').Select(line => line.TrimEnd());
            return string.Join('\n', lines).Trim('\n', ' ');
        }

        private int Word(int index)
        {
            var token = tokens[index];
            var (phrase, last) = Phrase(index);
            var upper = phrase.ToUpperInvariant();
            var qualified = previous?.Text == "." || Next(last)?.Text == ".";
            if (qualified)
            {
                EmitWords(index, last, keyword: false);
                return last;
            }

            // T-SQL statements need no semicolon, so these words start a new one in a batch.
            if (platform == DatabasePlatformKind.SqlServer && statementWords > 0 && frames.Count == 0 && cases.Count == 0
                && TransactSqlStatements.Contains(upper) && !(upper == "SET" && clause is "UPDATE" or "MERGE" or "MERGE INTO")
                && previous?.Text.ToUpperInvariant() is not ("OR" or "ELSE" or ",")
                && statementStart is not ("IF" or "WHILE" or "BEGIN"))
            {
                EndStatement();
            }

            // IF, WHILE and BEGIN carry their body statements, so those are not split off.
            if (statementWords == 0)
            {
                statementStart = upper;
            }

            statementWords++;
            if (platform == DatabasePlatformKind.SqlServer && upper == "GO" && token.StartsLine)
            {
                NewLine(0);
                EmitWords(index, last, keyword: true);
                EndStatement();
                return last;
            }

            if (upper is "TABLE" && frames.Count == 0)
            {
                tablePending = true;
            }

            if (!InInline && cases.Count == 0)
            {
                if (SetOperators.Contains(upper))
                {
                    NewLine(clauseIndent);
                    EmitWords(index, last, keyword: true);
                    NewLine(clauseIndent);
                    return last;
                }

                if (StartsClause(upper))
                {
                    inJoinCondition = false;
                    betweenPending = false;
                    NewLine(clauseIndent);
                    EmitWords(index, last, keyword: true);
                    clause = upper;
                    NewLine(ContentIndent);
                    return last;
                }

                if (InlineClauses.Contains(upper))
                {
                    NewLine(clauseIndent);
                    EmitWords(index, last, keyword: true);
                    clause = upper;
                    return last;
                }

                if (Joins.Contains(upper))
                {
                    inJoinCondition = false;
                    NewLine(ContentIndent);
                    EmitWords(index, last, keyword: true);
                    return last;
                }
            }

            switch (upper)
            {
                case "ON" when !InInline && clause == "FROM":
                    inJoinCondition = true;
                    break;
                case "BETWEEN":
                    betweenPending = true;
                    break;
                case "AND" when betweenPending:
                    betweenPending = false;
                    break;
                case "AND" or "OR" when !InInline && cases.Count == 0:
                    NewLine(ContentIndent + (inJoinCondition ? 1 : 0));
                    break;
                case "CASE":
                    EmitWords(index, last, keyword: true);
                    cases.Push(CurrentIndent());
                    return last;
                case "WHEN" or "ELSE" when cases.Count > 0:
                    NewLine(cases.Peek() + 1);
                    break;
                case "END" when cases.Count > 0:
                    NewLine(cases.Pop());
                    break;
            }

            EmitWords(index, last, keyword: true);
            return last;
        }

        private bool StartsClause(string upper)
        {
            var before = previous?.Text;
            return upper switch
            {
                // WITH starts a common table expression only at the start of a statement or subquery.
                "WITH" => statementWords == 1 || before == "(",
                "SET" => clause is "UPDATE" || (clause is "MERGE" or "MERGE INTO" && string.Equals(before, "UPDATE", StringComparison.OrdinalIgnoreCase)),
                "INTO" => clause == "SELECT",
                "USING" => clause is "MERGE" or "MERGE INTO",
                "FROM" when string.Equals(before, "DISTINCT", StringComparison.OrdinalIgnoreCase)
                    && beforePrevious?.Text.ToUpperInvariant() is "IS" or "NOT" => false,
                "INSERT" or "INSERT INTO" or "UPDATE" or "DELETE" or "DELETE FROM" when before is not null && ActionContext.Contains(before) => false,
                _ => Clauses.Contains(upper),
            };
        }

        private (string Phrase, int Last) Phrase(int index)
        {
            foreach (var words in Phrases)
            {
                var matches = index + words.Length <= tokens.Count;
                for (var offset = 0; offset < words.Length && matches; offset++)
                {
                    var candidate = tokens[index + offset];
                    matches = candidate.Kind == SqlTokenKind.Word && string.Equals(candidate.Text, words[offset], StringComparison.OrdinalIgnoreCase);
                }

                if (matches)
                {
                    return (string.Join(' ', words), index + words.Length - 1);
                }
            }

            return (tokens[index].Text, index);
        }

        private void EmitWords(int first, int last, bool keyword)
        {
            for (var index = first; index <= last; index++)
            {
                var token = tokens[index];

                // Function names keep the case they were typed in, so max(x) and sum(x) stay alike.
                var isCall = CallableKeywords.Contains(token.Text) && Next(index)?.Text == "(";
                var upper = keyword && !isCall && keywords.Contains(token.Text);
                Emit(upper ? token.Text.ToUpperInvariant() : token.Text, token);
                if (upper)
                {
                    lastKeyword = first == last ? token.Text.ToUpperInvariant() : string.Join(' ', tokens.Skip(first).Take(last - first + 1).Select(word => word.Text.ToUpperInvariant()));
                }
            }
        }

        private void Open(SqlToken token, int index)
        {
            var space = previous switch
            {
                // A table name before its column list: INSERT INTO t (a, b), REFERENCES t (id).
                { Kind: SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier } when !keywords.Contains(previous.Text)
                    && lastKeyword is not null && ColumnListAfter.Contains(lastKeyword) => true,
                { Kind: SqlTokenKind.Word } word => keywords.Contains(word.Text) && !CallableKeywords.Contains(word.Text),
                { Kind: SqlTokenKind.Punctuation, Text: "(" or "." } => false,
                null => false,
                _ => previous.Kind != SqlTokenKind.QuotedIdentifier || tablePending,
            };
            var openIndent = CurrentIndent();
            Emit("(", token, space);
            var next = Next(index);
            if (next is { Kind: SqlTokenKind.Word } && next.Text.ToUpperInvariant() is "SELECT" or "WITH")
            {
                frames.Push(new Frame(FrameKind.Subquery, openIndent, clauseIndent, clause, inJoinCondition));
                clauseIndent = openIndent + 1;
                statementWords = 0;
                NewLine(clauseIndent);
                return;
            }

            if (tablePending && frames.Count == 0)
            {
                tablePending = false;
                frames.Push(new Frame(FrameKind.Block, openIndent, clauseIndent, clause, inJoinCondition));
                clauseIndent = openIndent;
                NewLine(ContentIndent);
                return;
            }

            frames.Push(new Frame(FrameKind.Inline, openIndent, clauseIndent, clause, inJoinCondition));
        }

        private void Close(SqlToken token)
        {
            if (frames.Count == 0 || frames.Peek().Kind == FrameKind.Inline)
            {
                if (frames.Count > 0)
                {
                    frames.Pop();
                }

                Emit(")", token, space: false);
                return;
            }

            var frame = frames.Pop();
            clauseIndent = frame.ClauseIndent;
            clause = frame.Clause;
            inJoinCondition = frame.InJoinCondition;
            NewLine(frame.OpenIndent);
            Emit(")", token, space: false);
        }

        // A comment that began a line in the source keeps its own line.
        private void Comment(SqlToken token, int index)
        {
            if (token.StartsLine && !lineStart)
            {
                NewLine(CurrentIndent());
            }

            Emit(token.Text, token);
            if (token.Kind == SqlTokenKind.LineComment || Next(index) is { StartsLine: true })
            {
                NewLine(CurrentIndent());
            }
        }

        private void EndStatement()
        {
            frames.Clear();
            cases.Clear();
            clauseIndent = 0;
            clause = null;
            lastKeyword = null;
            inJoinCondition = false;
            betweenPending = false;
            tablePending = false;
            statementWords = 0;
            BlankLine();
        }

        private void Emit(string text, SqlToken token, bool? space = null)
        {
            if (!lineStart && (space ?? NeedsSpace(token)))
            {
                output.Append(' ');
            }

            output.Append(text);
            lineStart = false;
            beforePrevious = previous;
            previous = token;
        }

        private bool NeedsSpace(SqlToken token) =>
            previous is not null
            && previous.Text is not ("(" or "." or "::")
            && token.Text is not ("," or ";" or ")" or "." or "::")
            && !(previous.IsUnary && previous.Kind == SqlTokenKind.Operator);

        private void NewLine(int indent)
        {
            if (lineStart)
            {
                // Re-indent the empty line rather than leave a blank one.
                output.Length = lineBegin;
            }
            else
            {
                output.Append('\n');
            }

            lineBegin = output.Length;
            lineIndent = Math.Max(0, indent);
            for (var level = 0; level < lineIndent; level++)
            {
                output.Append(Indent);
            }

            lineStart = true;
        }

        private void BlankLine()
        {
            var length = output.Length;
            while (length > 0 && output[length - 1] is ' ' or '\n')
            {
                length--;
            }

            if (length == 0)
            {
                return;
            }

            output.Length = length;
            output.Append("\n\n");
            lineBegin = output.Length;
            lineIndent = 0;
            lineStart = true;
        }

        private int CurrentIndent() => lineIndent;

        private SqlToken? Next(int index) => index + 1 < tokens.Count ? tokens[index + 1] : null;
    }
}
