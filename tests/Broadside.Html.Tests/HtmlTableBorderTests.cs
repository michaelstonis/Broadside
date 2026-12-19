using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Layout.Flow;
using Broadside.Layout.Tests;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>
/// Table cell borders side by side in the separated and collapsing models (CSS 2.1 §17.6), table boxes, rule styles of <c>hr</c>
/// (§8.5.3) and background images (§14.2.1); issue #981.
/// </summary>
public sealed class HtmlTableBorderTests
{
    private static readonly PdfColor Blue = PdfColor.FromRgb(0, 0, 1);
    private static readonly PdfColor Red = PdfColor.FromRgb(1, 0, 0);
    private static readonly PdfColor Green = PdfColor.FromRgb(0, 1, 0);

    private static FlowContentRecorder Page(PdfDocument document)
    {
        using PdfDocument reopened = PdfDocument.Open(Save(document));
        return FlowContentRecorder.Record(reopened.Pages[0]);
    }

    private static bool Reported(PdfDocument document, DiagnosticCode code, string text) =>
        document.Diagnostics.Any(d => d.Kind == code && d.Message.Contains(text, StringComparison.Ordinal));

    [Fact]
    public void Collapsed_borders_take_the_winner_of_each_edge_centered_on_the_grid_lines()
    {
        using PdfDocument document = Convert("""
            <style>@page { size: letter; margin: 1in } td { padding: 0 }</style>
            <table style="border-collapse: collapse; border: 3pt solid #00f; width: 200pt">
              <tr><td style="border: 1pt solid #f00">a</td><td style="border-right: 2pt solid #0f0">b</td></tr>
            </table>
            """);

        FlowContentRecorder page = Page(document);
        PdfRectangle[] blue = [.. page.Fills.Where(f => f.Color == Blue).Select(f => f.Bounds)];

        // The table's 3pt border wins every outer edge (wider than the cells' 1pt and 2pt); the inner edge is the left cell's red.
        Assert.Equal(6, blue.Length);
        Assert.Equal(2, page.Fills.Count(f => f.Color == Red));
        Assert.DoesNotContain(page.Fills, f => f.Color == Green);

        // Centered on the table's left edge: half of the 3pt border lies outside the cell.
        Assert.Equal(72 - 1.5, blue.Min(b => b.Left), 3);
        Assert.Equal(0, page.Untagged);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssPropertyUnsupported);
    }

    [Fact]
    public void Hidden_turns_an_edge_off_and_equal_widths_go_by_style_then_cell_over_table()
    {
        using PdfDocument document = Convert("""
            <style>td { padding: 0 }</style>
            <table style="border-collapse: collapse; border: 2pt dotted #00f">
              <tbody style="border: 1pt solid"><tr><td style="border-top: hidden; border-bottom: 2pt solid #f00; border-left: 2pt dotted #0f0">a</td></tr></tbody>
            </table>
            """);

        FlowContentRecorder page = Page(document);

        // Top: hidden, nothing. Bottom: solid beats dotted at the same width. Left: the cell's dotted beats the table's dotted.
        // Right: the table's dotted. Dotted sides are stroked, solid ones filled.
        Assert.Single(page.Fills, f => f.Color == Red);
        Assert.Equal(2, page.Strokes.Count(s => Math.Abs(s.LineWidth - 2) < 1e-9));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "border on table row groups and columns"));
    }

    [Fact]
    public void Separated_cells_draw_their_own_borders_and_the_table_is_a_box_with_its_border_and_background()
    {
        using PdfDocument document = Convert("""
            <style>@page { size: letter; margin: 1in }</style>
            <table style="border: 2pt solid #00f; background: #0f0; padding: 4pt; width: 200pt">
              <tr><td style="border: 1pt dashed #f00; padding: 0">a</td><td style="padding: 0">b</td></tr>
            </table>
            """);

        FlowContentRecorder page = Page(document);
        PdfRectangle background = page.Fills.Where(f => f.Color == Green).MaxBy(f => f.Bounds.Width).Bounds;

        Assert.Equal(4, page.Fills.Count(f => f.Color == Blue));
        Assert.Equal(72, background.Left, 3);
        Assert.Equal(4, page.Strokes.Count(s => Math.Abs(s.LineWidth - 1) < 1e-9));

        // The cell's border lies inside it, so its text starts after the table's border and padding and the cell's border.
        Assert.Equal(72 + 2 + 4 + 1, page.Glyphs[0].X, 3);
        Assert.False(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color on table"));
    }

    [Fact]
    public void A_separated_table_border_without_padding_or_background_is_drawn_by_the_edge_cells()
    {
        using PdfDocument document = Convert("""
            <style>@page { size: letter; margin: 1in } td { padding: 0 }</style>
            <table style="border: 2pt solid #00f">
              <tr><td>a</td><td>b</td></tr>
              <tr><td>c</td><td style="border-top: 1pt solid #f00; border-left: 1pt solid #f00">d</td></tr>
            </table>
            """);

        FlowContentRecorder page = Page(document);
        PdfRectangle[] blue = [.. page.Fills.Where(f => f.Color == Blue).Select(f => f.Bounds)];

        // Each corner cell draws the table's two outer sides; the red cell keeps its own inner sides and the table's outer ones.
        Assert.Equal(8, blue.Length);
        Assert.Equal(72, blue.Min(b => b.Left), 3);
        Assert.Equal(2, page.Fills.Count(f => f.Color == Red));
        Assert.Equal(72 + 2, page.Glyphs[0].X, 3);
    }

    [Fact]
    public void A_table_border_attribute_draws_shaded_inset_and_outset_borders_without_a_fallback()
    {
        using PdfDocument document = Convert("<table border=1><tr><td>a</td><td>b</td></tr></table>");

        FlowContentRecorder page = Page(document);
        PdfColor[] colors = [.. page.Fills.Select(f => f.Color).Distinct()];

        // Gray and its shade, on the table's outset frame and the cells' inset borders.
        Assert.Equal(2, colors.Length);
        Assert.Equal(4 + 8, page.Fills.Count);
        Assert.False(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "border-style"));
    }

    [Fact]
    public void An_hr_draws_its_top_border_style_width_and_color()
    {
        using PdfDocument document = Convert("""
            <hr style="border: 0; border-top: 3pt dotted #f00">
            <hr style="border: 0; border-top: 6pt double">
            <hr style="border: 0; border-top: 2pt dashed">
            """);

        FlowContentRecorder page = Page(document);

        Assert.Equal([3.0, 2, 2, 2], page.Strokes.Select(s => Math.Round(s.LineWidth, 3)));
        Assert.False(Reported(document, LayoutDiagnostics.HtmlLayoutFallback, "border-style"));
    }

    [Fact]
    public void Background_images_tile_from_the_padding_box_and_follow_background_repeat()
    {
        // Each pixel of the 1 by 1 image is 0.75pt.
        using PdfDocument document = Convert($$"""
            <style>div { width: 3pt; height: 3pt; margin: 0 }</style>
            <div style="background-image: url('{{PixelPng}}')"></div>
            <div style="background: url('{{PixelPng}}') repeat-x"></div>
            <div style="background: #0f0 url('{{PixelPng}}') no-repeat"></div>
            """);

        FlowContentRecorder page = Page(document);

        Assert.Equal(16 + 4 + 1, page.Images.Count);
        Assert.Single(page.Fills, f => f.Color == Green);
        Assert.Equal(0, page.Untagged);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.HtmlCssPropertyUnsupported);
    }

    [Fact]
    public void Background_images_that_cannot_be_drawn_are_reported()
    {
        using PdfDocument document = Convert("""
            <body style="background-image: url(missing.png)">
            <div style="height: 10pt; background-image: url('data:image/svg+xml,%3Csvg xmlns=%22http://www.w3.org/2000/svg%22/%3E')"></div>
            <div style="height: 10pt; background-image: url('data:image/png;base64,AAAA')"></div>
            </body>
            """);

        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-image on the page"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-image in SVG"));
        Assert.True(Reported(document, LayoutDiagnostics.HtmlResourceNotLoaded, "unsupported format"));
        Assert.Empty(Page(document).Images);
    }

    [Fact]
    public void A_row_span_past_its_row_group_ends_with_the_group()
    {
        // Found by the html fuzz target: a span past the last row, or out of the header rows, made the layout throw.
        using PdfDocument document = Convert("""
            <table style="border-collapse: collapse"><thead><tr><th rowspan=4 style="border: 1pt solid">h</th></tr></thead>
            <tr><td rowspan=3 style="border: 1pt solid">a</td><td>b</td></tr><tr><td>c</td></tr></table>
            """);

        Assert.Contains("c", TextOf(document), StringComparison.Ordinal);
    }
}
