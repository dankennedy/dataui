using AvaloniaEdit.Document;
using AwesomeAssertions;
using DataUi.App.Views;

namespace DataUi.Tests;

public sealed class LineCommentsTests
{
    [Fact]
    public void Comments_every_selected_line_at_the_least_indented_column_and_skips_blank_lines()
    {
        var document = new TextDocument("select *\n  from orders\n\n  where id = 1\norder by id");

        Toggle(document, "select", "where id");

        document.Text.Should().Be("-- select *\n--   from orders\n\n--   where id = 1\norder by id");
    }

    [Fact]
    public void Uncomments_when_every_line_is_commented_and_a_second_toggle_restores_the_text()
    {
        const string original = "  select *\n    from orders";
        var document = new TextDocument(original);

        Toggle(document, "select", "orders");
        document.Text.Should().Be("  -- select *\n  --   from orders");
        Toggle(document, "select", "orders");

        document.Text.Should().Be(original);
    }

    [Fact]
    public void A_mix_of_commented_and_plain_lines_is_commented_and_a_comment_without_a_space_uncomments()
    {
        var mixed = new TextDocument("--select 1\nselect 2");
        Toggle(mixed, "select 1", "select 2");
        mixed.Text.Should().Be("-- --select 1\n-- select 2");

        var tight = new TextDocument("--select 1");
        LineComments.Toggle(tight, 0, 0);
        tight.Text.Should().Be("select 1");
    }

    [Fact]
    public void Without_a_selection_the_caret_line_is_toggled_and_a_selection_ending_at_a_line_start_excludes_that_line()
    {
        var caret = new TextDocument("select 1\nselect 2");
        LineComments.Toggle(caret, "select 1\nsel".Length, 0);
        caret.Text.Should().Be("select 1\n-- select 2");

        var wholeLines = new TextDocument("select 1\nselect 2\nselect 3");
        LineComments.Toggle(wholeLines, 0, "select 1\n".Length);
        wholeLines.Text.Should().Be("-- select 1\nselect 2\nselect 3");
    }

    private static void Toggle(TextDocument document, string from, string to)
    {
        var start = document.Text.IndexOf(from, StringComparison.Ordinal);
        var end = document.Text.IndexOf(to, StringComparison.Ordinal) + to.Length;
        LineComments.Toggle(document, start, end - start);
    }
}
