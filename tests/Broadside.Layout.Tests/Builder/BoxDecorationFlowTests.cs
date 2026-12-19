using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Layout.Flow;
using Broadside.Rendering;
using Broadside.Structure;

namespace Broadside.Layout.Tests.Builder;

/// <summary>
/// Decorated blocks and objects in a line (issue #978): a group with borders, a background, padding and a corner radius painted as
/// layout artifacts around its content and sliced across pages; widths and heights within their limits; images and inline boxes in a
/// line placed by their vertical alignment, and text raised by a rise.
/// </summary>
public sealed class BoxDecorationFlowTests
{
    /// <summary>A 1 by 1 red PNG.</summary>
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    private static readonly PdfColor Fill = PdfColor.FromRgb(0.9f, 0.95f, 1f);

    private static readonly PdfColor Ink = PdfColor.FromRgb(0.2f, 0.3f, 0.6f);

    private static BoxDecoration Boxed(double border = 2, double padding = 6) => new BoxDecoration
    {
        Background = Fill,
        Padding = new CellPadding(padding, padding, padding, padding),
    }.WithBorder(new BorderSide(border, Ink, BorderLineStyle.Solid));

    private static PdfDocument Create(Action<ContainerBuilder> content) =>
        PdfDocument.Create(BuilderTestSupport.Options(), doc => doc.WithTitle("Boxes").WithLanguage("en")
            .Section(s => s.Size(PageSize.Letter).Margins(72).Content(content)));

    private static FlowContentRecorder Page(PdfDocument document, int index = 0)
    {
        using PdfDocument reopened = PdfDocument.Open(BuilderTestSupport.Save(document));
        return FlowContentRecorder.Record(reopened.Pages[index]);
    }

    [Fact]
    public void A_decorated_group_paints_its_background_and_borders_as_artifacts_around_its_inset_content()
    {
        using PdfDocument document = Create(c => c.Group(g => g.Paragraph("Inside the box")).Decoration(Boxed()));

        FlowContentRecorder page = Page(document);

        (PdfRectangle background, _) = Assert.Single(page.Fills, f => f.Color == Fill);
        Assert.Equal(72, background.Left, 3);
        Assert.Equal(612 - 72, background.Right, 3);
        Assert.Equal(792 - 72, background.Top, 3);
        Assert.Equal(4, page.Fills.Count(f => f.Color == Ink));
        Assert.Equal(72 + 2 + 6, page.Glyphs[0].X, 3);
        Assert.True(page.Glyphs[0].Y < 792 - 72 - 8, "the text starts below the top border and padding");
        Assert.True(background.Bottom < page.Glyphs[0].Y - 6, "the box ends below the text and its bottom padding");
        Assert.Equal(0, page.Mixed);
        Assert.Equal(0, page.Untagged);
        Assert.All(page.Order.Where(o => o.Event == "fill"), o => Assert.NotNull(o.Artifact));
        Assert.All(page.Glyphs, g => Assert.Null(g.Artifact));
    }

    [Fact]
    public void A_group_taller_than_a_page_is_sliced_with_its_top_border_on_the_first_page_and_its_bottom_on_the_last()
    {
        string[] lines = [.. Enumerable.Range(1, 80).Select(i => $"Line {i}")];
        using PdfDocument document = Create(c => c.Group(g =>
        {
            foreach (string line in lines)
            {
                g.Paragraph(line);
            }
        }).Decoration(Boxed(border: 3)));

        Assert.True(document.Pages.Count >= 2);
        FlowContentRecorder[] pages = [.. Enumerable.Range(0, document.Pages.Count).Select(i => Page(document, i))];
        for (int index = 0; index < pages.Length; index++)
        {
            PdfRectangle box = Assert.Single(pages[index].Fills, f => f.Color == Fill).Bounds;
            bool first = index == 0, last = index == pages.Length - 1;
            Assert.Equal(792 - 72, box.Top, 3);
            if (!last)
            {
                Assert.Equal(72, box.Bottom, 3);
            }

            // Left and right on every page; the top on the first only, the bottom on the last only.
            Assert.Equal(2 + (first ? 1 : 0) + (last ? 1 : 0), pages[index].Fills.Count(f => f.Color == Ink));
        }

        Assert.Equal(string.Concat(lines), string.Concat(pages.Select(p => p.BodyText)));
    }

    [Fact]
    public void Width_and_height_limits_size_the_border_box()
    {
        using PdfDocument document = Create(c =>
        {
            c.Group(g => g.Paragraph("Narrow")).Decoration(Boxed()).Width(Length.Points(200)).MinHeight(Length.Points(100));
            c.Group(g => g.Paragraph("Capped")).Decoration(Boxed()).Width(Length.Points(400)).MaxWidth(Length.Points(150));
            c.Group(g => g.Paragraph("Wide enough")).Decoration(Boxed()).Width(Length.Points(50)).MinWidth(Length.Points(120));
        });

        PdfRectangle[] boxes = [.. Page(document).Fills.Where(f => f.Color == Fill).Select(f => f.Bounds)];

        Assert.Equal(3, boxes.Length);
        Assert.Equal(200, boxes[0].Width, 3);
        Assert.Equal(100, boxes[0].Height, 3);
        Assert.Equal(150, boxes[1].Width, 3);
        Assert.Equal(120, boxes[2].Width, 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(c => c.Group(g => g.Paragraph("x")).MinHeight(Length.Points(-1))));
    }

    [Fact]
    public void Dashed_dotted_and_double_borders_and_a_radius_paint_and_save_without_errors()
    {
        using PdfDocument document = Create(c =>
        {
            c.Group(g => g.Paragraph("Dashed")).Decoration(new BoxDecoration().WithBorder(new BorderSide(1, Ink, BorderLineStyle.Dashed)));
            c.Group(g => g.Paragraph("Dotted")).Decoration(new BoxDecoration().WithBorder(new BorderSide(2, Ink, BorderLineStyle.Dotted)));
            c.Group(g => g.Paragraph("Double")).Decoration(new BoxDecoration().WithBorder(new BorderSide(3, Ink, BorderLineStyle.DoubleLine)));
            c.Group(g => g.Paragraph("Rounded")).Decoration(Boxed() with { CornerRadius = 8 });
        });

        FlowContentRecorder page = Page(document);

        // Dashed and dotted sides are stroked along their middles, one path each; a double side is one fill of two bands; equal
        // sides with a radius are one stroked outline.
        Assert.Equal(4, page.Strokes.Count(s => s.LineWidth == 1));
        Assert.Equal(5, page.Strokes.Count(s => s.LineWidth == 2));
        Assert.Equal(4, page.Fills.Count(f => f.Color == Ink));
        Assert.All(page.Fills.Where(f => f.Color == Ink), f => Assert.Equal(3, Math.Min(f.Bounds.Width, f.Bounds.Height), 3));
        Assert.Contains(page.Strokes, s => s.LineWidth == 2 && s.Bounds.Width > 400 && s.Bounds.Height > 20);
        Assert.DoesNotContain(document.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Images_in_a_line_sit_on_the_baseline_or_where_their_alignment_puts_them()
    {
        double Bottom(InlineAlignment alignment, double rise = 0)
        {
            using PdfDocument document = Create(c => c.Paragraph(t =>
            {
                t.Text("Tall text ");
                InlineImageElement image = t.Image(ImageSource.FromBytes(Pixel), "A red square").Width(Length.Points(2)).Height(Length.Points(2)).Align(alignment);
                if (rise != 0)
                {
                    _ = image.Rise(Length.Points(rise));
                }

                t.Text(" after").FontSize(24);
            }));
            FlowContentRecorder page = Page(document);
            return Assert.Single(page.Images).F - page.Glyphs[0].Y;
        }

        Assert.Equal(0, Bottom(InlineAlignment.Baseline), 3);
        Assert.Equal(4, Bottom(InlineAlignment.Baseline, rise: 4), 3);
        Assert.True(Bottom(InlineAlignment.Middle) > 0);
        Assert.True(Bottom(InlineAlignment.TextBottom) < 0);
        Assert.True(Bottom(InlineAlignment.Top) > Bottom(InlineAlignment.TextTop), "top aligns with the tall 24-point text, text-top with the paragraph's own font");
        Assert.True(Bottom(InlineAlignment.Bottom) < Bottom(InlineAlignment.TextBottom));
    }

    [Fact]
    public void An_inline_box_in_a_line_holds_its_own_text_inside_its_decoration_and_is_tagged_as_a_span()
    {
        using PdfDocument document = Create(c => c.Paragraph(t =>
        {
            t.Text("Status: ");
            t.Box(b => b.Text("Paid")).Decoration(Boxed(border: 1, padding: 3));
            t.Text(" in full.");
        }));

        FlowContentRecorder page = Page(document);

        Assert.Equal("Status: Paid in full.", page.Text);
        PdfRectangle box = Assert.Single(page.Fills, f => f.Color == Fill).Bounds;
        RecordedGlyph paid = page.Glyphs[8];
        Assert.Equal(box.Left + 4, paid.X, 3);
        Assert.Equal(page.Glyphs[0].Y, paid.Y, 3);
        Assert.Equal(box.Right, page.Glyphs[12].X - 0.0, 1);
        Assert.Equal(0, page.Mixed);
        Assert.Equal(0, page.Untagged);
        Assert.Equal("Document(P(Span))", "Document(" + BuilderTestSupport.Shape(document.StructureTree!.Children[0].Children.OfType<PdfStructureElement>()) + ")");
    }

    [Fact]
    public void A_risen_span_moves_its_glyphs_off_the_baseline()
    {
        using PdfDocument document = Create(c => c.Paragraph(t =>
        {
            t.Text("E = mc");
            t.Text("2").Rise(Length.Points(4));
            t.Text(" and H");
            t.Text("2").Rise(Length.Points(-2));
            t.Text("O");
        }));

        FlowContentRecorder page = Page(document);

        Assert.Equal(page.Glyphs[0].Y + 4, page.Glyphs[6].Y, 3);
        Assert.Equal(page.Glyphs[0].Y - 2, page.Glyphs[13].Y, 3);
        Assert.Equal(page.Glyphs[0].Y, page.Glyphs[14].Y, 3);
    }

    [Fact]
    public void A_decorated_page_saves_as_PDF_UA_2_with_nothing_non_conformant()
    {
        using PdfDocument document = PdfDocument.Create(BuilderTestSupport.Options(), doc => doc.WithTitle("Boxes").WithLanguage("en")
            .WithPdfUAConformance(PdfUAConformance.PdfUA2).Content(Template));

        _ = BuilderTestSupport.Save(document);

        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == SavingDiagnostics.PdfUANonConformant);
        Assert.DoesNotContain(document.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task A_decorated_page_renders_like_its_snapshot()
    {
        using PdfDocument document = PdfDocument.Create(BuilderTestSupport.Options(), doc => doc.WithTitle("Boxes").WithLanguage("en")
            .Section(s => s.Size(300, 260).Margins(20).Content(Template)));
        using PdfDocument reopened = await PdfDocument.OpenAsync(BuilderTestSupport.Save(document), TestContext.Current.CancellationToken);

        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0], new RenderOptions().WithScale(2));
        using MemoryStream png = Broadside.Rendering.Tests.PngSnapshots.Encode(bitmap);
        await Verify(png, "png");
    }

    /// <summary>A card with a rounded border, a dashed note with a badge in its line, and an image beside text.</summary>
    private static void Template(ContainerBuilder c)
    {
        c.Group(g =>
        {
            g.Heading(2, t => t.Text("Card"));
            g.Paragraph("A box with a rounded border and padding.");
        }).Decoration(Boxed() with { CornerRadius = 6 });
        c.Spacer(Length.Points(8));
        c.Group(g => g.Paragraph(t =>
        {
            t.Text("Status ");
            t.Box(b => b.Text("PAID")).Decoration(Boxed(border: 1, padding: 2)).Align(InlineAlignment.Middle);
            t.Text(" and a logo ");
            t.Image(ImageSource.FromBytes(Pixel), "Logo").Width(Length.Points(10)).Height(Length.Points(10));
        })).Decoration(new BoxDecoration { Padding = new CellPadding(4, 4, 4, 4) }.WithBorder(new BorderSide(1, Ink, BorderLineStyle.Dashed)))
            .Width(Length.Points(220));
        c.Spacer(Length.Points(8));
        c.Group(g => g.Paragraph("Dotted top, double bottom")).Decoration(new BoxDecoration
        {
            Top = new BorderSide(2, Ink, BorderLineStyle.Dotted),
            Bottom = new BorderSide(4, Ink, BorderLineStyle.DoubleLine),
        });
    }
}
