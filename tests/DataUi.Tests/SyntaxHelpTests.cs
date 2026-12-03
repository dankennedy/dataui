using AwesomeAssertions;
using DataUi.Core.Connections;
using DataUi.Core.Help;

namespace DataUi.Tests;

public sealed class SyntaxHelpTests
{
    private static readonly HelpContext NoServer = new();

    [Theory]
    [InlineData("RAISERROR('x', 16, 1)", 2, "RAISERROR", "t-sql/language-elements/raiserror-transact-sql")]
    [InlineData("WAITFOR DELAY '00:00:05'", 3, "WAITFOR", "t-sql/language-elements/waitfor-transact-sql")]
    [InlineData("create table t (id int)", 9, "CREATE TABLE", "t-sql/statements/create-table-transact-sql")]
    [InlineData("SET IDENTITY_INSERT dbo.t ON", 1, "SET IDENTITY INSERT", "t-sql/statements/set-identity-insert-transact-sql")]
    [InlineData("SELECT @@ROWCOUNT", 10, "ROWCOUNT", "t-sql/functions/rowcount-transact-sql")]
    [InlineData("DECLARE @d varchar(10)", 16, "VARCHAR", "t-sql/data-types/char-and-varchar-transact-sql")]
    public void Transact_SQL_words_and_phrases_find_their_Learn_page(string text, int caret, string title, string path)
    {
        var topic = SyntaxHelp.For(DatabasePlatformKind.SqlServer).Find(text, caret, NoServer)!;

        topic.Title.Should().Be(title);
        topic.Url.Should().Be(new Uri("https://learn.microsoft.com/sql/" + path));
        topic.IsSearch.Should().BeFalse();
    }

    [Fact]
    public void A_partly_typed_word_finds_the_command_it_begins()
    {
        var help = SyntaxHelp.For(DatabasePlatformKind.SqlServer);

        help.Find("WAIT", 4, NoServer)!.Title.Should().Be("WAITFOR");
        help.Find("RAISERR", 7, NoServer)!.Title.Should().Be("RAISERROR");
    }

    [Fact]
    public void Azure_SQL_shows_the_Azure_view_of_the_page()
    {
        SyntaxHelp.For(DatabasePlatformKind.SqlServer).Find("RAISERROR", 0, new HelpContext(IsAzureSql: true))!.Url.Query
            .Should().Be("?view=azuresqldb-current");
    }

    [Fact]
    public void PostgreSQL_and_MySQL_use_the_manual_for_the_server_version()
    {
        SyntaxHelp.For(DatabasePlatformKind.PostgreSql).Find("CREATE TABLE t ()", 0, new HelpContext("16.4"))!.Url
            .Should().Be(new Uri("https://www.postgresql.org/docs/16/sql-createtable.html"));
        SyntaxHelp.For(DatabasePlatformKind.PostgreSql).Find("select upper(name)", 8, NoServer)!.Url.AbsolutePath
            .Should().Be("/docs/current/functions-string.html");
        SyntaxHelp.For(DatabasePlatformKind.MySql).Find("SELECT DATE_FORMAT(now(), '%Y')", 9, new HelpContext("8.0.36"))!.Url
            .Should().Be(new Uri("https://dev.mysql.com/doc/refman/8.0/en/date-and-time-functions.html#function_date-format"));
        SyntaxHelp.For(DatabasePlatformKind.Sqlite).Find("PRAGMA table_info(t)", 2, NoServer)!.Url
            .Should().Be(new Uri("https://sqlite.org/pragma.html"));
    }

    [Fact]
    public void A_dialect_word_with_no_page_searches_the_vendor_site_and_other_names_find_nothing()
    {
        var help = SyntaxHelp.For(DatabasePlatformKind.PostgreSql);

        var search = help.Find("select xyzzy", 9, NoServer, word => word == "xyzzy")!;
        search.IsSearch.Should().BeTrue();
        search.Url.Should().Be(new Uri("https://www.postgresql.org/search/?u=%2Fdocs%2Fcurrent%2F&q=xyzzy"));

        help.Find("select customer_reference from t", 12, NoServer, _ => false).Should().BeNull("a column name is never sent anywhere");
        help.Find("select 1", 7, NoServer).Should().BeNull();
    }

    [Fact]
    public void A_selected_phrase_is_looked_up_as_a_whole()
    {
        var help = SyntaxHelp.For(DatabasePlatformKind.SqlServer);
        bool Known(string word) => word.ToUpperInvariant() is "BEGIN" or "DISTRIBUTED" or "TRANSACTION" or "FOO";

        help.FindSelection("  create   table ", NoServer)!.Title.Should().Be("CREATE TABLE");
        help.FindSelection("SET IDENTITY_INSERT dbo.orders ON", NoServer)!.Title.Should().Be("SET IDENTITY INSERT");
        help.FindSelection("BEGIN DISTRIBUTED TRANSACTION", NoServer)!.Url.AbsolutePath.Should().EndWith("begin-distributed-transaction-transact-sql");
        help.FindSelection("FOO BEGIN", NoServer, Known)!.IsSearch.Should().BeTrue("every selected word is a dialect word");
        help.FindSelection("customer_reference orders", NoServer, Known).Should().BeNull("names are never sent");
    }

    [Fact]
    public void Every_dialect_has_an_index()
    {
        foreach (var platform in Enum.GetValues<DatabasePlatformKind>())
        {
            SyntaxHelp.For(platform).TopicCount.Should().BeGreaterThan(100, platform.ToString());
        }
    }
}
