using Broadside.Structure;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>Tables (ISO/IEC 29500-1 §17.4): grid columns, horizontal and vertical merges, header rows, shading, borders, nesting.</summary>
public sealed class TableConversionTests
{
    private static string Cell(string text, string properties = "") => $"<w:tc>{(properties.Length == 0 ? string.Empty : $"<w:tcPr>{properties}</w:tcPr>")}{P(text)}</w:tc>";

    private static string Row(string cells, string properties = "") => $"<w:tr>{(properties.Length == 0 ? string.Empty : $"<w:trPr>{properties}</w:trPr>")}{cells}</w:tr>";

    private static string Table(string rows, string grid = "<w:gridCol w:w=\"3000\"/><w:gridCol w:w=\"3000\"/><w:gridCol w:w=\"3000\"/>", string style = "TableGrid") =>
        $"<w:tbl><w:tblPr><w:tblStyle w:val=\"{style}\"/><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tblGrid>{grid}</w:tblGrid>{rows}</w:tbl>";

    [Fact]
    public void A_table_with_a_header_row_is_tagged_with_TH_and_TD()
    {
        string body = Table(
            Row(Cell("Item") + Cell("Qty") + Cell("Price"), "<w:tblHeader/>") +
            Row(Cell("Widget") + Cell("2") + Cell("10.00")) +
            Row(Cell("Gadget") + Cell("1") + Cell("25.00")));
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        PdfStructureElement table = Assert.Single(Docx.Elements(pdf), static e => e.StructureType?.Value == "Table");
        PdfStructureElement[] headers = [.. Docx.Descendants(table).Where(static e => e.StructureType?.Value == "TH")];
        Assert.Equal(["Item", "Qty", "Price"], headers.Select(h => Docx.Text(pdf, h)));
        Assert.Equal(6, Docx.Descendants(table).Count(static e => e.StructureType?.Value == "TD"));
    }

    [Fact]
    public void Merged_cells_span_columns_and_rows()
    {
        string body = Table(
            Row(Cell("Wide", "<w:gridSpan w:val=\"2\"/>") + Cell("Tall", "<w:vMerge w:val=\"restart\"/>")) +
            Row(Cell("A") + Cell("B") + Cell(string.Empty, "<w:vMerge/>")) +
            Row(Cell("C") + Cell("D") + Cell("E")));
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        PdfStructureElement[] cells = [.. Docx.Elements(pdf).Where(static e => e.StructureType?.Value == "TD")];
        Assert.Equal(7, cells.Length);
        PdfStructureElement wide = cells.Single(c => Docx.Text(pdf, c) == "Wide");
        Assert.Equal(2, Assert.Single(wide.Attributes.OfType<PdfTableAttributes>()).ColumnSpan);
        PdfStructureElement tall = cells.Single(c => Docx.Text(pdf, c) == "Tall");
        Assert.Equal(2, Assert.Single(tall.Attributes.OfType<PdfTableAttributes>()).RowSpan);
    }

    [Fact]
    public void Header_rows_repeat_on_each_page()
    {
        var rows = new System.Text.StringBuilder(Row(Cell("Heading A") + Cell("Heading B") + Cell("Heading C"), "<w:tblHeader/>"));
        for (int index = 0; index < 80; index++)
        {
            rows.Append(Row(Cell($"Row {index}") + Cell("x") + Cell("y"), "<w:cantSplit/>"));
        }

        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = Table(rows.ToString()) });

        Assert.True(pdf.Pages.Count >= 2);
        Assert.All(pdf.Pages, static page => Assert.Contains("Heading A", Docx.PageText(page), StringComparison.Ordinal));
    }

    [Fact]
    public void Nested_tables_and_short_rows_are_laid_out()
    {
        string inner = Table(Row(Cell("Inner 1") + Cell("Inner 2")), "<w:gridCol w:w=\"1000\"/><w:gridCol w:w=\"1000\"/>");
        string body = Table(Row($"<w:tc>{inner}{P(string.Empty)}</w:tc>" + Cell("Outer")) + Row(Cell("Only one cell")));
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        string text = Docx.Text(pdf);
        Assert.Contains("Inner 1", text, StringComparison.Ordinal);
        Assert.Contains("Outer", text, StringComparison.Ordinal);
        Assert.Contains("Only one cell", text, StringComparison.Ordinal);
        Assert.Equal(2, Docx.Types(pdf).Count(static t => t == "Table"));
    }

    [Fact]
    public void Cell_shading_and_a_style_without_borders_are_accepted()
    {
        string body = Table(Row(Cell("Shaded", "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"D9E2F3\"/>") + Cell("Plain") + Cell("Plain")), style: "TableNormal");
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        Assert.Contains("Shaded", Docx.Text(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void A_vertical_merge_from_a_header_row_into_the_body_stops_at_the_header()
    {
        // Found by the docx-package fuzz target: the builder cannot span a cell from the header rows into the body.
        string body = Table(
            Row(Cell("Item") + Cell("Merged", "<w:vMerge w:val=\"restart\"/>") + Cell("Price"), "<w:tblHeader/>") +
            Row(Cell("Widget") + Cell(string.Empty, "<w:vMerge/>") + Cell("10.00")) +
            Row(Cell("Wide", "<w:gridSpan w:val=\"2\"/><w:vMerge w:val=\"restart\"/>") + Cell("1")) +
            Row(Cell(string.Empty, "<w:gridSpan w:val=\"2\"/><w:vMerge/>") + Cell("2")));
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        PdfStructureElement merged = Assert.Single(Docx.Elements(pdf), e => e.StructureType?.Value == "TH" && Docx.Text(pdf, e) == "Merged");
        Assert.DoesNotContain(merged.Attributes.OfType<PdfTableAttributes>(), static a => a.RowSpan > 1);
        PdfStructureElement wide = Assert.Single(Docx.Elements(pdf), e => e.StructureType?.Value == "TD" && Docx.Text(pdf, e) == "Wide");
        Assert.Equal(2, Assert.Single(wide.Attributes.OfType<PdfTableAttributes>()).RowSpan);
    }
}
