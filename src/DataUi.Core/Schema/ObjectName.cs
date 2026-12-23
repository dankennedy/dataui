using System.Text.RegularExpressions;

namespace DataUi.Core.Schema;

/// <summary>
/// A possibly qualified and quoted object name as written in SQL, such as <c>dbo.Orders</c>,
/// <c>[my db]..[Order Lines]</c> or <c>`shop`.`orders`</c>. <see cref="Qualifiers"/> holds the parts
/// before the name, outermost first; a part left out between two dots is null.
/// </summary>
public sealed partial record ObjectName(IReadOnlyList<string?> Qualifiers, string Name)
{
    /// <summary>The name <paramref name="text"/> starts with, or null when it does not start with one.</summary>
    public static ObjectName? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.TrimStart();
        return Chain().Match(trimmed) is { Success: true, Index: 0 } match ? FromChain(match.Value) : null;
    }

    /// <summary>The name around or touching <paramref name="caret"/> in one line of SQL.</summary>
    public static ObjectName? At(string line, int caret)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Chain().Matches(line).FirstOrDefault(match => match.Index <= caret && caret <= match.Index + match.Length) is { } match
            ? FromChain(match.Value)
            : null;
    }

    /// <summary>
    /// The object this name refers to; case-insensitive, preferring an exact match and then the
    /// usual default schema when the name gives none.
    /// </summary>
    public SchemaObject? FindIn(DatabaseSchema schema, bool platformHasSchemas)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var owner = platformHasSchemas && Qualifiers.Count > 0 ? Qualifiers[^1] : null;
        return schema.Objects
            .Where(item => string.Equals(item.Name, Name, StringComparison.OrdinalIgnoreCase)
                && (owner is null || string.Equals(item.Schema, owner, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(item => item.Name == Name && (owner is null || item.Schema == owner))
            .ThenByDescending(item => item.Schema is "dbo" or "public")
            .ThenBy(item => item.Schema, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Kind)
            .FirstOrDefault();
    }

    /// <summary>The database the name gives, if any.</summary>
    public string? Database(bool platformHasSchemas)
    {
        var fromEnd = platformHasSchemas ? 2 : 1;
        return Qualifiers.Count >= fromEnd ? Qualifiers[^fromEnd] : null;
    }

    public override string ToString() => string.Join('.', Qualifiers.Append(Name));

    private static ObjectName FromChain(string chain)
    {
        var parts = new List<string?>();
        foreach (Match token in Token().Matches(chain))
        {
            if (token.Value[0] != '.')
            {
                parts.Add(Unquote(token.Value));
            }
            else if (token.Value.Length > 1)
            {
                parts.Add(null);
            }
        }

        return new ObjectName(parts[..^1], parts[^1]!);
    }

    private static string Unquote(string part) => part[0] switch
    {
        '[' => part[1..^1].Replace("]]", "]", StringComparison.Ordinal),
        '"' => part[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal),
        '`' => part[1..^1].Replace("``", "`", StringComparison.Ordinal),
        _ => part,
    };

    private const string Part = """(?:\[(?:[^\]]|\]\])+\]|"(?:[^"]|"")+"|`(?:[^`]|``)+`|[\w$#@]+)""";

    [GeneratedRegex(Part + @"(?:\s*\.\.?\s*" + Part + ")*")]
    private static partial Regex Chain();

    [GeneratedRegex(Part + @"|\.\.?")]
    private static partial Regex Token();
}
