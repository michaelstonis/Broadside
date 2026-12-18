using Broadside.Graphics;
using Broadside.Layout.Flow;
using Broadside.Objects;

namespace Broadside.Layout.Tests.Builder;

/// <summary>
/// Cell borders side by side, collapsed or separated (CSS 2.1 §17.6), rule line styles (§8.5.3) and background images of boxes
/// (§14.2.1); issue #981.
/// </summary>
public sealed class CellBorderTests
{
    private static readonly PdfColor Red = PdfColor.FromRgb(1, 0, 0);
    private static readonly PdfColor Blue = PdfColor.FromRgb(0, 0, 1);

    /// <summary>A 1 by 1 PNG.</summary>
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    private static PdfDocument Create(Action<ContainerBuilder> content) =>
        PdfDocument.Create(BuilderTestSupport.Options(), doc => doc.WithTitle("Borders").WithLanguage("en")
            .Section(s => s.Size(PageSize.Letter).Margins(72).Content(content)));

    private static FlowContentRecorder Page(PdfDocument document)
    {
        using PdfDocument reopened = PdfDocument.Open(BuilderTestSupport.Save(document));
        return FlowContentRecorder.Record(reopened.Pages[0]);
    }

    private static PdfDocument Table(bool collapse) => Create(c => c.Table(t =>
    {
        t.Columns(ColumnWidth.Fixed(100));
        t.Row(r => r.Cell("a").Padding(0).Borders(new CellBorders(new BorderSide(4, Red, BorderLineStyle.Solid), BorderSide.None, new BorderSide(2, Blue, BorderLineStyle.Solid), BorderSide.None)));
    }).CollapseBorders(collapse));

    [Fact]
    public void Collapsed_sides_straddle_the_cell_edge_and_separated_sides_lie_inside_it()
    {
        using PdfDocument collapsed = Table(collapse: true);
        using PdfDocument separated = Table(collapse: false);

        FlowContentRecorder c = Page(collapsed);
        FlowContentRecorder s = Page(separated);
        PdfRectangle collapsedTop = c.Fills.Single(f => f.Color == Red).Bounds;
        PdfRectangle separatedTop = s.Fills.Single(f => f.Color == Red).Bounds;

        Assert.Equal(4, collapsedTop.Height, 3);
        Assert.Equal(separatedTop.Top + 2, collapsedTop.Top, 3);
        Assert.Single(c.Fills, f => f.Color == Blue);

        // The content is inset by the part of the border inside the cell: half of it collapsed, all of it separated.
        Assert.Equal(2, c.Glyphs[0].Y - s.Glyphs[0].Y, 1);
        Assert.Equal(0, c.Untagged);
    }

    [Fact]
    public void Dashed_dotted_and_double_sides_and_rules_draw_their_style()
    {
        using PdfDocument document = Create(c =>
        {
            c.Table(t =>
            {
                t.Columns(ColumnWidth.Fixed(100));
                t.Row(r => r.Cell("a").Borders(CellBorders.All(new BorderSide(1, Red, BorderLineStyle.Dashed))));
            });
            c.Rule().Thickness(3).LineStyle(BorderLineStyle.Dotted);
            c.Rule().Thickness(6).LineStyle(BorderLineStyle.DoubleLine);
            c.Rule().Thickness(1).LineStyle(BorderLineStyle.DoubleLine);
        });

        FlowContentRecorder page = Page(document);

        Assert.Equal([1.0, 1, 1, 1, 3, 2, 2, 1], page.Strokes.Select(s => Math.Round(s.LineWidth, 3)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(c => c.Rule().LineStyle((BorderLineStyle)9)));
    }

    [Fact]
    public void A_background_image_tiles_the_box_by_its_repeat_and_is_embedded_once()
    {
        ImageSource pixel = ImageSource.FromBytes(Pixel);
        using PdfDocument document = Create(c =>
        {
            foreach (BackgroundRepeat repeat in (BackgroundRepeat[])[BackgroundRepeat.Repeat, BackgroundRepeat.RepeatX, BackgroundRepeat.RepeatY, BackgroundRepeat.NoRepeat])
            {
                c.Group(g => g.Spacer(0)).Width(1.5).MinHeight(1.5).MaxHeight(1.5).Decoration(new BoxDecoration { BackgroundImage = pixel, BackgroundRepeat = repeat });
            }
        });

        FlowContentRecorder page = Page(document);

        Assert.Equal(4 + 2 + 2 + 1, page.Images.Count);
        using PdfDocument reopened = PdfDocument.Open(BuilderTestSupport.Save(document));
        Assert.Single(((CosDictionary)reopened.Resolve(reopened.Pages[0].Resources![new CosName("XObject")])!).Values);
        Assert.Throws<ArgumentException>(() => new BoxDecoration { BackgroundImage = ImageSource.FromBytes("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray()) });
        Assert.Throws<ArgumentOutOfRangeException>(() => new BoxDecoration { BackgroundRepeat = (BackgroundRepeat)7 });
    }
}
