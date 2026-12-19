using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Layout.Flow;
using Broadside.Layout.Tests;
using Broadside.Rendering;
using Broadside.Rendering.Tests;
using Broadside.Structure;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>
/// The box model of HTML blocks (issue #978): borders, backgrounds and padding drawn as layout artifacts (CSS 2.1 §8, §14.2), width
/// limits (§10.4) and height limits (§10.7), images and inline blocks in a line, and vertical alignment (§10.8).
/// </summary>
public sealed class HtmlBoxModelTests
{
    private static readonly PdfColor Blue = PdfColor.FromRgb(0, 0, 1);

    // The rendering snapshot runs Verify; its paths are configured before the first test of the class.
    static HtmlBoxModelTests() => Broadside.TestSupport.VerifyConfiguration.Initialize();

    private static FlowContentRecorder Page(PdfDocument document, int index = 0)
    {
        using PdfDocument reopened = PdfDocument.Open(Save(document));
        return FlowContentRecorder.Record(reopened.Pages[index]);
    }

    /// <summary>The largest fill in <paramref name="color"/>: the background, under its borders.</summary>
    private static PdfRectangle Background(FlowContentRecorder page, PdfColor color) =>
        page.Fills.Where(f => f.Color == color).MaxBy(f => f.Bounds.Width * f.Bounds.Height).Bounds;

    private static bool Reported(PdfDocument document, DiagnosticCode code, string text) =>
        document.Diagnostics.Any(d => d.Kind == code && d.Message.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void A_block_with_a_background_border_and_padding_draws_them_as_artifacts_around_its_content()
    {
        using PdfDocument document = Convert("""
            <style>@page { size: letter; margin: 1in }</style>
            <div style="background: #00f; border: 2pt solid #00f; padding: 10pt; margin: 0 36pt"><p style="margin: 0">Boxed</p></div>
            """);

        FlowContentRecorder page = Page(document);

        PdfRectangle box = Background(page, Blue);
        Assert.Equal(72 + 36, box.Left, 3);
        Assert.Equal(612 - 72 - 36, box.Right, 3);
        Assert.Equal(4, page.Fills.Count(f => f.Color == Blue && f.Bounds != box));
        Assert.Equal(72 + 36 + 2 + 10, page.Glyphs[0].X, 3);
        Assert.Equal(0, page.Mixed);
        Assert.Equal(0, page.Untagged);
        Assert.Equal("Document(Div(P))", Shape(document));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssPropertyUnsupported);
    }

    [Fact]
    public void Width_and_its_limits_size_a_block_and_box_sizing_picks_the_box_they_measure()
    {
        using PdfDocument document = Convert("""
            <style>@page { size: letter; margin: 1in } div { background: #00f; padding: 5pt; border: 1pt solid red } p { margin: 0 }</style>
            <div style="width: 200pt">a</div>
            <div style="width: 200pt; box-sizing: border-box">b</div>
            <div style="width: 50%; min-width: 300pt">c</div>
            <div style="max-width: 100pt; min-height: 60pt">d</div>
            <div style="height: 30pt">e</div>
            """);

        PdfRectangle[] boxes = [.. Page(document).Fills.Where(f => f.Color == Blue).Select(f => f.Bounds)];

        Assert.Equal([212.0, 200, 312, 112, 468], boxes.Select(b => Math.Round(b.Width, 3)));
        Assert.Equal(72, boxes[3].Height, 3);
        Assert.Equal(42, boxes[4].Height, 3);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssPropertyUnsupported);
    }

    [Fact]
    public void Margins_collapse_through_a_box_side_with_no_border_or_padding_and_stay_inside_one_with_them()
    {
        static double Gap(string style)
        {
            using PdfDocument document = Convert($"<style>p {{ margin: 20pt 0 }}</style><p>Before</p><div style=\"background: #00f; {style}\"><p>Inside</p></div>");
            FlowContentRecorder page = Page(document);
            return Background(page, Blue).Top - page.Glyphs.First(g => g.Text == "I").Y;
        }

        Assert.True(Gap("") < 15, "the paragraph's top margin collapses outside the box");
        Assert.True(Gap("padding-top: 1pt") > 20, "a top padding keeps the margin inside");
    }

    [Fact]
    public void Images_beside_text_stay_in_the_line_and_are_tagged_figures_inside_the_paragraph()
    {
        using PdfDocument document = Convert($"""<p>Logo <img src="{PixelPng}" alt="Red" style="width: 8pt; height: 8pt"> and <img src="{PixelPng}" alt="" style="width: 4pt; vertical-align: middle"> text.</p>""");

        FlowContentRecorder page = Page(document);

        Assert.Equal(2, page.Images.Count);
        Assert.Equal(page.Glyphs[0].Y, page.Images[0].F, 3);
        Assert.Equal("Logo  and  text.", page.Text);
        Assert.True(page.Images[1].F > page.Glyphs[0].Y, "a middle-aligned 4-point image sits above the baseline");
        Assert.Equal("Document(P(Figure))", Shape(document));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlLayoutFallback);
    }

    [Fact]
    public void A_paragraph_of_only_an_image_is_still_a_block_figure()
    {
        using PdfDocument document = Convert($"""<p style="text-align: center"><img src="{PixelPng}" alt="Logo" style="width: 40pt"></p>""");

        Assert.Equal("Document(Figure)", Shape(document));
    }

    [Fact]
    public void An_inline_block_is_a_decorated_box_in_the_line()
    {
        using PdfDocument document = Convert("""<p>Status: <span style="display: inline-block; background: #00f; padding: 2pt 4pt; border: 1pt solid #00f">Paid</span> today.</p>""");

        FlowContentRecorder page = Page(document);

        Assert.Equal("Status: Paid today.", page.Text);
        PdfRectangle box = Background(page, Blue);
        RecordedGlyph paid = page.Glyphs.First(g => g.Text == "P");
        Assert.Equal(box.Left + 5, paid.X, 3);
        Assert.Equal(page.Glyphs[0].Y, paid.Y, 3);
        Assert.Equal(0, page.Mixed);
        Assert.Equal("Document(P(Span))", Shape(document));
        Assert.False(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "inline-block"));
    }

    [Fact]
    public void Sub_and_sup_and_vertical_align_lengths_move_text_off_the_baseline()
    {
        using PdfDocument document = Convert("""<p style="font-size: 12pt">x<sup>2</sup> H<sub>2</sub>O <span style="vertical-align: 6pt">up</span> <span style="vertical-align: middle">m</span></p>""");

        FlowContentRecorder page = Page(document);

        double baseline = page.Glyphs[0].Y;
        Assert.Equal(baseline + 4, page.Glyphs[1].Y, 3);
        Assert.True(page.Glyphs[1].Size < 12, "sup is smaller");
        Assert.Equal(baseline - 2.4, page.Glyphs[4].Y, 3);
        Assert.Equal(baseline + 6, page.Glyphs.First(g => g.Text == "u").Y, 3);
        Assert.True(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "vertical-align: middle on text"));
    }

    [Fact]
    public void What_the_box_model_still_leaves_out_is_reported()
    {
        using PdfDocument document = Convert("""
            <div style="border: 3pt groove red; border-radius: 2pt 4pt">a</div>
            <p><span style="background: yellow">marked</span> <a href="https://example.com/"><img src="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg'/%3E" alt="vector"></a></p>
            <table><tr><td style="vertical-align: middle">c</td></tr></table>
            """);

        Assert.True(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "groove"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "border-radius with different corners"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "inline elements"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "SVG images beside text"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "table cells"));
        Assert.Contains("vector", TextOf(document), StringComparison.Ordinal);
    }

    internal const string CardHtml = """
        <!DOCTYPE html>
        <html lang="en-US">
        <head>
          <title>Status card</title>
          <style>
            @page { size: 300pt 260pt; margin: 16pt }
            body { font-family: Helvetica, sans-serif; font-size: 10pt; color: #222 }
            .card { border: 1.5pt solid #1a5276; border-radius: 6pt; background: #eaf2f8; padding: 8pt 10pt; margin-bottom: 8pt }
            .card h1 { margin: 0 0 4pt; font-size: 13pt; color: #1a5276 }
            .note { border: 1pt dashed #999; padding: 4pt; width: 60% }
            .badge { display: inline-block; background: #1e8449; color: white; padding: 1pt 4pt; border-radius: 3pt; vertical-align: middle }
            .rule { border-top: 2pt dotted #1a5276; border-bottom: 4pt double #1a5276; margin-top: 8pt }
          </style>
        </head>
        <body>
          <div class="card"><h1>Invoice 2026-0042</h1><p>Due 15 January 2027. <span class="badge">PAID</span></p></div>
          <div class="note"><p>A logo <img src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==" alt="Logo" style="width: 9pt; height: 9pt"> beside text, E = mc<sup>2</sup>.</p></div>
          <p class="rule">Thank you.</p>
        </body>
        </html>
        """;

    private static PdfDocument Card() => HtmlConverter.Create(CardHtml, configure: doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2));

    [Fact]
    public void A_decorated_template_saves_as_PDF_UA_2_with_nothing_non_conformant()
    {
        using PdfDocument document = Card();

        byte[] saved = Save(document);

        Assert.DoesNotContain(document.Diagnostics, d => d.Severity != DiagnosticSeverity.Information);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == SavingDiagnostics.PdfUANonConformant);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfUAPart);
        FlowContentRecorder page = FlowContentRecorder.Record(reopened.Pages[0]);
        Assert.Equal(0, page.Mixed);
        Assert.Equal(0, page.Untagged);
    }

    [Fact]
    [Trait("Category", "VeraPdf")]
    public void A_decorated_template_passes_verapdf_PDF_UA_2()
    {
        using PdfDocument document = Card();

        Assert.Empty(Broadside.Tests.Writing.VeraPdf.FailedRules(Save(document), "ua2"));
    }

    [Fact]
    public async Task A_decorated_template_renders_like_its_snapshot()
    {
        using PdfDocument document = Card();
        using PdfDocument reopened = await PdfDocument.OpenAsync(Save(document), TestContext.Current.CancellationToken);

        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0], new RenderOptions().WithScale(2));
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        await Verify(png, "png");
    }
}
