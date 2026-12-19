using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Layout.Tests;
using Broadside.Structure;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>
/// Generated content and inline semantics (issue #981): <c>::before</c> and <c>::after</c> with <c>content</c>, counters and quotes
/// (CSS 2.1 §12.1 to §12.4), decorations drawn in the color of the element that declares them (§16.3.1), and <c>Strong</c> and <c>Em</c>
/// tagging (ISO 32000-2 §14.8.4.7.2).
/// </summary>
public sealed class HtmlGeneratedContentTests
{
    private static FlowContentRecorder Page(PdfDocument document, int index = 0)
    {
        using PdfDocument reopened = PdfDocument.Open(Save(document));
        return FlowContentRecorder.Record(reopened.Pages[index]);
    }

    private static bool Reported(PdfDocument document, DiagnosticCode code, string text) =>
        document.Diagnostics.Any(d => d.Kind == code && d.Message.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void Before_and_after_insert_strings_and_attributes_inside_their_element()
    {
        using PdfDocument document = Convert("""
            <style>
              p.note::before { content: "Note: "; font-weight: bold }
              a::after { content: " (" attr(href) ")" }
              h2:after { content: "Thing"; display: block }
            </style>
            <p class="note">Read this.</p>
            <p><a href="https://example.com/x">Link</a></p>
            <h2>Header</h2>
            """);

        Assert.Equal("Note: Read this.\nLink (https://example.com/x)\nHeader\nThing", TextOf(document));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssRuleUnsupported);
    }

    [Fact]
    public void Counters_number_chapters_and_sections_with_reset_scopes()
    {
        using PdfDocument document = Convert("""
            <style>
              body { counter-reset: chapter }
              h1 { counter-reset: section }
              h1::before { content: "Chapter " counter(chapter) ". "; counter-increment: chapter }
              h2::before { content: counter(chapter) "." counter(section, upper-roman) " "; counter-increment: section }
              h1, h2 { margin: 0 }
            </style>
            <h1>About</h1><h2>One</h2><h2>Two</h2>
            <h1>Style</h1><h2>Three</h2>
            <h2 style="display: none">Hidden</h2><h2>Four</h2>
            """);

        Assert.Equal("Chapter 1. About\n1.I One\n1.II Two\nChapter 2. Style\n2.I Three\n2.II Four", TextOf(document));
    }

    [Fact]
    public void Counters_nest_with_the_elements_that_reset_them()
    {
        using PdfDocument document = Convert("""
            <style>
              div.list { counter-reset: item }
              div.item::before { content: counters(item, ".") " "; counter-increment: item }
              div { margin: 0 }
            </style>
            <div class="list">
              <div class="item">a</div>
              <div class="item">b
                <div class="list"><div class="item">c</div><div class="item">d</div></div>
              </div>
              <div class="item">e</div>
            </div>
            """);

        Assert.Equal("1 a\n2 b\n2.1 c\n2.2 d\n3 e", TextOf(document));
    }

    [Fact]
    public void Quotes_nest_and_follow_the_quotes_property()
    {
        using PdfDocument document = Convert("""
            <style>.fr q { quotes: "«" "»" "‹" "›" }</style>
            <p><q>Outer <q>inner</q> end</q></p>
            <p class="fr"><q>Un <q>deux</q></q></p>
            """);

        Assert.Equal("“Outer ‘inner’ end”\n«Un ‹deux›»", TextOf(document));
    }

    [Fact]
    public void A_generated_image_is_decorative_and_unsupported_content_is_reported()
    {
        using PdfDocument document = Convert($$"""
            <style>
              p.icon::before { content: url("{{PixelPng}}") " " }
              p.leader::after { content: leader(dotted) }
              ul::before { content: "x" }
            </style>
            <p class="icon">With icon</p>
            <p class="leader">Leader</p>
            <ul><li>Item</li></ul>
            """);

        FlowContentRecorder page = Page(document);
        Assert.Single(page.Images);
        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "content: leader(dotted)"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "::before and ::after on"));
        Assert.False(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "img without alt"));
    }

    [Fact]
    public void Strong_and_em_tag_their_text()
    {
        using PdfDocument document = Convert("<p>Plain <strong>bold <em>both</em></strong> <i>slanted</i> <b>b</b></p>");

        PdfStructureElement paragraph = document.StructureTree!.Children[0].Children.OfType<PdfStructureElement>().Single();
        string[] types = [.. Descendants(paragraph).Select(e => e.StructureType!.Value)];
        Assert.Equal(["Strong", "Em", "Em", "Strong"], types);
        Assert.Equal("Plain bold both slanted b", TextOf(document));
    }

    [Fact]
    public void A_decoration_keeps_the_color_of_the_element_that_declares_it()
    {
        using PdfDocument document = Convert("""<p style="font-size: 20pt"><span style="color: #00f; text-decoration: underline">blue <span style="color: #f00">red text</span></span></p>""");

        FlowContentRecorder page = Page(document);
        PdfColor blue = PdfColor.FromRgb(0, 0, 1);
        PdfColor red = PdfColor.FromRgb(1, 0, 0);

        // Both runs are underlined in blue, the color of the span that declares the underline (CSS 2.1 §16.3.1).
        Assert.Equal(2, page.Fills.Count(f => f.Color == blue));
        Assert.DoesNotContain(page.Fills, f => f.Color == red);
    }

    [Fact]
    public void Pseudo_elements_parse_with_their_specificity_and_others_drop_their_rule()
    {
        using PdfDocument document = Convert("""
            <style>
              p::before { content: "A" }
              p.x:before { content: "B" }
              p::first-line { color: red }
              p::before.y { content: "C" }
            </style>
            <p class="x y">text</p>
            """);

        Assert.Equal("Btext", TextOf(document));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssRuleUnsupported, "pseudo-elements other than ::before and ::after"));
    }
}
