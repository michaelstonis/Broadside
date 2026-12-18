using System.Xml.Linq;
using Broadside.Diagnostics;
using Broadside.Layout;
using Broadside.Tests.Layout;
using static Broadside.Office.Tests.DocxWriterTests;
using static Broadside.Office.Tests.OfficePackage;

namespace Broadside.Office.Tests;

/// <summary>
/// The tables of a layout tree written as an Excel workbook (issue #674), read back part by part: a worksheet per table or per page,
/// header rows, merged spans, number detection, text that must never become a formula, and determinism. ISO 32000-2 §14.8.4.8.3;
/// ISO/IEC 29500-1 §18.
/// </summary>
public sealed class XlsxWriterTests
{
    [Fact]
    public void Each_table_gets_a_worksheet_in_a_package_Excel_reads()
    {
        (OfficePackage package, _) = Export(new Element(
            "Document",
            Table(Row(Cell("TD", "a"))),
            new Element("P", new Run("Between.")),
            Table(Row(Cell("TD", "b")))));

        Assert.Equal(
            ["[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml", "xl/styles.xml"],
            package.PartNames);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml", package.Overrides()["/xl/worksheets/sheet2.xml"]);
        XElement[] sheets = [.. package.Xml("xl/workbook.xml").Root!.Element(S + "sheets")!.Elements(S + "sheet")];
        Assert.Equal(["Table 1", "Table 2"], sheets.Select(static sheet => (string)sheet.Attribute("name")!));
        Dictionary<string, (string Type, string Target, string? Mode)> relationships = package.Relationships("xl/_rels/workbook.xml.rels");
        Assert.Equal("worksheets/sheet2.xml", relationships[(string)sheets[1].Attribute(R + "id")!].Target);
        Assert.Contains(relationships.Values, static relationship => relationship.Target == "styles.xml");
        Assert.Equal([("A1", "a")], Cells(package, 1));
        Assert.Equal([("A1", "b")], Cells(package, 2));
    }

    [Fact]
    public void Header_rows_are_bold_and_frozen_and_spans_are_merged()
    {
        (OfficePackage package, _) = Export(new Element("Document", Table(
            Row(Cell("TH", "Name", "/A << /O /Table /RowSpan 2 >>"), Cell("TH", "Half", "/A << /O /Table /ColSpan 2 >>")),
            Row(Cell("TH", "Q1"), Cell("TH", "Q2")),
            Row(Cell("TD", "Alpha"), Cell("TD", "1"), Cell("TD", "2")))));

        XElement sheet = package.Xml("xl/worksheets/sheet1.xml").Root!;
        Assert.Equal(
            [("A1", "Name"), ("B1", "Half"), ("B2", "Q1"), ("C2", "Q2"), ("A3", "Alpha"), ("B3", "1"), ("C3", "2")],
            Cells(package, 1));
        Assert.All(sheet.Descendants(S + "c").Take(4), cell => Assert.Equal("1", (string?)cell.Attribute("s")));
        XElement pane = sheet.Element(S + "sheetViews")!.Element(S + "sheetView")!.Element(S + "pane")!;
        Assert.Equal(("2", "A3", "frozen"), ((string?)pane.Attribute("ySplit"), (string?)pane.Attribute("topLeftCell"), (string?)pane.Attribute("state")));
        Assert.Equal(["A1:A2", "B1:C1"], sheet.Element(S + "mergeCells")!.Elements(S + "mergeCell").Select(static merge => (string)merge.Attribute("ref")!));
        XElement bold = package.Xml("xl/styles.xml").Root!.Element(S + "fonts")!.Elements(S + "font").ElementAt(1);
        Assert.NotNull(bold.Element(S + "b"));
    }

    [Fact]
    public void Numbers_percentages_and_amounts_become_numbers_and_everything_else_stays_text_never_a_formula()
    {
        (OfficePackage package, _) = Export(new Element("Document", Table(
            Row(Cell("TH", "Value")),
            Row(Cell("TD", "1,234.50")),
            Row(Cell("TD", "12%")),
            Row(Cell("TD", "$5.00")),
            Row(Cell("TD", "007")),
            Row(Cell("TD", "1234567890123456")),
            Row(Cell("TD", "(3.5)")),
            Row(Cell("TD", "=1+2")),
            Row(Cell("TD", "1,2")))));

        XElement sheet = package.Xml("xl/worksheets/sheet1.xml").Root!;
        Dictionary<string, XElement> cells = sheet.Descendants(S + "c").ToDictionary(static cell => (string)cell.Attribute("r")!);
        Assert.Equal(("1234.5", null), Number(cells["A2"]));
        Assert.Equal(("0.12", "2"), Number(cells["A3"]));
        Assert.Equal(("5", "4"), Number(cells["A4"]));
        Assert.Equal(("-3.5", null), Number(cells["A7"]));
        foreach ((string reference, string text) in new[] { ("A5", "007"), ("A6", "1234567890123456"), ("A8", "=1+2"), ("A9", "1,2") })
        {
            Assert.Equal("inlineStr", (string?)cells[reference].Attribute("t"));
            Assert.Equal(text, cells[reference].Element(S + "is")!.Value);
        }

        Assert.Empty(sheet.Descendants(S + "f"));
        XElement format = Assert.Single(package.Xml("xl/styles.xml").Root!.Element(S + "numFmts")!.Elements(S + "numFmt"));
        Assert.Equal(("164", "\"$\"#,##0.00"), ((string?)format.Attribute("numFmtId"), (string?)format.Attribute("formatCode")));
    }

    [Fact]
    public void Numbers_follow_the_separators_of_the_document_language_then_the_invariant_culture()
    {
        (OfficePackage package, _) = Export(new Element("Document", Table(Row(Cell("TD", "1.234,5")), Row(Cell("TD", "2.5")))) { Entries = "/Lang (de-DE)" });

        Dictionary<string, XElement> cells = package.Xml("xl/worksheets/sheet1.xml").Root!.Descendants(S + "c").ToDictionary(static cell => (string)cell.Attribute("r")!);
        Assert.Equal(("1234.5", null), Number(cells["A1"]));
        Assert.Equal(("2.5", null), Number(cells["A2"]));
    }

    [Fact]
    public void Number_detection_can_be_turned_off()
    {
        (OfficePackage package, _) = Export(new Element("Document", Table(Row(Cell("TD", "42")))), new XlsxSaveOptions().WithNumberDetection(false));

        XElement cell = Assert.Single(package.Xml("xl/worksheets/sheet1.xml").Root!.Descendants(S + "c"));
        Assert.Equal("inlineStr", (string?)cell.Attribute("t"));
    }

    [Fact]
    public void A_document_without_tables_gives_one_empty_worksheet()
    {
        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(new Element("Document", new Element("P", new Run("No tables here."))));

        XElement sheet = Assert.Single(package.Xml("xl/workbook.xml").Root!.Element(S + "sheets")!.Elements(S + "sheet"));
        Assert.Equal("Sheet1", (string?)sheet.Attribute("name"));
        Assert.Empty(package.Xml("xl/worksheets/sheet1.xml").Root!.Element(S + "sheetData")!.Elements());
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void One_worksheet_per_page_stacks_its_tables_with_an_empty_row_between()
    {
        (OfficePackage package, _) = Export(
            new Element(
                "Document",
                Table(Row(Cell("TD", "p1"))),
                TaggedSample.PageBreak,
                Table(Row(Cell("TD", "first")), Row(Cell("TD", "second"))),
                Table(Row(Cell("TD", "third")))),
            new XlsxSaveOptions().WithOneSheetPerTable(false));

        XElement[] sheets = [.. package.Xml("xl/workbook.xml").Root!.Element(S + "sheets")!.Elements(S + "sheet")];
        Assert.Equal(["Page 1", "Page 2"], sheets.Select(static sheet => (string)sheet.Attribute("name")!));
        Assert.Equal([("A1", "first"), ("A2", "second"), ("A4", "third")], Cells(package, 2));
        Assert.Null(package.Xml("xl/worksheets/sheet2.xml").Root!.Element(S + "sheetViews"));
    }

    [Fact]
    public void The_same_tree_gives_the_same_bytes_whatever_the_stream()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document", Table(Row(Cell("TH", "A")), Row(Cell("TD", "$1.50"))))));
        LayoutTree tree = document.ExtractLayout();
        var first = new MemoryStream();
        var second = new MemoryStream();
        var forward = new MemoryStream();

        tree.SaveXlsx(first);
        tree.SaveXlsx(second);
        using (var forwardOnly = new ForwardOnly(forward))
        {
            tree.SaveXlsx(forwardOnly);
        }

        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.Equal(first.ToArray(), forward.ToArray());
    }

    [Fact]
    public void Cell_text_past_Excel_limit_is_cut_and_reported()
    {
        string text = new('x', XlsxWriter.MaxCellText + 10);

        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(new Element("Document", Table(Row(Cell("TD", text)))));

        XElement cell = Assert.Single(package.Xml("xl/worksheets/sheet1.xml").Root!.Descendants(S + "c"));
        Assert.Equal(XlsxWriter.MaxCellText, cell.Element(S + "is")!.Value.Length);
        Assert.Equal(OfficeDiagnostics.LimitExceeded, Assert.Single(diagnostics).Code);
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    [InlineData(16_383, "XFD")]
    public void Columns_are_named_with_letters(int column, string name) => Assert.Equal(name, XlsxWriter.ColumnName(column));

    private static (OfficePackage Package, IReadOnlyList<Diagnostic> Diagnostics) Export(Element root, XlsxSaveOptions? options = null)
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(root));
        var stream = new MemoryStream();
        document.ExtractLayout().SaveXlsx(stream, options);
        return (new OfficePackage(stream.ToArray()), [.. document.Diagnostics.Where(static d => d.Code.StartsWith("Office", StringComparison.Ordinal))]);
    }

    private static (string Reference, string Text)[] Cells(OfficePackage package, int sheet) =>
        [.. package.Xml($"xl/worksheets/sheet{sheet}.xml").Root!.Descendants(S + "c")
            .Select(static cell => ((string)cell.Attribute("r")!, cell.Element(S + "is")?.Value ?? cell.Element(S + "v")!.Value))];

    private static (string? Value, string? Style) Number(XElement cell)
    {
        Assert.Null(cell.Attribute("t"));
        return ((string?)cell.Element(S + "v"), (string?)cell.Attribute("s"));
    }
}
