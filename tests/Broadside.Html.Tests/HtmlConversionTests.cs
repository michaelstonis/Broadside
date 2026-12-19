using Broadside.Diagnostics;
using Broadside.Layout.Flow;
using Broadside.Structure;
using Broadside.TestSupport;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>HTML to tagged PDF: the structure each element writes, the text that comes back out, metadata, and the diagnostics.</summary>
public sealed class HtmlConversionTests
{
    [Fact]
    public void Semantic_elements_become_the_structure_of_a_tagged_document()
    {
        using PdfDocument document = Convert("""
            <h1>Title</h1>
            <section><h2>Part</h2><p>Text with <a href="https://example.com/">a link</a>.</p></section>
            <aside><p>Note</p></aside>
            <ol><li>One</li><li>Two</li></ol>
            <table><thead><tr><th>A</th><th>B</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table>
            <hr>
            <p>End</p>
            """);

        Assert.Equal(
            "Document(H1,Sect(H2,P(Link)),Aside(P),L(LI(Lbl,LBody(P)),LI(Lbl,LBody(P))),Table(THead(TR(TH(P),TH(P))),TBody(TR(TD(P),TD(P)))),P)",
            Shape(document));
        Assert.Equal("Title\nPart\nText with a link.\nNote\n1. One\n2. Two\nA B\n1 2\nEnd", TextOf(document).Replace("\n\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Title_language_and_meta_become_document_metadata_and_configure_wins()
    {
        const string html = "<html lang=fr><head><title> A   title </title><meta name=author content=Ann><meta name=description content=About><meta name=keywords content='a, b'></head><p>x";
        using PdfDocument document = HtmlConverter.Create(html);
        using PdfDocument overridden = HtmlConverter.Create(html, configure: doc => doc.WithTitle("Mine"));

        Assert.Equal("A title", document.Properties.Title);
        Assert.Equal("fr", document.Language);
        Assert.Equal("Ann", document.Properties.Author);
        Assert.Equal("About", document.Properties.Subject);
        Assert.Equal("a, b", document.Properties.Keywords);
        Assert.Equal("Mine", overridden.Properties.Title);
    }

    [Fact]
    public void White_space_collapses_except_in_pre_and_br_breaks_lines()
    {
        using PdfDocument document = Convert("<p>  a \n\t b  <b> c </b> d </p><p>line<br>next</p><pre>x  y\n  z</pre>");

        string[] lines = TextOf(document).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("a b c d", lines[0]);
        Assert.Equal(["line", "next"], lines[1..3]);
        Assert.Matches(@"^x\s+y$", lines[3]);
        Assert.Matches(@"^\s*z$", lines[4]);
    }

    [Fact]
    public void Text_transform_and_inline_styles_reach_the_spans()
    {
        using PdfDocument document = Convert("<p style='text-transform: uppercase'>shout <span style='text-transform: capitalize'>each word here</span></p>");

        Assert.Equal("SHOUT Each Word Here", TextOf(document));
    }

    [Fact]
    public void Lists_follow_list_style_type_start_and_nesting()
    {
        using PdfDocument document = Convert("<ol start=3 style='list-style-type: upper-roman'><li>a<ul><li>b</ul></ol><ul style='list-style: none'><li>c</ul>");

        Assert.Equal("Document(L(LI(Lbl,LBody(P,L(LI(Lbl,LBody(P)))))),L(LI(Lbl,LBody(P))))", Shape(document));
        string text = TextOf(document);
        Assert.Contains("III.", text, StringComparison.Ordinal);
        Assert.Contains("◦ b", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_span_past_its_row_group_ends_with_the_group()
    {
        // Found by the html fuzz target: a span past the last row, or out of the header rows, made the layout throw.
        using PdfDocument document = Convert("""
            <table><thead><tr><th rowspan=4>h</th></tr></thead>
            <tr><td rowspan=3>a</td><td>b</td></tr><tr><td>c</td></tr></table>
            """);

        Assert.Contains("c", TextOf(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Table_cells_span_columns_and_rows_and_header_rows_repeat()
    {
        string rows = string.Concat(Enumerable.Range(1, 80).Select(n => $"<tr><td>r{n}</td><td>v</td><td>w</td></tr>"));
        using PdfDocument document = Convert($"<title>Rows</title><table border=1><caption>Cap</caption><thead><tr><th colspan=2>AB</th><th rowspan=2>C</th></tr><tr><th>A</th><th>B</th></tr></thead><tbody>{rows}</tbody></table>");

        Assert.True(document.Pages.Count >= 2);
        Assert.Contains("r80", document.Pages[^1].ExtractText().PlainText, StringComparison.Ordinal);
        Assert.Contains("AB", document.Pages[1].ExtractText(new Broadside.Text.TextExtractionOptions().WithArtifacts()).PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.TableHeaderNotRepeated);
        PdfStructureElement table = Descendants(document.StructureTree!.Children[0]).First(e => e.StructureType?.Value == "Table");
        Assert.Contains(Descendants(table), e => e.StructureType?.Value == "Caption");
        Assert.DoesNotContain(document.Diagnostics, d => d.Severity != DiagnosticSeverity.Information);
    }

    [Fact]
    public void Images_from_data_urls_carry_their_alt_text_and_an_image_without_alt_is_decorative_and_reported()
    {
        using PdfDocument document = Convert($"<p><img src='{PixelPng}' alt='Red dot' width=20 height=20></p><img src='{PixelPng}'>");

        PdfStructureElement figure = Descendants(document.StructureTree!.Children[0]).Single(e => e.StructureType?.Value == "Figure");
        Assert.Equal("Red dot", figure.AlternateDescription);
        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlLayoutFallback && d.Message.Contains("without alt", StringComparison.Ordinal));
    }

    [Fact]
    public void A_damaged_image_is_reported_and_its_alt_text_stands_in()
    {
        // The PNG signature and an IHDR chunk whose CRC does not match (found by the html fuzz target).
        string damaged = "data:image/png;base64," + System.Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 1, 2, 3, 4]);

        using PdfDocument document = Convert($"<img src='{damaged}' alt='Logo'><img src='data:image/svg+xml,%3Csvg%3E%3Cbroken'>");

        Assert.Contains("Logo", TextOf(document), StringComparison.Ordinal);
        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlResourceNotLoaded && d.Message.Contains("damaged", StringComparison.Ordinal));
    }

    [Fact]
    public void Margin_box_text_its_font_cannot_show_becomes_question_marks_and_is_reported()
    {
        // Found by the html fuzz target: the builder rejects a footer with a character its font has no glyph for.
        using PdfDocument document = Convert("<style>@page { @bottom-center { content: \"Seite \uFFFD \" counter(page) } }</style><p>Body</p>");

        string text = document.Pages[0].ExtractText(new Broadside.Text.TextExtractionOptions().WithArtifacts()).PlainText;
        Assert.Contains("Seite ? 1", text, StringComparison.Ordinal);
        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlLayoutFallback && d.Message.Contains("margin box", StringComparison.Ordinal));
    }

    [Fact]
    public void A_web_font_without_a_space_takes_its_missing_glyphs_from_the_next_family()
    {
        // Found while adding WOFF: the Bungee Color subset has only H and I, so the spaces come from the fallback family.
        string font = "data:font/ttf;base64," + System.Convert.ToBase64String(Broadside.TestSupport.ColorFonts.BungeeColor.Span);

        using PdfDocument document = Convert($"<style>@font-face {{ font-family: Bungee; src: url({font}) }} p {{ font-family: Bungee, serif }}</style><p>HI HI&shy;HI</p>");

        Assert.Contains("HI HI", TextOf(document), StringComparison.Ordinal);
    }

    [Fact]
    public void A_font_program_that_cannot_be_embedded_is_reported_and_the_next_family_sets_the_text()
    {
        // Found by the html fuzz target: a TrueType header over damaged tables.
        string font = "data:font/ttf;base64," + System.Convert.ToBase64String([0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4]);

        using PdfDocument document = Convert($"<style>@font-face {{ font-family: Broken; src: url({font}) }} p {{ font-family: Broken, sans-serif }}</style><p>Text</p>");

        Assert.Contains("Text", TextOf(document), StringComparison.Ordinal);
        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlResourceNotLoaded && d.Message.Contains("cannot be embedded", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_is_loaded_without_a_resolver_and_the_alt_text_stands_in()
    {
        using PdfDocument document = Convert("<link rel=stylesheet href=s.css><img src='https://example.com/a.png' alt='Logo'><p style=\"background: url(x.png)\">x</p>");

        Assert.Contains("Logo", TextOf(document), StringComparison.Ordinal);
        Diagnostic notLoaded = Assert.Single(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlResourceNotLoaded);
        Assert.Contains("s.css", notLoaded.Message, StringComparison.Ordinal);
        Assert.Contains("https://example.com/a.png", notLoaded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_resolver_gets_absolute_uris_against_the_base_and_its_style_sheets_apply()
    {
        var asked = new List<Uri>();
        HtmlOptions options = HtmlOptions.Default
            .WithBaseUri(new Uri("https://example.com/docs/"))
            .WithResourceResolver(uri =>
            {
                asked.Add(uri);
                return uri.AbsolutePath.EndsWith(".css", StringComparison.Ordinal) ? "h1 { text-transform: uppercase }"u8.ToArray() : null;
            });

        using PdfDocument document = Convert("<link rel=stylesheet href='site.css'><h1>Big</h1><img src='../img/a.png' alt='A'>", options);

        Assert.Equal([new Uri("https://example.com/docs/site.css"), new Uri("https://example.com/img/a.png")], asked);
        Assert.StartsWith("BIG", TextOf(document), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a.woff2")]
    [InlineData("a.woff")]
    public void A_WOFF_or_WOFF2_font_face_is_decoded_and_embedded(string file)
    {
        byte[] font = file.EndsWith('2')
            ? Corpus.Bytes("web-font-minimal.woff2")
            : WebFontBuilder.Woff(Corpus.Bytes("web-font-minimal.ttf"));
        HtmlOptions options = HtmlOptions.Default
            .WithBaseUri(new Uri("https://example.com/"))
            .WithResourceResolver(uri => uri.AbsolutePath.EndsWith(file, StringComparison.Ordinal) ? font : null);

        using PdfDocument document = Convert($"<style>@font-face {{ font-family: Web; src: url({file}) }} p {{ font-family: Web }}</style><p>HI</p>", options);

        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlResourceNotLoaded);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind.Area == DiagnosticArea.WebFont);
        Assert.Contains(EmbeddedFontNames(document), name => name.Contains("Broadside", StringComparison.Ordinal));
    }

    [Fact]
    public void A_WOFF2_font_face_that_cannot_be_decoded_is_reported_and_the_next_source_is_tried()
    {
        byte[] damaged = Corpus.Bytes("web-font-minimal.woff2")[..60];
        byte[] fallback = Corpus.Bytes("web-font-minimal.ttf");
        HtmlOptions options = HtmlOptions.Default
            .WithBaseUri(new Uri("https://example.com/"))
            .WithResourceResolver(uri => uri.AbsolutePath.EndsWith(".woff2", StringComparison.Ordinal) ? damaged : fallback);

        using PdfDocument document = Convert("<style>@font-face { font-family: Web; src: url(a.woff2), url(a.ttf) } p { font-family: Web }</style><p>HI</p>", options);

        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlResourceNotLoaded && d.Message.Contains("could not be decoded", StringComparison.Ordinal));
        Assert.Contains(document.Diagnostics, d => d.Kind.Area == DiagnosticArea.WebFont);
        Assert.Contains(EmbeddedFontNames(document), name => name.Contains("Broadside", StringComparison.Ordinal));
    }

    private static List<string> EmbeddedFontNames(PdfDocument document)
    {
        PdfPage page = document.Pages[0];
        return document.Resolve(page.Resources?.GetValueOrDefault(new Broadside.Objects.CosName("Font"))) is Broadside.Objects.CosDictionary fonts
            ? [.. fonts.Select(entry => page.GetFont(entry.Key.Value)?.BaseFont ?? string.Empty)]
            : [];
    }

    [Fact]
    public void Page_size_margins_and_margin_boxes_with_page_counters_come_from_page_rules()
    {
        string body = string.Concat(Enumerable.Range(1, 3).Select(n => $"<p style='break-after: page'>Page {n}</p>"));
        using PdfDocument document = Convert("""
            <style>
              @page { size: A5 landscape; margin: 2cm; @bottom-center { content: "Page " counter(page) " of " counter(pages); font-size: 8pt } }
              @page :first { @top-left { content: "First" } }
            </style>
            """ + body);

        Assert.Equal(3, document.Pages.Count);
        Assert.Equal(595.276, document.Pages[0].MediaBox.Width, 2);
        Assert.Equal(419.528, document.Pages[0].MediaBox.Height, 2);
        var withArtifacts = new Broadside.Text.TextExtractionOptions().WithArtifacts();
        Assert.Contains("Page 2 of 3", document.Pages[1].ExtractText(withArtifacts).PlainText, StringComparison.Ordinal);
        Assert.Contains("First", document.Pages[0].ExtractText(withArtifacts).PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain("First", document.Pages[1].ExtractText(withArtifacts).PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Internal_links_go_to_the_element_with_the_id()
    {
        using PdfDocument document = Convert("<p><a href='#end'>Jump</a></p><p style='break-before: page' id=end>Target</p>");

        Assert.NotNull(document.GetNamedDestination("end"));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.AnchorNotFound);
    }

    [Fact]
    public void What_is_outside_the_subset_is_reported_once_per_kind_with_every_subject()
    {
        using PdfDocument document = Convert("""
            <style>p { float: left; transform: rotate(1deg) } p::first-line { color: red } @keyframes k {}</style>
            <div style="display: flex"><p>a</p></div><p style="float: right">b</p>
            <script>alert(1)</script><form><input name=q><button>Go</button></form><canvas></canvas>
            """);

        Diagnostic property = Assert.Single(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssPropertyUnsupported);
        Assert.Contains("float", property.Message, StringComparison.Ordinal);
        Assert.Contains("transform", property.Message, StringComparison.Ordinal);
        Diagnostic rule = Assert.Single(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssRuleUnsupported);
        Assert.Contains("pseudo-elements", rule.Message, StringComparison.Ordinal);
        Assert.Contains("@keyframes", rule.Message, StringComparison.Ordinal);
        Diagnostic ignored = Assert.Single(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlElementIgnored);
        Assert.Equal("HTML elements with no print rendering in the subset were left out: button, canvas, input, script.", ignored.Message);
        Assert.Contains(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlLayoutFallback && d.Message.Contains("display: flex", StringComparison.Ordinal));
        Assert.DoesNotContain("alert", TextOf(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Input_past_the_limits_is_left_out_and_reported_not_thrown()
    {
        HtmlOptions options = HtmlOptions.Default.WithLimits(maxInputLength: 10_000, maxNestingDepth: 16, maxElements: 50);
        string html = string.Concat(Enumerable.Repeat("<div>", 100)) + string.Concat(Enumerable.Repeat("<p>x</p>", 1000));

        using PdfDocument document = Convert(html, options);

        Diagnostic limit = Assert.Single(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlInputLimitExceeded);
        Assert.Equal(DiagnosticSeverity.Warning, limit.Severity);
    }

    [Fact]
    public void Margins_and_padding_indent_groups_and_vertical_margins_collapse()
    {
        using PdfDocument plain = Convert("<p style='margin: 0'>a</p><p style='margin: 0'>b</p>");
        using PdfDocument spaced = Convert("<p style='margin: 0 0 30pt'>a</p><p style='margin: 20pt 0 0'>b</p>");
        using PdfDocument indented = Convert("<div style='margin-left: 1in'><p>a</p></div>");

        static double Gap(PdfDocument d) => d.Pages[0].ExtractText().Lines[1].Quad.Bounds.Top - d.Pages[0].ExtractText().Lines[0].Quad.Bounds.Top;
        Assert.Equal(30, Math.Abs(Gap(spaced)) - Math.Abs(Gap(plain)), 1);
        Assert.Equal("Document(Div(P))", Shape(indented));
    }

    [Fact]
    public void A_fragment_goes_into_a_container_and_append_pages_adds_after_the_last_page()
    {
        using PdfDocument document = PdfDocument.Create(doc => doc.WithLanguage("en").Content(c =>
        {
            c.Paragraph("Before");
            c.Html("<style>em { color: red }</style><p>From <em>HTML</em></p>");
        }));
        int pages = document.Pages.Count;
        HtmlConverter.AppendPages(document, "<h1>Appendix</h1>");

        Assert.Contains("From HTML", TextOf(document), StringComparison.Ordinal);
        Assert.Equal(pages + 1, document.Pages.Count);
    }

    [Fact]
    public void An_invoice_saves_as_PDF_UA_2_with_nothing_non_conformant()
    {
        using PdfDocument document = Invoice();

        byte[] saved = Save(document);

        Assert.DoesNotContain(document.Diagnostics, d => d.Severity != DiagnosticSeverity.Information);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == SavingDiagnostics.PdfUANonConformant);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfUAPart);
    }

    [Fact]
    public void A_table_with_an_empty_cell_saves_as_PDF_UA_2_with_a_TD_for_every_cell()
    {
        // Issue #1030: the empty td still becomes a TD, so the row covers both columns (ISO 14289-2 §8.2.5.26-4).
        using PdfDocument document = HtmlConverter.Create(
            "<html lang=en><title>Activity</title><table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td></td></tr></table>",
            configure: doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2));

        byte[] saved = Save(document);

        Assert.Equal("Document(Table(TBody(TR(TH(P),TH(P)),TR(TD(P),TD))))", Shape(document));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == SavingDiagnostics.PdfUANonConformant || d.Kind == SavingDiagnostics.PdfUANotIdentified);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfUAPart);
    }

    [Fact]
    [Trait("Category", "VeraPdf")]
    public void An_invoice_passes_verapdf_PDF_UA_2()
    {
        using PdfDocument document = Invoice();

        Assert.Empty(Broadside.Tests.Writing.VeraPdf.FailedRules(Save(document), "ua2"));
    }


    internal const string InvoiceHtml = """
        <!DOCTYPE html>
        <html lang="en-US">
        <head>
          <meta charset="utf-8">
          <title>Invoice 2026-0042</title>
          <style>
            :root { --accent: #1a5276; }
            @page { size: letter; margin: 0.75in; @bottom-right { content: "Page " counter(page) " of " counter(pages); font-size: 8pt; color: #666; } }
            body { font-family: Helvetica, Arial, sans-serif; font-size: 10pt; color: #222; }
            h1 { color: var(--accent); font-size: 20pt; margin: 0 0 4pt; }
            .muted { color: #666; }
            table.items { width: 100%; border: 0.5pt solid #999; }
            table.items th { background: #eaf2f8; text-align: left; padding: 4pt; }
            table.items td { padding: 4pt; }
            td.num, th.num { text-align: right; }
            tr.total td { font-weight: bold; }
            footer { margin-top: 18pt; font-size: 8pt; }
          </style>
        </head>
        <body>
          <header>
            <h1>Invoice</h1>
            <p class="muted">No. 2026-0042 &middot; Issued 16 December 2026</p>
          </header>
          <section>
            <h2>Bill to</h2>
            <address>Example Corp<br>1 Main Street<br>Springfield</address>
          </section>
          <table class="items">
            <caption>Items</caption>
            <thead><tr><th>Item</th><th class="num">Qty</th><th class="num">Price</th><th class="num">Amount</th></tr></thead>
            <tbody>
              <tr><td>Consulting</td><td class="num">10</td><td class="num">$150.00</td><td class="num">$1,500.00</td></tr>
              <tr><td>Support</td><td class="num">1</td><td class="num">$300.00</td><td class="num">$300.00</td></tr>
              <tr class="total"><td colspan="3">Total</td><td class="num">$1,800.00</td></tr>
            </tbody>
          </table>
          <footer><p>Payment due within 30 days. Questions: <a href="mailto:billing@example.com">billing@example.com</a></p></footer>
        </body>
        </html>
        """;

    internal static PdfDocument Invoice() =>
        HtmlConverter.Create(InvoiceHtml, configure: doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2));
}
