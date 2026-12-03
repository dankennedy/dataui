using Avalonia;
using Avalonia.Media;

namespace DataUi.App.Views;

/// <summary>
/// Draws single-line cell text with a monospace font as a pre-mapped glyph run, skipping text
/// shaping: every character maps straight to one glyph of the same advance. Shaping each visible
/// cell (FormattedText) allocated about 1.7 MB per page of the grid and caused full garbage
/// collections while scrolling (decision 0016). Text with characters the font lacks returns false
/// so the caller can fall back to shaped text, which handles font fallback.
/// </summary>
internal sealed class MonospaceTextRenderer
{
    private const char Ellipsis = '…';

    private readonly GlyphTypeface glyphTypeface;
    private readonly double fontSize;
    private readonly double baselineFromTop;
    private readonly double lineHeight;

    // Glyph per UTF-16 code unit: 0 not looked up yet, 1 + glyph index once known, -1 missing.
    private readonly int[] glyphs = new int[char.MaxValue + 1];

    private MonospaceTextRenderer(GlyphTypeface glyphTypeface, double fontSize, double advance)
    {
        this.glyphTypeface = glyphTypeface;
        this.fontSize = fontSize;
        Advance = advance;
        var scale = fontSize / glyphTypeface.Metrics.DesignEmHeight;
        baselineFromTop = -glyphTypeface.Metrics.Ascent * scale;
        lineHeight = (glyphTypeface.Metrics.Descent - glyphTypeface.Metrics.Ascent) * scale;
    }

    /// <summary>Width of every character.</summary>
    public double Advance { get; }

    /// <summary>Returns a renderer when <paramref name="typeface"/> is fixed-pitch, otherwise null.</summary>
    public static MonospaceTextRenderer? TryCreate(Typeface typeface, double fontSize)
    {
        var glyphTypeface = typeface.GlyphTypeface;
        if (!glyphTypeface.Metrics.IsFixedPitch
            || !glyphTypeface.CharacterToGlyphMap.TryGetGlyph('0', out var zero)
            || !glyphTypeface.TryGetHorizontalGlyphAdvance(zero, out var advance))
        {
            return null;
        }

        return new MonospaceTextRenderer(glyphTypeface, fontSize, advance * fontSize / glyphTypeface.Metrics.DesignEmHeight);
    }

    /// <summary>Lays out <paramref name="text"/> in a cell, trimmed with an ellipsis to <paramref name="width"/>.</summary>
    /// <returns>False when the text has a character the font cannot draw.</returns>
    public bool TryCreate(string text, Rect cell, double padding, bool alignRight, out GlyphRun? run)
    {
        run = null;
        var available = cell.Width - (2 * padding);
        var capacity = (int)Math.Floor(available / Advance);
        if (capacity <= 0 || text.Length == 0)
        {
            return true;
        }

        var trimmed = text.Length > capacity;
        var count = trimmed ? capacity : text.Length;
        var indices = new ushort[count];
        var visible = trimmed ? capacity - 1 : count;
        for (var index = 0; index < visible; index++)
        {
            if (!TryGetGlyph(text[index], out indices[index]))
            {
                return false;
            }
        }

        if (trimmed && !TryGetGlyph(Ellipsis, out indices[count - 1]))
        {
            return false;
        }

        var x = alignRight ? cell.Right - padding - (count * Advance) : cell.Left + padding;
        var baseline = cell.Top + ((cell.Height - lineHeight) / 2) + baselineFromTop;
        var characters = trimmed ? string.Concat(text.AsSpan(0, visible), Ellipsis.ToString()) : text;
        run = new GlyphRun(glyphTypeface, fontSize, characters.AsMemory(), indices, new Point(x, baseline));
        return true;
    }

    private bool TryGetGlyph(char character, out ushort glyph)
    {
        var known = glyphs[character];
        if (known == 0)
        {
            known = char.IsSurrogate(character) || !glyphTypeface.CharacterToGlyphMap.TryGetGlyph(character, out var found) || found == 0
                ? -1
                : found + 1;
            glyphs[character] = known;
        }

        glyph = known > 0 ? (ushort)(known - 1) : (ushort)0;
        return known > 0;
    }
}
