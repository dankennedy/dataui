using TextMateSharp.Grammars;
using TextMateSharp.Internal.Types;
using TextMateSharp.Registry;
using TextMateSharp.Themes;

namespace DataUi.App.Views.Highlighting;

/// <summary>The bundled TextMate themes, with DataUi's own SQL dialect grammars.</summary>
public sealed class SqlRegistryOptions(ThemeName theme) : IRegistryOptions
{
    private readonly RegistryOptions bundled = new(theme);

    public IRawGrammar GetGrammar(string scopeName) => SqlGrammars.TryLoad(scopeName) ?? bundled.GetGrammar(scopeName);

    public IRawTheme GetTheme(string scopeName) => bundled.GetTheme(scopeName);

    public ICollection<string> GetInjections(string scopeName) => bundled.GetInjections(scopeName);

    public IRawTheme GetDefaultTheme() => bundled.GetDefaultTheme();

    public IRawTheme LoadTheme(ThemeName name) => bundled.LoadTheme(name);
}
