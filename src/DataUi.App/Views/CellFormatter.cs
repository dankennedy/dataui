using System.Globalization;
using System.Text;

namespace DataUi.App.Views;

/// <summary>How result values appear in the grid and when copied.</summary>
internal static class CellFormatter
{
    public const string NullText = "<null>";

    private const int MaxDisplayLength = 1_000;
    private const int MaxBinaryBytes = 32;

    /// <summary>Single-line display text, truncated for very long values.</summary>
    public static string ForDisplay(object? value)
    {
        if (value is null)
        {
            return NullText;
        }

        var text = Format(value);
        if (text.Length > MaxDisplayLength)
        {
            text = string.Concat(text.AsSpan(0, MaxDisplayLength), "…");
        }

        // Keep one value on one line; line breaks show as a marker, as in most SQL clients.
        return text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal) || text.Contains('\t', StringComparison.Ordinal)
            ? text.Replace("\r\n", "↵", StringComparison.Ordinal).Replace('\n', '↵').Replace('\r', '↵').Replace('\t', ' ')
            : text;
    }

    /// <summary>Full text for the clipboard: no truncation, nulls empty.</summary>
    public static string ForCopy(object? value) => value is null ? string.Empty : Format(value, MaxBinaryBytes * 1_024);

    /// <summary>Appends one field of tab-separated text, quoting it when it holds a tab, line break or quote.</summary>
    public static void AppendTsvField(StringBuilder builder, string text)
    {
        if (text.AsSpan().IndexOfAny('\t', '\n', '\r') < 0 && !text.Contains('"', StringComparison.Ordinal))
        {
            builder.Append(text);
            return;
        }

        builder.Append('"').Append(text.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
    }

    private static string Format(object value, int maxBinaryBytes = MaxBinaryBytes) => value switch
    {
        string text => text,
        byte[] bytes => FormatBinary(bytes, maxBinaryBytes),
        bool flag => flag ? "true" : "false",
        DateTime dateTime => dateTime.ToString(dateTime.TimeOfDay == TimeSpan.Zero && dateTime.Kind == DateTimeKind.Unspecified ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string FormatBinary(byte[] bytes, int maxBytes)
    {
        var hex = Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, maxBytes));
        return bytes.Length > maxBytes
            ? string.Create(CultureInfo.InvariantCulture, $"0x{hex}… ({bytes.Length:N0} bytes)")
            : $"0x{hex}";
    }
}
