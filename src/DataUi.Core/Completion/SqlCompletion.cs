using System.Text.RegularExpressions;
using DataUi.Core.Connections;
using DataUi.Core.Schema;

namespace DataUi.Core.Completion;

public enum CompletionItemKind
{
    Schema,
    Table,
    View,
    TableFunction,
    Column,
}

/// <param name="Name">The name as stored; the editor quotes it if the dialect needs that.</param>
/// <param name="Detail">A column's data type; null otherwise.</param>
public sealed record CompletionItem(string Name, CompletionItemKind Kind, string? Detail = null);

/// <param name="ReplaceStart">Where the word being completed starts; the chosen item replaces the text from there to the caret.</param>
public sealed record CompletionResult(int ReplaceStart, IReadOnlyList<CompletionItem> Items);

/// <summary>
/// Schema-aware completion from the cached schema, deliberately simple: after FROM, JOIN, UPDATE or
/// INTO it offers schemas (or, without schemas, tables); after <c>schema.</c> that schema's tables,
/// views and table functions; after <c>table.</c> or <c>alias.</c> the columns, resolving aliases
/// from the statement's FROM and JOIN clauses. It reads text only, so it may be wrong inside
/// strings or comments; the editor shows nothing when nothing resolves.
/// </summary>
public static partial class SqlCompletion
{
    private const int StatementWindow = 20_000;

    private static readonly HashSet<string> ObjectKeywords = new(StringComparer.OrdinalIgnoreCase) { "FROM", "JOIN", "UPDATE", "INTO" };

    // Words that can follow a table reference, so they are never taken for its alias.
    private static readonly HashSet<string> NotAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "APPLY", "ON", "USING", "GROUP", "ORDER",
        "HAVING", "LIMIT", "OFFSET", "UNION", "EXCEPT", "INTERSECT", "SET", "VALUES", "SELECT", "WITH", "AS", "WINDOW",
        "FOR", "OPTION", "NATURAL", "LATERAL", "RETURNING", "OUTPUT", "GO", "WHEN", "THEN", "PIVOT", "UNPIVOT", "FETCH",
    };

    public static CompletionResult? Complete(string text, int caret, DatabaseSchema schema, bool hasSchemas)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(schema);
        caret = Math.Clamp(caret, 0, text.Length);
        var wordStart = caret;
        while (wordStart > 0 && IsIdentifierChar(text[wordStart - 1]))
        {
            wordStart--;
        }

        if (wordStart > 0 && text[wordStart - 1] == '.')
        {
            var qualifier = QualifierBefore(text, wordStart - 1);
            return qualifier.Count == 0 ? null : AfterDot(text, caret, wordStart, qualifier, schema, hasSchemas);
        }

        if (!ObjectKeywords.Contains(PreviousWord(text, wordStart) ?? string.Empty))
        {
            return null;
        }

        List<CompletionItem> items = hasSchemas
            ? [.. Selectable(schema).Select(item => item.Schema).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => new CompletionItem(name, CompletionItemKind.Schema))]
            : ObjectItems(Selectable(schema));
        return items.Count == 0 ? null : new CompletionResult(wordStart, items);
    }

    private static CompletionResult? AfterDot(
        string text, int caret, int wordStart, List<string> qualifier, DatabaseSchema schema, bool hasSchemas)
    {
        // table. or alias. (or schema.table.) gives columns.
        var target = qualifier.Count == 1 ? ResolveAlias(text, caret, qualifier[0], schema) : null;
        target ??= Find(schema, qualifier.Count == 2 ? qualifier[0] : null, qualifier[^1]);
        if (target is { Columns.Count: > 0 })
        {
            return new CompletionResult(wordStart, [.. target.Columns.OrderBy(column => column.Ordinal)
                .Select(column => new CompletionItem(column.Name, CompletionItemKind.Column, column.DataType))]);
        }

        // schema. gives that schema's tables, views and table functions.
        if (hasSchemas && qualifier.Count == 1)
        {
            var inSchema = Selectable(schema).Where(item => string.Equals(item.Schema, qualifier[0], StringComparison.OrdinalIgnoreCase)).ToList();
            if (inSchema.Count > 0)
            {
                return new CompletionResult(wordStart, ObjectItems(inSchema));
            }
        }

        return null;
    }

    /// <summary>The name as it must be written in the dialect: quoted only when it needs to be.</summary>
    public static string Quote(string name, DatabasePlatformKind platform)
    {
        ArgumentNullException.ThrowIfNull(name);

        // PostgreSQL folds unquoted names to lower case, so a name with capitals needs quotes there.
        var plain = PlainName().IsMatch(name) && (platform != DatabasePlatformKind.PostgreSql || !name.Any(char.IsUpper));
        return plain ? name : platform switch
        {
            DatabasePlatformKind.SqlServer => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]",
            DatabasePlatformKind.MySql => $"`{name.Replace("`", "``", StringComparison.Ordinal)}`",
            _ => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"",
        };
    }

    private static SchemaObject? ResolveAlias(string text, int caret, string alias, DatabaseSchema schema)
    {
        var statement = Statement(text, caret);
        foreach (Match match in TableReference().Matches(statement))
        {
            var name = Unquote(match.Groups["name"].Value);
            var schemaName = match.Groups["schema"].Success ? Unquote(match.Groups["schema"].Value) : null;
            var aliasName = match.Groups["alias"].Success ? Unquote(match.Groups["alias"].Value) : null;
            if (aliasName is not null && NotAliases.Contains(aliasName))
            {
                aliasName = null;
            }

            if (string.Equals(aliasName, alias, StringComparison.OrdinalIgnoreCase)
                || (aliasName is null && string.Equals(name, alias, StringComparison.OrdinalIgnoreCase)))
            {
                return Find(schema, schemaName, name);
            }
        }

        return null;
    }

    // The statement around the caret: from the last ';' or GO line before it to the next after it.
    private static string Statement(string text, int caret)
    {
        var from = Math.Max(0, caret - StatementWindow);
        var to = Math.Min(text.Length, caret + StatementWindow);
        var before = text[from..caret];
        var after = text[caret..to];
        var start = Math.Max(before.LastIndexOf(';'), LastGo(before));
        var end = after.IndexOf(';', StringComparison.Ordinal);
        var go = GoLine().Match(after);
        if (go.Success && (end < 0 || go.Index < end))
        {
            end = go.Index;
        }

        return before[(start + 1)..] + (end < 0 ? after : after[..end]);
    }

    private static int LastGo(string text)
    {
        var matches = GoLine().Matches(text);
        return matches.Count == 0 ? -1 : matches[^1].Index + matches[^1].Length - 1;
    }

    private static SchemaObject? Find(DatabaseSchema schema, string? schemaName, string name)
    {
        var candidates = Selectable(schema).Where(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return schemaName is null
            ? candidates.FirstOrDefault()
            : candidates.FirstOrDefault(item => string.Equals(item.Schema, schemaName, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<SchemaObject> Selectable(DatabaseSchema schema) =>
        schema.Objects.Where(item => item.Kind is SchemaObjectKind.Table or SchemaObjectKind.View or SchemaObjectKind.TableFunction);

    private static List<CompletionItem> ObjectItems(IEnumerable<SchemaObject> objects) =>
        [.. objects.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Select(item => new CompletionItem(item.Name, item.Kind switch
        {
            SchemaObjectKind.View => CompletionItemKind.View,
            SchemaObjectKind.TableFunction => CompletionItemKind.TableFunction,
            _ => CompletionItemKind.Table,
        }))];

    // The dotted name before a '.', unquoted: "dbo.orders." gives [dbo, orders].
    private static List<string> QualifierBefore(string text, int dot)
    {
        var parts = new List<string>();
        var end = dot;
        while (end > 0 && parts.Count < 2)
        {
            var start = end;
            var close = text[end - 1];
            if (close is ']' or '"' or '`')
            {
                var open = close == ']' ? '[' : close;
                start = text.LastIndexOf(open, end - 2 < 0 ? 0 : end - 2);
                if (start < 0)
                {
                    break;
                }
            }
            else
            {
                while (start > 0 && IsIdentifierChar(text[start - 1]))
                {
                    start--;
                }
            }

            if (start == end || char.IsDigit(text[start]))
            {
                break;
            }

            parts.Insert(0, Unquote(text[start..end]));
            if (start == 0 || text[start - 1] != '.')
            {
                break;
            }

            end = start - 1;
        }

        return parts;
    }

    private static string? PreviousWord(string text, int index)
    {
        var end = index;
        while (end > 0 && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        if (end == index && index > 0)
        {
            return null; // The word being typed must be separated from the keyword.
        }

        var start = end;
        while (start > 0 && IsIdentifierChar(text[start - 1]))
        {
            start--;
        }

        return start == end ? null : text[start..end];
    }

    private static bool IsIdentifierChar(char character) => char.IsLetterOrDigit(character) || character is '_' or '$' or '#' or '@';

    private static string Unquote(string name) =>
        name.Length >= 2 && name[0] is '[' or '"' or '`' ? name[1..^1] : name;

    private const string Identifier = @"(?:\[[^\]]+\]|""[^""]+""|`[^`]+`|[A-Za-z_#][\w$#@]*)";

    // A comma also starts a reference, for FROM a x, b y; in a select list it only adds a name that
    // resolves to itself.
    [GeneratedRegex(@"(?:\b(?:FROM|JOIN|UPDATE|INTO)\s+|,\s*)(?:(?<schema>" + Identifier + @")\s*\.\s*)?(?<name>" + Identifier + @")(?:\s*\([^()]*\))?(?:\s+(?:AS\s+)?(?<alias>" + Identifier + "))?", RegexOptions.IgnoreCase)]
    private static partial Regex TableReference();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex PlainName();

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex GoLine();
}
