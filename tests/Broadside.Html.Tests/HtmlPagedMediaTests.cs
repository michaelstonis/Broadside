using Broadside.Diagnostics;
using Broadside.Layout.Flow;
using Broadside.Text;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>
/// Orphans and widows (CSS 2.1 §13.3.2), named pages (CSS Paged Media Module Level 3 §8.1) and the <c>:left</c>, <c>:right</c>,
/// <c>:first</c> and <c>:blank</c> page selectors (§4.2) with their page-margin boxes; issue #981.
/// </summary>
public sealed class HtmlPagedMediaTests
{
    private static readonly TextExtractionOptions WithArtifacts = new TextExtractionOptions().WithArtifacts();

    /// <summary>The words of each page, joined by spaces.</summary>
    private static string[] Pages(PdfDocument document, bool artifacts = false) =>
        [.. document.Pages.Select(page => string.Join(" ", (artifacts ? page.ExtractText(WithArtifacts) : page.ExtractText()).PlainText
            .Split((char[])['\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries)))];

    /// <summary>A 160pt-tall page body: a block <paramref name="above"/> points tall, then four 12pt lines styled <paramref name="css"/>.</summary>
    private static PdfDocument Lines(double above, string css) => Convert($$"""
        <style>
          @page { size: 300pt 200pt; margin: 20pt }
          body { margin: 0 }
          p { margin: 0; font: 10pt/12pt Helvetica; {{css}} }
        </style>
        <div style="height: {{above}}pt"></div><p>a<br>b<br>c<br>d</p>
        """);

    [Fact]
    public void Orphans_and_widows_default_to_two_lines()
    {
        // Room for one line: two orphans move the paragraph; room for three: two widows carry two lines.
        using PdfDocument orphan = Lines(145, "");
        Assert.Equal(["", "a b c d"], Pages(orphan));
        using PdfDocument widow = Lines(120, "");
        Assert.Equal(["a b", "c d"], Pages(widow));
    }

    [Fact]
    public void Orphans_and_widows_of_one_line_break_where_the_page_fills()
    {
        using PdfDocument orphan = Lines(145, "orphans: 1");
        Assert.Equal(["a", "b c d"], Pages(orphan));
        using PdfDocument widow = Lines(120, "widows: 1");
        Assert.Equal(["a b c", "d"], Pages(widow));
        using PdfDocument invalid = Lines(120, "widows: 0; widows: 1.5; widows: x");
        Assert.Equal(["a b", "c d"], Pages(invalid));
    }

    [Fact]
    public void Named_pages_start_a_new_page_with_their_size_and_margin_boxes()
    {
        using PdfDocument document = Convert("""
            <style>
              @page wide { size: 600pt 300pt; @top-center { content: "Wide" } }
              .wide { page: wide }
            </style>
            <p>one</p><section class=wide><p>two</p><p>more</p></section><p>three</p>
            """);

        Assert.Equal(3, document.Pages.Count);
        Assert.Equal(595.276, document.Pages[0].MediaBox.Width, 2);
        Assert.Equal((600.0, 300.0), (document.Pages[1].MediaBox.Width, document.Pages[1].MediaBox.Height));
        Assert.Equal(595.276, document.Pages[2].MediaBox.Width, 2);
        Assert.Equal(["one", "two more Wide", "three"], Pages(document, artifacts: true));
    }

    [Fact]
    public void The_first_box_names_the_first_page_and_a_page_deeper_inside_is_reported()
    {
        using PdfDocument document = Convert("""
            <style>@page cover { size: 400pt 400pt } .cover { page: cover }</style>
            <div class=cover>Cover <span style="display: block; page: other">inner</span></div><p>Body</p>
            """);

        Assert.Equal(2, document.Pages.Count);
        Assert.Equal(400, document.Pages[0].MediaBox.Width, 2);
        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlLayoutFallback && d.Message.Contains("page on elements inside", StringComparison.Ordinal));
    }

    [Fact]
    public void Left_and_right_pages_take_their_own_margin_boxes_and_the_first_page_cascades_over_a_right_page()
    {
        string body = string.Concat(Enumerable.Range(1, 4).Select(n => $"<p style='break-after: page'>Body{n}</p>"));
        using PdfDocument document = Convert("""
            <style>
              @page { @top-center { content: "Top" } }
              @page :right { @bottom-right { content: "R" counter(page) } }
              @page :left { @bottom-left { content: "L" counter(page) } }
              @page :first { @bottom-right { content: "F" } }
            </style>
            """ + body);

        Assert.Equal(["Body1 Top F", "Body2 Top L2", "Body3 Top R3", "Body4 Top L4"], Pages(document, artifacts: true));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssRuleUnsupported);
    }

    [Fact]
    public void Blank_pages_never_occur_and_what_is_left_out_is_reported()
    {
        using PdfDocument document = Convert("""
            <style>
              @page :blank { @top-center { content: "Blank" } }
              @page :left { margin: 1in }
              @page :first { size: A5 }
              @page :nth(2) { margin: 0 }
              @page { @left-middle { content: "Side" } }
            </style>
            <p style="break-after: left">One</p><p>Two</p>
            """);

        Assert.DoesNotContain("Blank", string.Concat(Pages(document, artifacts: true)), StringComparison.Ordinal);
        Diagnostic rule = Assert.Single(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssRuleUnsupported);
        Assert.Contains("@page :left and :right size and margins", rule.Message, StringComparison.Ordinal);
        Assert.Contains("@page :first size and margins", rule.Message, StringComparison.Ordinal);
        Assert.Contains("@page :nth", rule.Message, StringComparison.Ordinal);
        Assert.Contains("@left-middle", rule.Message, StringComparison.Ordinal);
    }
}
