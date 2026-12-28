using System.Text;
using System.Text.Json;
using DataUi.Core.Connections;
using TextMateSharp.Internal.Grammars.Reader;
using TextMateSharp.Internal.Types;

namespace DataUi.App.Views.Highlighting;

/// <summary>
/// TextMate grammars for each SQL dialect, built from word lists so each platform highlights its own
/// keywords, types, functions, quoting and variables. Scope names follow the TextMate conventions
/// the bundled Dark+ and Light+ themes colour.
/// </summary>
public static class SqlGrammars
{
    private static SqlDialect[] Dialects => field ??= [TransactSql(), PostgreSql(), MySql(), Sqlite()];

    private static readonly Dictionary<string, HashSet<string>> KnownWords = [];

    /// <summary>True when <paramref name="word"/> is one of the dialect's keywords, types or functions.</summary>
    public static bool IsKnownWord(DatabasePlatformKind platform, string word)
    {
        var scope = ScopeFor(platform);
        HashSet<string> words;
        lock (KnownWords)
        {
            if (!KnownWords.TryGetValue(scope, out words!))
            {
                var dialect = Array.Find(Dialects, candidate => candidate.Scope == scope)!;
                words = new HashSet<string>([.. dialect.Keywords, .. dialect.Control, .. dialect.Types, .. dialect.Functions, .. dialect.Constants], StringComparer.OrdinalIgnoreCase);
                KnownWords[scope] = words;
            }
        }

        return words.Contains(word.TrimStart('@'));
    }

    /// <summary>The dialect's keywords, control words and constants (NULL), which the formatter writes in upper case.</summary>
    public static IReadOnlySet<string> KeywordsFor(DatabasePlatformKind platform)
    {
        var dialect = Array.Find(Dialects, candidate => candidate.Scope == ScopeFor(platform))!;
        return new HashSet<string>([.. dialect.Keywords, .. dialect.Control, .. dialect.Constants], StringComparer.OrdinalIgnoreCase);
    }

    public static string ScopeFor(DatabasePlatformKind platform) => platform switch
    {
        DatabasePlatformKind.SqlServer => "source.sql.tsql",
        DatabasePlatformKind.PostgreSql => "source.sql.postgresql",
        DatabasePlatformKind.MySql => "source.sql.mysql",
        DatabasePlatformKind.Sqlite or DatabasePlatformKind.CloudflareD1 => "source.sql.sqlite",
        _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unknown platform."),
    };

    /// <summary>The grammar for <paramref name="scopeName"/>, or null when it is not a DataUi dialect.</summary>
    public static IRawGrammar? TryLoad(string scopeName)
    {
        var dialect = Array.Find(Dialects, candidate => candidate.Scope == scopeName);
        if (dialect is null)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(ToJson(dialect))));
        return GrammarReader.ReadGrammarSync(reader);
    }

    public static string ToJson(SqlDialect dialect)
    {
        var patterns = new List<object?>();
        patterns.AddRange(dialect.Comments);
        patterns.AddRange(dialect.Strings);
        patterns.AddRange(dialect.QuotedIdentifiers);
        patterns.AddRange(dialect.Variables);
        patterns.Add(Match(@"\b(?:0[xX][0-9A-Fa-f]+|\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|\.\d+(?:[eE][+-]?\d+)?)\b", "constant.numeric.sql"));
        patterns.Add(Words(dialect.Constants, "constant.language.sql"));

        // Built-in functions only when called, so LEFT JOIN stays a keyword and LEFT(...) a function.
        patterns.Add(new Dictionary<string, object>
        {
            ["match"] = $@"(?i)\b(?:{Alternation(dialect.Functions)})(?=\s*\()",
            ["name"] = "support.function.sql",
        });
        patterns.Add(Words(dialect.Control, "keyword.control.sql"));
        patterns.Add(Words(dialect.Types, "support.type.sql"));
        patterns.Add(Words(dialect.Keywords, "keyword.other.sql"));
        patterns.Add(Match(@"<=|>=|<>|!=|=|<|>|\|\||::|\+|-|\*|/|%", "keyword.operator.sql"));

        var grammar = new Dictionary<string, object>
        {
            ["name"] = dialect.Name,
            ["scopeName"] = dialect.Scope,
            ["fileTypes"] = Array.Empty<string>(),
            ["patterns"] = patterns.OfType<object>().ToArray(),
        };
        return JsonSerializer.Serialize(grammar);
    }

    private static Dictionary<string, object> Match(string regex, string scope) => new() { ["match"] = regex, ["name"] = scope };

    // An empty list yields no rule: an empty alternation would match at every word boundary.
    private static Dictionary<string, object>? Words(IReadOnlyCollection<string> words, string scope) =>
        words.Count == 0 ? null : Match($@"(?i)\b(?:{Alternation(words)})\b", scope);

    // Longest first, so a word is not cut short by a shorter one that prefixes it.
    private static string Alternation(IEnumerable<string> words) =>
        string.Join('|', words.Select(word => word.ToUpperInvariant()).Distinct().OrderByDescending(word => word.Length).Select(System.Text.RegularExpressions.Regex.Escape));

    private static Dictionary<string, object> LineComment(string start) => Match($"{System.Text.RegularExpressions.Regex.Escape(start)}.*$", "comment.line.sql");

    private static Dictionary<string, object> BlockComment() => new()
    {
        ["begin"] = @"/\*",
        ["end"] = @"\*/",
        ["name"] = "comment.block.sql",
    };

    /// <param name="begin">Opening delimiter regex, including any prefix such as N or E.</param>
    /// <param name="quote">The closing quote character.</param>
    /// <param name="backslashEscapes">Whether a backslash escapes the next character.</param>
    private static Dictionary<string, object> Quoted(string begin, char quote, string scope, bool backslashEscapes = false)
    {
        var escapedQuote = System.Text.RegularExpressions.Regex.Escape(quote.ToString());
        var escapes = new List<object> { Match(escapedQuote + escapedQuote, "constant.character.escape.sql") };
        if (backslashEscapes)
        {
            escapes.Add(Match(@"\\.", "constant.character.escape.sql"));
        }

        return new Dictionary<string, object>
        {
            ["begin"] = begin,
            // A doubled quote is an escape, not the end; TextMate tries the end rule first.
            ["end"] = $"{escapedQuote}(?!{escapedQuote})",
            ["name"] = scope,
            ["patterns"] = escapes.ToArray(),
        };
    }

    private const string StringScope = "string.quoted.sql";

    // Quoted names are matched so keywords inside them are not highlighted; the scope has no colour.
    private const string IdentifierScope = "meta.identifier.quoted.sql";

    private static readonly string[] AnsiKeywords =
    [
        "add", "all", "alter", "and", "any", "as", "asc", "between", "by", "cascade", "case", "check", "column",
        "commit", "constraint", "create", "cross", "current_date", "current_time", "current_timestamp", "current_user",
        "database", "default", "delete", "desc", "distinct", "drop", "else", "end", "escape", "except", "exists",
        "fetch", "first", "foreign", "from", "full", "function", "grant", "group", "having", "in", "index", "inner",
        "insert", "intersect", "into", "is", "join", "key", "last", "left", "like", "not", "nulls", "offset", "on",
        "only", "or", "order", "outer", "over", "partition", "primary", "procedure", "range", "recursive",
        "references", "replace", "returns", "revoke", "right", "rollback", "row", "rows", "schema", "select", "set",
        "table", "temporary", "then", "to", "transaction", "trigger", "union", "unique", "update", "using", "values",
        "view", "when", "where", "window", "with", "next", "natural", "cast", "collate", "sequence", "truncate",
    ];

    private static readonly string[] AnsiConstants = ["null", "true", "false"];

    private static SqlDialect TransactSql() => new(
        "T-SQL",
        "source.sql.tsql",
        Keywords:
        [
            .. AnsiKeywords, "apply", "authorization", "browse", "caller", "clustered", "close", "contains", "cursor",
            "deallocate", "delay", "deny", "disable", "enable", "encryption", "exec", "execute", "fillfactor", "for",
            "freetext", "holdlock", "identity", "include", "json", "matched", "max", "merge", "nocheck", "nocount",
            "nolock", "nonclustered", "of", "off", "open", "option", "output", "owner", "path", "percent", "pivot",
            "print", "raiserror", "readuncommitted", "recompile", "root", "rowlock", "save", "schemabinding", "source",
            "statistics", "synonym", "tablock", "target", "ties", "top", "tran", "unpivot", "updlock", "use", "user",
            "xact_abort", "xml", "ansi_nulls", "quoted_identifier", "login", "role", "elements", "auto", "raw", "proc",
            "readonly", "nowait", "rowcount",
        ],
        Control: ["begin", "break", "catch", "continue", "else", "end", "go", "goto", "if", "return", "throw", "try", "waitfor", "while", "declare"],
        Types:
        [
            "bigint", "binary", "bit", "char", "cursor", "date", "datetime", "datetime2", "datetimeoffset", "decimal",
            "float", "geography", "geometry", "hierarchyid", "image", "int", "money", "nchar", "ntext", "numeric",
            "nvarchar", "real", "rowversion", "smalldatetime", "smallint", "smallmoney", "sql_variant", "sysname",
            "text", "time", "timestamp", "tinyint", "uniqueidentifier", "varbinary", "varchar", "xml",
        ],
        Functions:
        [
            "abs", "avg", "cast", "ceiling", "charindex", "checksum", "choose", "coalesce", "concat", "concat_ws",
            "convert", "count", "count_big", "datalength", "dateadd", "datediff", "datediff_big", "datefromparts",
            "datename", "datepart", "day", "db_id", "db_name", "dense_rank", "eomonth", "error_line", "error_message",
            "error_number", "error_procedure", "error_severity", "error_state", "first_value", "floor", "format",
            "getdate", "getutcdate", "has_dbaccess", "hashbytes", "ident_current", "iif", "isjson", "isnull",
            "json_modify", "json_query", "json_value", "lag", "last_value", "lead", "left", "len", "lower", "ltrim",
            "max", "min", "month", "newid", "newsequentialid", "ntile", "nullif", "object_definition", "object_id",
            "object_name", "openjson", "parse", "patindex", "power", "quotename", "rand", "rank", "replace", "replicate",
            "reverse", "right", "round", "row_number", "rtrim", "schema_name", "scope_identity", "serverproperty",
            "space", "sqrt", "str", "string_agg", "string_split", "stuff", "substring", "sum", "suser_sname",
            "sysdatetime", "sysdatetimeoffset", "sysutcdatetime", "trim", "try_cast", "try_convert", "try_parse",
            "upper", "user_name", "year", "exists",
        ],
        Constants: AnsiConstants,
        Comments: [LineComment("--"), BlockComment()],
        Strings: [Quoted("[Nn]?'", '\'', StringScope)],
        QuotedIdentifiers: [Quoted(@"\[", ']', IdentifierScope), Quoted("\"", '"', IdentifierScope)],
        Variables: [Match(@"@@?[A-Za-z_#$][\w#$@]*", "variable.other.sql")]);

    private static SqlDialect PostgreSql() => new(
        "PostgreSQL",
        "source.sql.postgresql",
        Keywords:
        [
            .. AnsiKeywords, "always", "analyze", "array", "call", "concurrently", "conflict", "copy", "definer",
            "do", "domain", "enum", "excluded", "execute", "explain", "extension", "filter", "generated", "ilike",
            "immutable", "inherits", "inout", "invoker", "language", "lateral", "limit", "listen", "materialized",
            "nothing", "notify", "ordinality", "out", "owned", "owner", "plpgsql", "publication", "query", "refresh",
            "reset", "returning", "role", "security", "setof", "show", "similar", "stable", "stdin", "stdout",
            "stored", "strict", "tablesample", "type", "vacuum", "variadic", "verbose", "volatile", "within",
            "identity", "notice", "warning", "info", "debug", "log", "found", "for", "of", "replica", "cost",
        ],
        Control:
        [
            "begin", "continue", "declare", "else", "elsif", "end", "exception", "exit", "for", "foreach", "if", "loop",
            "perform", "raise", "return", "while",
        ],
        Types:
        [
            "bigint", "bigserial", "bit", "bool", "boolean", "box", "bytea", "char", "character", "cidr", "circle",
            "date", "decimal", "double precision", "float4", "float8", "inet", "int", "int2", "int4", "int8", "integer",
            "interval", "json", "jsonb", "line", "macaddr", "money", "numeric", "oid", "point", "polygon", "real",
            "record", "regclass", "serial", "smallint", "smallserial", "text", "time", "timestamp", "timestamptz",
            "timetz", "trigger", "tsquery", "tsvector", "uuid", "varchar", "void", "xml", "varying", "zone",
        ],
        Functions:
        [
            "abs", "age", "array_agg", "array_length", "avg", "btrim", "ceil", "coalesce", "concat", "concat_ws",
            "count", "current_setting", "date_part", "date_trunc", "decode", "dense_rank", "encode", "extract",
            "format", "gen_random_uuid", "generate_series", "greatest", "json_agg", "json_build_object", "jsonb_agg",
            "jsonb_build_object", "jsonb_set", "lag", "lead", "least", "left", "length", "lower", "lpad", "ltrim",
            "max", "md5", "min", "now", "nullif", "pg_get_functiondef", "pg_get_viewdef", "pg_typeof", "position",
            "quote_ident", "quote_literal", "random", "rank", "regexp_matches", "regexp_replace", "replace", "right",
            "round", "row_number", "rpad", "rtrim", "set_config", "split_part", "string_agg", "substr", "substring",
            "sum", "to_char", "to_date", "to_json", "to_jsonb", "to_timestamp", "trim", "unnest", "upper", "floor",
            "exists", "cast",
        ],
        Constants: AnsiConstants,
        Comments: [LineComment("--"), BlockComment()],
        Strings:
        [
            Quoted("[Ee]'", '\'', StringScope, backslashEscapes: true),
            Quoted("'", '\'', StringScope),

            // Dollar-quoted bodies hold PL/pgSQL or SQL, so they are highlighted as code.
            new Dictionary<string, object>
            {
                ["begin"] = @"(\$([A-Za-z_][A-Za-z_0-9]*)?\$)",
                ["end"] = @"(\1)",
                ["beginCaptures"] = new Dictionary<string, object> { ["1"] = new Dictionary<string, object> { ["name"] = "punctuation.definition.string.sql" } },
                ["endCaptures"] = new Dictionary<string, object> { ["1"] = new Dictionary<string, object> { ["name"] = "punctuation.definition.string.sql" } },
                ["patterns"] = new object[] { new Dictionary<string, object> { ["include"] = "$self" } },
            },
        ],
        QuotedIdentifiers: [Quoted("\"", '"', IdentifierScope)],
        Variables: [Match(@"\$\d+", "variable.parameter.sql")]);

    private static SqlDialect MySql() => new(
        "MySQL",
        "source.sql.mysql",
        Keywords:
        [
            .. AnsiKeywords, "against", "auto_increment", "call", "charset", "condition", "contains", "definer",
            "delayed", "delimiter", "describe", "deterministic", "div", "duplicate", "engine", "explain", "fulltext",
            "global", "handler", "high_priority", "ignore", "interval", "limit", "lock", "low_priority", "match",
            "mod", "modifies", "processlist", "reads", "regexp", "resignal", "rlike", "security", "session", "show",
            "signal", "spatial", "sql", "sql_calc_found_rows", "status", "straight_join", "tables", "unlock",
            "unsigned", "use", "variables", "xor", "zerofill", "cursor", "for", "of", "character",
        ],
        Control: ["begin", "declare", "else", "elseif", "end", "if", "iterate", "leave", "loop", "repeat", "return", "until", "while"],
        Types:
        [
            "bigint", "binary", "bit", "blob", "bool", "boolean", "char", "date", "datetime", "decimal", "double",
            "enum", "float", "geometry", "int", "integer", "json", "longblob", "longtext", "mediumblob", "mediumint",
            "mediumtext", "numeric", "point", "smallint", "text", "time", "timestamp", "tinyblob", "tinyint",
            "tinytext", "varbinary", "varchar", "year",
        ],
        Functions:
        [
            "abs", "avg", "cast", "ceil", "ceiling", "char_length", "coalesce", "concat", "concat_ws", "convert",
            "count", "curdate", "curtime", "database", "date_add", "date_format", "date_sub", "datediff", "day",
            "dense_rank", "floor", "found_rows", "from_unixtime", "group_concat", "if", "ifnull", "instr",
            "json_array", "json_arrayagg", "json_contains", "json_extract", "json_object", "json_objectagg",
            "json_unquote", "lag", "last_insert_id", "lcase", "lead", "left", "length", "locate", "lower", "lpad",
            "max", "md5", "min", "month", "now", "nullif", "rand", "rank", "replace", "right", "round", "row_count",
            "row_number", "rpad", "sha1", "sha2", "str_to_date", "substr", "substring", "sum", "sysdate",
            "timestampdiff", "trim", "ucase", "unix_timestamp", "upper", "user", "utc_timestamp", "uuid", "year",
            "exists",
        ],
        Constants: AnsiConstants,
        Comments: [LineComment("-- "), LineComment("#"), BlockComment()],
        Strings: [Quoted("'", '\'', StringScope, backslashEscapes: true), Quoted("\"", '"', StringScope, backslashEscapes: true)],
        QuotedIdentifiers: [Quoted("`", '`', IdentifierScope)],
        Variables: [Match(@"@@?[A-Za-z_$][\w$.]*", "variable.other.sql")]);

    private static SqlDialect Sqlite() => new(
        "SQLite",
        "source.sql.sqlite",
        Keywords:
        [
            .. AnsiKeywords, "abort", "always", "analyze", "attach", "autoincrement", "conflict", "deferrable",
            "deferred", "detach", "do", "each", "exclusive", "explain", "fail", "for", "generated", "glob", "if",
            "ignore", "immediate", "indexed", "initially", "instead", "limit", "match", "nocase", "nothing", "of",
            "plan", "pragma", "query", "raise", "regexp", "returning", "rowid", "stored", "strict", "temp", "vacuum",
            "virtual", "without", "begin", "binary",
        ],
        Control: [],
        Types: ["any", "blob", "boolean", "date", "datetime", "int", "integer", "numeric", "real", "text", "varchar"],
        Functions:
        [
            "abs", "avg", "changes", "char", "coalesce", "count", "date", "datetime", "dense_rank", "format", "glob",
            "group_concat", "hex", "ifnull", "iif", "instr", "json", "json_array", "json_each", "json_extract",
            "json_group_array", "json_object", "julianday", "lag", "last_insert_rowid", "lead", "length", "like",
            "lower", "ltrim", "max", "min", "nullif", "printf", "quote", "random", "randomblob", "rank", "replace",
            "round", "row_number", "rtrim", "strftime", "substr", "substring", "sum", "time", "total", "trim",
            "typeof", "unicode", "unixepoch", "upper", "zeroblob", "exists", "cast",
        ],
        Constants: AnsiConstants,
        Comments: [LineComment("--"), BlockComment()],
        Strings: [Quoted("'", '\'', StringScope)],
        QuotedIdentifiers: [Quoted("\"", '"', IdentifierScope), Quoted(@"\[", ']', IdentifierScope), Quoted("`", '`', IdentifierScope)],
        Variables: [Match(@"[?](?:\d+)?|[:@$][A-Za-z_]\w*", "variable.parameter.sql")]);
}

/// <summary>The word lists and lexical rules that make up one dialect's grammar.</summary>
public sealed record SqlDialect(
    string Name,
    string Scope,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> Control,
    IReadOnlyList<string> Types,
    IReadOnlyList<string> Functions,
    IReadOnlyList<string> Constants,
    IReadOnlyList<object> Comments,
    IReadOnlyList<object> Strings,
    IReadOnlyList<object> QuotedIdentifiers,
    IReadOnlyList<object> Variables);
