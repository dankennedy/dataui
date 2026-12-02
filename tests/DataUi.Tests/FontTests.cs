using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AwesomeAssertions;

namespace DataUi.Tests;

public sealed class FontTests
{
    [AvaloniaFact]
    public void Code_font_resolves_to_the_bundled_fira_code()
    {
        Application.Current!.TryGetResource("CodeFontFamily", null, out var resource).Should().BeTrue();
        var family = resource.Should().BeOfType<FontFamily>().Subject;

        FontManager.Current.TryGetGlyphTypeface(new Typeface(family), out var glyphTypeface).Should().BeTrue();

        glyphTypeface!.FamilyName.Should().Be("Fira Code");
    }
}
