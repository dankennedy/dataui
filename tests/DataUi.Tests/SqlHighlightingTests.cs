using AwesomeAssertions;
using DataUi.App.Views.Highlighting;
using DataUi.Core.Connections;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace DataUi.Tests;

public sealed class SqlHighlightingTests
{
    [Fact]
    public void Transact_SQL_highlights_its_own_quoting_variables_types_and_functions()
    {
        const string line = "SELECT TOP (5) [select], N'it''s', @id, @@ROWCOUNT, LEFT(name, 2) FROM dbo.t LEFT JOIN x -- note";

        Scope(DatabasePlatformKind.SqlServer, line, "TOP").Should().Be("keyword.other.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "select]").Should().Be("meta.identifier.quoted.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "N'it").Should().Be("string.quoted.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "''").Should().Be("constant.character.escape.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "@id").Should().Be("variable.other.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "@@ROWCOUNT").Should().Be("variable.other.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "LEFT(").Should().Be("support.function.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "LEFT JOIN").Should().Be("keyword.other.sql");
        Scope(DatabasePlatformKind.SqlServer, line, "-- note").Should().Be("comment.line.sql");
        Scope(DatabasePlatformKind.SqlServer, "DECLARE @d datetime2 = NULL", "datetime2").Should().Be("support.type.sql");
        Scope(DatabasePlatformKind.SqlServer, "DECLARE @d datetime2 = NULL", "NULL").Should().Be("constant.language.sql");
    }

    [Fact]
    public void PostgreSQL_highlights_dollar_quoted_bodies_as_code_and_its_own_words()
    {
        const string line = "CREATE FUNCTION f() RETURNS jsonb AS $body$ BEGIN RAISE NOTICE 'x'; END $body$ LANGUAGE plpgsql";

        Scope(DatabasePlatformKind.PostgreSql, line, "jsonb").Should().Be("support.type.sql");
        Scope(DatabasePlatformKind.PostgreSql, line, "$body$ BEGIN").Should().Be("punctuation.definition.string.sql");
        Scope(DatabasePlatformKind.PostgreSql, line, "RAISE").Should().Be("keyword.control.sql");
        Scope(DatabasePlatformKind.PostgreSql, line, "'x'").Should().Be("string.quoted.sql");
        Scope(DatabasePlatformKind.PostgreSql, "SELECT * FROM t WHERE a ILIKE $1 RETURNING id", "ILIKE").Should().Be("keyword.other.sql");
        Scope(DatabasePlatformKind.PostgreSql, "SELECT * FROM t WHERE a ILIKE $1 RETURNING id", "$1").Should().Be("variable.parameter.sql");
        Scope(DatabasePlatformKind.PostgreSql, @"SELECT E'a\'b', ""Order""", @"\'").Should().Be("constant.character.escape.sql");
        Scope(DatabasePlatformKind.PostgreSql, @"SELECT E'a\'b', ""Order""", "Order").Should().Be("meta.identifier.quoted.sql");
    }

    [Fact]
    public void MySQL_treats_backticks_as_names_double_quotes_as_strings_and_hash_as_a_comment()
    {
        const string line = "SELECT `order`, \"text\", @rows FROM t LIMIT 5 # done";

        Scope(DatabasePlatformKind.MySql, line, "order`").Should().Be("meta.identifier.quoted.sql");
        Scope(DatabasePlatformKind.MySql, line, "\"text\"").Should().Be("string.quoted.sql");
        Scope(DatabasePlatformKind.MySql, line, "@rows").Should().Be("variable.other.sql");
        Scope(DatabasePlatformKind.MySql, line, "LIMIT").Should().Be("keyword.other.sql");
        Scope(DatabasePlatformKind.MySql, line, "# done").Should().Be("comment.line.sql");
    }

    [Fact]
    public void SQLite_highlights_its_own_keywords_and_parameters()
    {
        const string line = "PRAGMA table_info(t); SELECT * FROM t WHERE id = :id AND name GLOB ?";

        Scope(DatabasePlatformKind.Sqlite, line, "PRAGMA").Should().Be("keyword.other.sql");
        Scope(DatabasePlatformKind.Sqlite, line, ":id").Should().Be("variable.parameter.sql");
        Scope(DatabasePlatformKind.Sqlite, line, "GLOB").Should().Be("keyword.other.sql");
        Scope(DatabasePlatformKind.Sqlite, line, "?").Should().Be("variable.parameter.sql");
    }

    [Fact]
    public void A_word_is_only_a_keyword_in_the_dialects_that_have_it()
    {
        Scope(DatabasePlatformKind.SqlServer, "SELECT a FROM t LIMIT 1", "LIMIT").Should().Be("source.sql.tsql");
        Scope(DatabasePlatformKind.PostgreSql, "SELECT TOP 1 a FROM t", "TOP").Should().Be("source.sql.postgresql");
    }

    // The innermost scope of the token at the start of the first occurrence of <paramref name="text"/>.
    private static string Scope(DatabasePlatformKind platform, string line, string text)
    {
        var grammar = new Registry(new SqlRegistryOptions(ThemeName.DarkPlus)).LoadGrammar(SqlGrammars.ScopeFor(platform));
        var index = line.IndexOf(text, StringComparison.Ordinal);
        index.Should().BeGreaterThanOrEqualTo(0);
        var token = grammar.TokenizeLine(line).Tokens.Last(token => token.StartIndex <= index);
        return token.Scopes[^1];
    }
}
