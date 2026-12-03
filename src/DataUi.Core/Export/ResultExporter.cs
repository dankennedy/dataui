using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DataUi.Core.Platforms;

namespace DataUi.Core.Export;

public enum ExportFormat
{
    Csv,
    Tsv,
    JsonLines,
}

/// <param name="IncludeHeaders">Write column names as the first line (CSV and tab-delimited).</param>
/// <param name="QuoteAll">Quote every value rather than only those that need it (CSV and tab-delimited).</param>
public sealed record ExportOptions(ExportFormat Format, bool IncludeHeaders = true, bool QuoteAll = false)
{
    public string Extension => Format switch
    {
        ExportFormat.Tsv => ".tsv",
        ExportFormat.JsonLines => ".jsonl",
        _ => ".csv",
    };
}

/// <summary>
/// Streams a result straight from the reader to a file, so exports have no row limit and use
/// little memory. CSV follows RFC 4180 (CRLF, quotes doubled); tab-delimited uses the same rules
/// with tabs; JSON Lines writes one object per row. Values are written culture-independently:
/// ISO 8601 dates, invariant numbers, binary as 0x hex (base64-free so it reads the same as the grid).
/// </summary>
public static class ResultExporter
{
    // Often enough for a live count, rarely enough to cost nothing per row.
    private const int ProgressEvery = 1_000;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The file for the <paramref name="index"/>th result (from 0): the path itself, then name-2, name-3…</summary>
    public static string PathFor(string path, int index)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (index == 0)
        {
            return path;
        }

        var extension = Path.GetExtension(path);
        return Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, $"{Path.GetFileNameWithoutExtension(path)}-{index + 1}{extension}");
    }

    /// <summary>Writes the reader's current result to <paramref name="path"/>; returns the rows written.</summary>
    public static async Task<long> WriteAsync(
        DbDataReader reader, string path, ExportOptions options, IDatabasePlatform platform, bool synchronous,
        Action<long>? onProgress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(platform);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var values = new object?[names.Length];
        long rows = 0;

        if (options.Format == ExportFormat.JsonLines)
        {
            var keys = UniqueNames(names);
            await using var json = new Utf8JsonWriter(file, new JsonWriterOptions { SkipValidation = true, Indented = false });
            while (synchronous ? reader.Read() : await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Read(reader, platform, values);
                json.WriteStartObject();
                for (var column = 0; column < values.Length; column++)
                {
                    json.WritePropertyName(keys[column]);
                    WriteJson(json, values[column]);
                }

                json.WriteEndObject();

                // Each line is its own JSON document; resetting stops the writer separating them with commas.
                json.Flush();
                json.Reset();
                file.WriteByte((byte)'\n');
                Progress(++rows, onProgress);
            }

            return rows;
        }

        var delimiter = options.Format == ExportFormat.Tsv ? '\t' : ',';
        await using var writer = new StreamWriter(file, Utf8, 1 << 16) { NewLine = "\r\n" };
        var line = new StringBuilder();
        if (options.IncludeHeaders)
        {
            WriteLine(line, names, delimiter, options.QuoteAll);
            await writer.WriteAsync(line, cancellationToken).ConfigureAwait(false);
        }

        var texts = new string[names.Length];
        while (synchronous ? reader.Read() : await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            Read(reader, platform, values);
            for (var column = 0; column < values.Length; column++)
            {
                texts[column] = Text(values[column]);
            }

            WriteLine(line, texts, delimiter, options.QuoteAll);
            await writer.WriteAsync(line, cancellationToken).ConfigureAwait(false);
            Progress(++rows, onProgress);
        }

        return rows;
    }

    /// <summary>A value as exported text; null is empty.</summary>
    public static string Text(object? value) => value switch
    {
        null or DBNull => string.Empty,
        string text => text,
        bool flag => flag ? "true" : "false",
        DateTime dateTime => dateTime.ToString(dateTime.TimeOfDay == TimeSpan.Zero && dateTime.Kind == DateTimeKind.Unspecified ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset offset => offset.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static void Read(DbDataReader reader, IDatabasePlatform platform, object?[] values)
    {
        for (var column = 0; column < values.Length; column++)
        {
            try
            {
                values[column] = reader.IsDBNull(column) ? null
                    : platform.TryReadValue(reader, column, out var read) ? read
                    : reader.GetValue(column);
            }
            catch (Exception exception) when (exception is InvalidCastException or NotSupportedException or FileNotFoundException or InvalidOperationException or FormatException or OverflowException)
            {
                values[column] = $"<unreadable {reader.GetDataTypeName(column)}>";
            }
        }
    }

    private static void WriteLine(StringBuilder line, string[] fields, char delimiter, bool quoteAll)
    {
        line.Clear();
        for (var index = 0; index < fields.Length; index++)
        {
            if (index > 0)
            {
                line.Append(delimiter);
            }

            var field = fields[index];
            if (quoteAll || field.AsSpan().IndexOfAny(delimiter, '"', '\r') >= 0 || field.Contains('\n', StringComparison.Ordinal))
            {
                line.Append('"').Append(field.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
            }
            else
            {
                line.Append(field);
            }
        }

        line.Append("\r\n");
    }

    private static void WriteJson(Utf8JsonWriter json, object? value)
    {
        switch (value)
        {
            case null or DBNull:
                json.WriteNullValue();
                break;
            case bool flag:
                json.WriteBooleanValue(flag);
                break;
            case byte or sbyte or short or ushort or int or uint or long:
                json.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong unsigned:
                json.WriteNumberValue(unsigned);
                break;
            case decimal number:
                json.WriteNumberValue(number);
                break;
            case double number when double.IsFinite(number):
                json.WriteNumberValue(number);
                break;
            case float number when float.IsFinite(number):
                json.WriteNumberValue(number);
                break;
            case double or float:
                json.WriteNullValue();
                break;
            default:
                json.WriteStringValue(Text(value));
                break;
        }
    }

    // JSON keys must be unique: a repeated column name gets _2, _3…
    private static string[] UniqueNames(string[] names)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        return [.. names.Select(name =>
        {
            var key = string.IsNullOrEmpty(name) ? "column" : name;
            var count = seen[key] = seen.GetValueOrDefault(key) + 1;
            return count == 1 ? key : $"{key}_{count}";
        })];
    }

    private static void Progress(long rows, Action<long>? onProgress)
    {
        if (rows % ProgressEvery == 0)
        {
            onProgress?.Invoke(rows);
        }
    }
}
