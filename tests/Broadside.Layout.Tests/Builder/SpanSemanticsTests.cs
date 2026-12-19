using Broadside.Fonts;
using Broadside.Graphics;
using Broadside.Layout.Flow;
using Broadside.Structure;

namespace Broadside.Layout.Tests.Builder;

/// <summary>
/// Spans tagged <c>Em</c> and <c>Strong</c> (ISO 32000-2 §14.8.4.7.2) and decorations drawn in a color of their own (CSS 2.1 §16.3.1),
/// issue #981.
/// </summary>
public sealed class SpanSemanticsTests
{
    private static PdfDocument Create(Action<ContainerBuilder> content) =>
        PdfDocument.Create(BuilderTestSupport.Options(), doc => doc.WithTitle("Spans").WithLanguage("en")
            .Section(s => s.Size(PageSize.Letter).Margins(72).Content(content)));

    private static FlowContentRecorder Page(PdfDocument document)
    {
        using PdfDocument reopened = PdfDocument.Open(BuilderTestSupport.Save(document));
        return FlowContentRecorder.Record(reopened.Pages[0]);
    }

    [Fact]
    public void A_span_is_tagged_with_the_role_it_is_given_and_a_link_stays_a_link()
    {
        using PdfDocument document = Create(c => c.Paragraph(t =>
        {
            t.Text("plain ");
            t.Text("strong").Role("Strong");
            t.Text(" ");
            t.Text("em").Role("Em");
            t.Text(" back").Role("Em").Role("Span");
            t.Link(" link", new Uri("https://example.com")).Role("Strong");
        }));

        PdfStructureElement paragraph = document.StructureTree!.Children[0].Children.OfType<PdfStructureElement>().Single();
        Assert.Equal(["Strong", "Em", "Link"], paragraph.Children.OfType<PdfStructureElement>().Select(e => e.StructureType!.Value));
    }

    [Theory]
    [InlineData("P")]
    [InlineData("")]
    [InlineData("Code")]
    public void A_span_refuses_a_role_other_than_span_em_and_strong(string role)
    {
        Assert.Throws<ArgumentException>(() => Create(c => c.Paragraph(t => t.Text("x").Role(role))));
    }

    [Fact]
    public void Underlines_and_strike_throughs_take_their_own_colors()
    {
        PdfColor red = PdfColor.FromRgb(1, 0, 0);
        PdfColor blue = PdfColor.FromRgb(0, 0, 1);
        using PdfDocument document = Create(c => c.Paragraph(t =>
        {
            t.Text("under").Style(new Style { Underline = true, UnderlineColor = red });
            t.Text(" through").Style(new Style { StrikeThrough = true, StrikeThroughColor = blue, Color = red });
            t.Text(" plain").Underline();
        }));

        FlowContentRecorder page = Page(document);

        Assert.Single(page.Fills, f => f.Color == red);
        Assert.Single(page.Fills, f => f.Color == blue);
    }

    [Fact]
    public void A_decoration_color_is_part_of_the_text_style()
    {
        using PdfDocument document = PdfDocument.Create();
        var style = new TextStyle(document.GetStandard14Font(Standard14Font.Helvetica), 10);
        TextStyle colored = style.WithUnderlineColor(PdfColor.FromRgb(1, 0, 0)).WithStrikeThroughColor(PdfColor.FromGray(0.5f));

        Assert.Null(style.UnderlineColor);
        Assert.Equal(PdfColor.FromRgb(1, 0, 0), colored.UnderlineColor);
        Assert.Equal(PdfColor.FromGray(0.5f), colored.StrikeThroughColor);
        Assert.Equal(colored.UnderlineColor, new Style { UnderlineColor = PdfColor.FromRgb(1, 0, 0) }.Merge(new Style { Bold = true }).UnderlineColor);
    }
}
