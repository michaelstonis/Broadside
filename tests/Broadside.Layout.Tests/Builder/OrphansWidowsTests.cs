using Broadside.Fonts;
using Broadside.Layout.Flow;

namespace Broadside.Layout.Tests.Builder;

/// <summary>Orphans and widows: the fewest lines of a paragraph at the bottom and at the top of a page (CSS 2.1 §13.3.2), issue #981.</summary>
public sealed class OrphansWidowsTests
{
    private const string SixLines = "one\ntwo\nthree\nfour\nfive\nsix";

    /// <summary>Lays out <paramref name="lines"/> lines of space (12pt each) and then six lines in <paramref name="style"/>; returns the text of each page.</summary>
    private static string[] Pages(double lines, Style style)
    {
        using PdfDocument document = PdfDocument.Create(BuilderTestSupport.Options(), doc => doc.WithTitle("Lines").WithLanguage("en")
            .Section(s => s.Size(PageSize.Letter).Margins(72).Style(new Style { FontSize = 10, LineHeight = 1.2, SpaceAfter = 0 }).Content(c =>
            {
                c.Paragraph("top").Style(new Style { SpaceBefore = 0, SpaceAfter = Length.Points((lines * 12) - 12) });
                c.Paragraph(SixLines).Style(style with { SpaceBefore = 0 });
            })));
        return [.. document.Pages.Select(page => string.Join(" ", page.ExtractText().PlainText.Split((char[])['\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries)))];
    }

    [Fact]
    public void Without_limits_a_paragraph_breaks_where_the_page_fills()
    {
        // 648pt of body is 54 lines of 12pt: 53 taken, one left.
        Assert.Equal(["top one", "two three four five six"], Pages(53, new Style()));
    }

    [Fact]
    public void Orphans_move_a_paragraph_that_would_leave_too_few_lines_to_the_next_page()
    {
        Assert.Equal(["top", "one two three four five six"], Pages(53, new Style { Orphans = 2 }));
        Assert.Equal(["top one two", "three four five six"], Pages(52, new Style { Orphans = 2 }));
    }

    [Fact]
    public void Widows_carry_lines_to_the_next_page_to_make_up_its_top()
    {
        // Room for five lines: one would be carried alone; widows 3 carries three.
        Assert.Equal(["top one two three four five", "six"], Pages(49, new Style()));
        Assert.Equal(["top one two three", "four five six"], Pages(49, new Style { Widows = 3 }));

        // Both cannot hold (two lines would stay, fewer than four orphans): the whole paragraph moves.
        Assert.Equal(["top", "one two three four five six"], Pages(49, new Style { Widows = 4, Orphans = 4 }));
    }

    [Fact]
    public void Limits_must_be_at_least_one_line()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Style { Orphans = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new Style { Widows = -1 });
        using PdfDocument document = BuilderTestSupport.NewTwin();
        ParagraphStyle style = new ParagraphStyle(BuilderTestSupport.Embed(document, Standard14Font.Helvetica), 10).WithOrphans(3).WithWidows(2);
        Assert.Equal((3, 2), (style.Orphans, style.Widows));
        Assert.Throws<ArgumentOutOfRangeException>(() => style.WithOrphans(0));
        Assert.Equal(new Style { Orphans = 2, Widows = 5 }, new Style { Orphans = 9 }.Merge(new Style { Orphans = 2, Widows = 5 }));
    }
}
