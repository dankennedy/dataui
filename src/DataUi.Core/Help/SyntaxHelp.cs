using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DataUi.Core.Connections;

namespace DataUi.Core.Help;

/// <summary>A documentation page for the SQL at the caret.</summary>
/// <param name="Title">The keyword or phrase the page documents, or the word searched for.</param>
/// <param name="IsSearch">True when no page is indexed for the word and <paramref name="Url"/> is the vendor's site search.</param>
public sealed record HelpTopic(string Title, Uri Url, bool IsSearch = false);

/// <summary>What the help needs to know about the connection.</summary>
/// <param name="ServerVersion">The server's version as the driver reports it; picks the manual version.</param>
/// <param name="IsAzureSql">Shows Microsoft Learn pages in their Azure SQL Database view.</param>
public sealed record HelpContext(string? ServerVersion = null, bool IsAzureSql = false);

/// <summary>
/// Finds the official documentation page for the keyword, function or statement at the caret. The
/// indexes come from the vendors' own published indexes (tools/help-index); only words in them, or
/// words the caller recognises as the dialect's own, ever become a URL, so object names never leave
/// the machine.
/// </summary>
public sealed partial class SyntaxHelp
{
    private const int MaxPhraseParts = 5;
    private const int MinPrefixLength = 3;
    private const int Window = 300;

    private static readonly Dictionary<DatabasePlatformKind, SyntaxHelp> Loaded = [];
    private static readonly Lock LoadLock = new();

    private readonly DatabasePlatformKind platform;
    private readonly string baseUrl;
    private readonly Dictionary<string, string> topics;
    private readonly string[] singleWordKeys;

    private SyntaxHelp(DatabasePlatformKind platform, string baseUrl, Dictionary<string, string> topics)
    {
        this.platform = platform;
        this.baseUrl = baseUrl;
        this.topics = topics;
        singleWordKeys = [.. topics.Keys.Where(key => !key.Contains(' ', StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    public int TopicCount => topics.Count;

    public static SyntaxHelp For(DatabasePlatformKind platform)
    {
        lock (LoadLock)
        {
            if (!Loaded.TryGetValue(platform, out var help))
            {
                help = Load(platform);
                Loaded[platform] = help;
            }

            return help;
        }
    }

    /// <summary>
    /// The page for the longest indexed phrase that includes the word at <paramref name="caret"/>
    /// ("CREATE TABLE" over "TABLE"); else the shortest indexed word that the word at the caret begins
    /// (WAIT finds WAITFOR, as while typing); else a site search, if <paramref name="isKnownWord"/>
    /// recognises the word. Null when there is no word at the caret or nothing matches.
    /// </summary>
    public HelpTopic? Find(string text, int caret, HelpContext context, Func<string, bool>? isKnownWord = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(context);
        caret = Math.Clamp(caret, 0, text.Length);
        var start = Math.Max(0, caret - Window);
        var parts = Parts(text, start, Math.Min(text.Length, caret + Window));
        var caretToken = parts.FindIndex(part => part.Start <= caret && caret <= part.End);
        if (caretToken < 0)
        {
            return null;
        }

        var token = parts[caretToken].Token;
        if (BestPhrase(parts, token) is { } phrase)
        {
            return new HelpTopic(phrase, PageUrl(topics[phrase], context));
        }

        var word = string.Join(' ', parts.Where(part => part.Token == token).Select(part => part.Text));
        if (word.Length >= MinPrefixLength && !word.Contains(' ', StringComparison.Ordinal) && ShortestStartingWith(word) is { } completed)
        {
            return new HelpTopic(completed, PageUrl(topics[completed], context));
        }

        var original = parts.First(part => part.Token == token).Original;
        return isKnownWord?.Invoke(original) == true && SearchUrl(original, context) is { } search
            ? new HelpTopic(word, search, IsSearch: true)
            : null;
    }

    /// <summary>
    /// The page for a selected phrase: the phrase itself if indexed ("CREATE TABLE"), else the
    /// longest indexed phrase starting at its first word ("SET IDENTITY_INSERT dbo.t ON" finds SET
    /// IDENTITY INSERT), else a site search for the phrase when every word in it is the dialect's
    /// own, so a selection holding names is never sent.
    /// </summary>
    public HelpTopic? FindSelection(string selection, HelpContext context, Func<string, bool>? isKnownWord = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        var phrase = Normalise(selection.Trim());
        if (phrase.Length == 0)
        {
            return null;
        }

        if (topics.TryGetValue(phrase, out var path))
        {
            return new HelpTopic(phrase, PageUrl(path, context));
        }

        var trimmed = selection.TrimStart();
        if (Find(trimmed, 0, context) is { } found)
        {
            return found;
        }

        var words = WordPattern().Matches(trimmed).Select(match => match.Value).ToList();
        var allKnown = words.Count > 0 && isKnownWord is not null && words.All(isKnownWord);
        return allKnown && SearchUrl(string.Join(' ', words), context) is { } search
            ? new HelpTopic(phrase, search, IsSearch: true)
            : null;
    }

    /// <summary>Upper case, with underscores and hyphens as spaces, as the indexes store their keys.</summary>
    public static string Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.TrimStart('@'))
        {
            builder.Append(character is '_' or '-' ? ' ' : char.ToUpperInvariant(character));
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private string? BestPhrase(List<Part> parts, int token)
    {
        var first = parts.FindIndex(part => part.Token == token);
        var last = parts.FindLastIndex(part => part.Token == token);
        for (var length = MaxPhraseParts; length >= 1; length--)
        {
            for (var from = Math.Max(0, last - length + 1); from <= first && from + length <= parts.Count; from++)
            {
                if (!Adjacent(parts, from, length))
                {
                    continue;
                }

                var phrase = string.Join(' ', parts.Skip(from).Take(length).Select(part => part.Text));
                if (topics.ContainsKey(phrase))
                {
                    return phrase;
                }
            }
        }

        return null;
    }

    // A phrase spans whole words separated only by white space (or an underscore within one word).
    private static bool Adjacent(List<Part> parts, int from, int length)
    {
        for (var index = from + 1; index < from + length; index++)
        {
            if (parts[index].Token != parts[index - 1].Token && !parts[index].FollowsWhiteSpace)
            {
                return false;
            }
        }

        return true;
    }

    private string? ShortestStartingWith(string prefix)
    {
        var index = Array.BinarySearch(singleWordKeys, prefix, StringComparer.Ordinal);
        if (index < 0)
        {
            index = ~index;
        }

        string? best = null;
        for (; index < singleWordKeys.Length && singleWordKeys[index].StartsWith(prefix, StringComparison.Ordinal); index++)
        {
            if (best is null || singleWordKeys[index].Length < best.Length)
            {
                best = singleWordKeys[index];
            }
        }

        return best;
    }

    private Uri PageUrl(string path, HelpContext context)
    {
        var url = baseUrl.Replace("{version}", ManualVersion(context.ServerVersion), StringComparison.Ordinal) + path;
        if (platform == DatabasePlatformKind.SqlServer && context.IsAzureSql)
        {
            url += "?view=azuresqldb-current";
        }

        return new Uri(url);
    }

    private Uri? SearchUrl(string word, HelpContext context)
    {
        var query = Uri.EscapeDataString(word);
        return platform switch
        {
            DatabasePlatformKind.SqlServer => new Uri($"https://learn.microsoft.com/search/?terms={query}%20transact-sql"),
            DatabasePlatformKind.PostgreSql => new Uri($"https://www.postgresql.org/search/?u=%2Fdocs%2F{ManualVersion(context.ServerVersion)}%2F&q={query}"),
            DatabasePlatformKind.Sqlite or DatabasePlatformKind.CloudflareD1 => new Uri($"https://www.sqlite.org/search?s=d&q={query}"),
            _ => null,
        };
    }

    // postgresql.org publishes a manual per major version; MySQL per release series.
    private string ManualVersion(string? serverVersion)
    {
        var match = serverVersion is null ? null : VersionPattern().Match(serverVersion);
        var major = match is { Success: true } ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : (int?)null;
        var minor = match is { Success: true } ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : (int?)null;
        return platform switch
        {
            DatabasePlatformKind.PostgreSql => major is >= 10 ? major.Value.ToString(CultureInfo.InvariantCulture) : "current",
            DatabasePlatformKind.MySql => (major, minor) switch
            {
                (5, 7) => "5.7",
                (8, 0) => "8.0",
                _ => "8.4",
            },
            _ => string.Empty,
        };
    }

    private static List<Part> Parts(string text, int start, int end)
    {
        var parts = new List<Part>();
        var token = 0;
        foreach (Match match in WordPattern().Matches(text[start..end]))
        {
            var absolute = start + match.Index;
            var followsWhiteSpace = absolute > 0 && char.IsWhiteSpace(text[absolute - 1]);
            var pieces = Normalise(match.Value).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var index = 0; index < pieces.Length; index++)
            {
                parts.Add(new Part(pieces[index], match.Value, token, absolute, absolute + match.Length, index == 0 && followsWhiteSpace));
            }

            token++;
        }

        return parts;
    }

    private static SyntaxHelp Load(DatabasePlatformKind platform)
    {
        var name = platform switch
        {
            DatabasePlatformKind.SqlServer => "sqlserver",
            DatabasePlatformKind.PostgreSql => "postgresql",
            DatabasePlatformKind.MySql => "mysql",
            DatabasePlatformKind.Sqlite or DatabasePlatformKind.CloudflareD1 => "sqlite",
            _ => throw new ArgumentOutOfRangeException(nameof(platform), platform, "Unknown platform."),
        };
        using var stream = typeof(SyntaxHelp).Assembly.GetManifestResourceStream($"DataUi.Core.Help.{name}.json")
            ?? throw new InvalidOperationException($"The {name} help index is not embedded.");
        using var document = JsonDocument.Parse(stream);
        var topics = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var topic in document.RootElement.GetProperty("topics").EnumerateObject())
        {
            topics[topic.Name] = topic.Value.GetString()!;
        }

        return new SyntaxHelp(platform, document.RootElement.GetProperty("base").GetString()!, topics);
    }

    [GeneratedRegex(@"[@#]*[A-Za-z_][A-Za-z0-9_$#]*")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionPattern();

    private sealed record Part(string Text, string Original, int Token, int Start, int End, bool FollowsWhiteSpace);
}
