using System.Xml.Linq;
using Broadside.Diagnostics;
using Broadside.Layout;
using Broadside.Layout.Flow;
using Broadside.Tests.Layout;
using static Broadside.Office.Tests.OfficePackage;

namespace Broadside.Office.Tests;

/// <summary>
/// The layout tree written as a Word document (issue #674), read back part by part: one test per node kind, run formatting, links,
/// figures, page breaks, determinism and the diagnostics of lost content. ISO 32000-2 §14.8.4; ISO/IEC 29500-1 §17.
/// </summary>
public sealed class DocxWriterTests
{
    private static readonly string Jpeg = Path.Combine(AppContext.BaseDirectory, "Data", "rgb.jpg");

    [Fact]
    public void The_package_has_the_parts_content_types_and_relationships_Word_reads()
    {
        (OfficePackage package, _) = Export(new Element("Document", new Element("P", new Run("Text."))));

        Assert.Equal(
            ["[Content_Types].xml", "_rels/.rels", "word/document.xml", "word/_rels/document.xml.rels", "word/styles.xml", "word/numbering.xml"],
            package.PartNames);
        Dictionary<string, string> overrides = package.Overrides();
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", overrides["/word/document.xml"]);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml", overrides["/word/styles.xml"]);
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml", overrides["/word/numbering.xml"]);
        Assert.Equal("word/document.xml", package.Relationships("_rels/.rels")["rId1"].Target);
        Dictionary<string, (string Type, string Target, string? Mode)> relationships = package.Relationships("word/_rels/document.xml.rels");
        Assert.Equal("styles.xml", relationships["rId1"].Target);
        Assert.Equal("numbering.xml", relationships["rId2"].Target);
        string[] styles = [.. package.Xml("word/styles.xml").Root!.Elements(W + "style").Select(static style => (string)style.Attribute(W + "styleId")!)];
        Assert.Superset(new HashSet<string> { "Normal", "Title", "Heading1", "Heading6", "ListParagraph", "Caption", "Hyperlink", "TableGrid" }, styles.ToHashSet());
    }

    [Fact]
    public void Headings_take_their_heading_style_and_paragraphs_the_normal_style()
    {
        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(new Element(
            "Document",
            new Element("H1", new Run("Top")),
            new Element("P", new Run("First paragraph.")),
            new Element("H3", new Run("Third"))));

        Assert.Equal(
            [("Heading1", "Top"), (null, "First paragraph."), ("Heading3", "Third")],
            Paragraphs(package).Select(static p => (StyleOf(p), TextOf(p))));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Runs_carry_the_family_size_bold_and_italic_of_their_glyphs()
    {
        (OfficePackage package, _) = Export(new Element(
            "Document",
            new Element("P", new Run("Plain "), new Run("bold ", "F2"), new Run("italic ", "F3"), new Run("weight ", "F6"), new Run("angle", "F7"))));

        XElement paragraph = Assert.Single(Paragraphs(package));
        Assert.Equal("Plain bold italic weight angle", TextOf(paragraph));
        XElement[] runs = [.. paragraph.Elements(W + "r")];
        Assert.Equal(["Plain", " bold", " italic", " weight", " angle"], runs.Select(TextOf));
        Assert.All(runs, run => Assert.Equal("Helvetica", (string?)run.Element(W + "rPr")!.Element(W + "rFonts")!.Attribute(W + "ascii")));
        Assert.All(runs, run => Assert.Equal("20", (string?)run.Element(W + "rPr")!.Element(W + "sz")!.Attribute(W + "val")));
        Assert.Equal([false, true, false, true, false], runs.Select(static run => run.Element(W + "rPr")!.Element(W + "b") is not null));
        Assert.Equal([false, false, true, false, true], runs.Select(static run => run.Element(W + "rPr")!.Element(W + "i") is not null));
    }

    [Fact]
    public void A_numbered_list_is_numbered_by_Word_without_its_labels_and_a_nested_list_takes_the_next_level()
    {
        (OfficePackage package, _) = Export(new Element(
            "Document",
            new Element(
                "L",
                Item("1.", "First"),
                new Element("LI", new Element("Lbl", new Run("2.")), new Element("LBody", new Run("Second"), new Element(
                    "L",
                    Item("-", "Nested"))
                { Entries = "/A << /O /List /ListNumbering /Disc >>" })))
            { Entries = "/A << /O /List /ListNumbering /Decimal >>" }));

        XElement[] paragraphs = Paragraphs(package);
        Assert.Equal(["First", "Second", "Nested"], paragraphs.Select(TextOf));
        Assert.All(paragraphs, p => Assert.Equal("ListParagraph", StyleOf(p)));
        Assert.Equal([("0", "1"), ("0", "1"), ("1", "2")], paragraphs.Select(Numbering));
        XElement numbering = package.Xml("word/numbering.xml").Root!;
        Dictionary<string, string> abstracts = numbering.Elements(W + "num").ToDictionary(
            static num => (string)num.Attribute(W + "numId")!, static num => (string)num.Element(W + "abstractNumId")!.Attribute(W + "val")!);
        Assert.Equal("decimal", FormatOf(numbering, abstracts["1"]));
        Assert.Equal("bullet", FormatOf(numbering, abstracts["2"]));
    }

    [Fact]
    public void A_list_without_a_numbering_keeps_its_labels_as_text()
    {
        (OfficePackage package, _) = Export(new Element("Document", new Element("L", Item("a)", "Alpha"), Item("b)", "Beta"))));

        XElement[] paragraphs = Paragraphs(package);
        Assert.Equal(["a) Alpha", "b) Beta"], paragraphs.Select(TextOf));
        Assert.All(paragraphs, p => Assert.Null(p.Element(W + "pPr")!.Element(W + "numPr")));
        Assert.All(paragraphs, p => Assert.Equal("720", (string?)p.Element(W + "pPr")!.Element(W + "ind")!.Attribute(W + "left")));
    }

    [Fact]
    public void A_table_keeps_its_header_rows_and_spans_as_grid_spans_and_vertical_merges()
    {
        (OfficePackage package, _) = Export(new Element("Document", Table(
            Row(Cell("TH", "Name", "/A << /O /Table /RowSpan 2 >>"), Cell("TH", "Half", "/A << /O /Table /ColSpan 2 >>")),
            Row(Cell("TH", "Q1"), Cell("TH", "Q2")),
            Row(Cell("TH", "Alpha"), Cell("TD", "1"), Cell("TD", "2")))));

        XElement table = Assert.Single(Body(package).Elements(W + "tbl"));
        Assert.Equal("TableGrid", (string?)table.Element(W + "tblPr")!.Element(W + "tblStyle")!.Attribute(W + "val"));
        Assert.Equal(3, table.Element(W + "tblGrid")!.Elements(W + "gridCol").Count());
        XElement[] rows = [.. table.Elements(W + "tr")];
        Assert.Equal([true, true, false], rows.Select(static row => row.Element(W + "trPr")?.Element(W + "tblHeader") is not null));
        Assert.Equal(["Name", "Half"], rows[0].Elements(W + "tc").Select(TextOf));
        Assert.Equal("restart", (string?)rows[0].Elements(W + "tc").First().Element(W + "tcPr")!.Element(W + "vMerge")!.Attribute(W + "val"));
        Assert.Equal("2", (string?)rows[0].Elements(W + "tc").Last().Element(W + "tcPr")!.Element(W + "gridSpan")!.Attribute(W + "val"));
        Assert.Equal(["", "Q1", "Q2"], rows[1].Elements(W + "tc").Select(TextOf));
        XElement continued = rows[1].Elements(W + "tc").First().Element(W + "tcPr")!.Element(W + "vMerge")!;
        Assert.Null(continued.Attribute(W + "val"));
        Assert.Equal(["Alpha", "1", "2"], rows[2].Elements(W + "tc").Select(TextOf));
        Assert.All(table.Descendants(W + "tc"), cell => Assert.NotNull(cell.Element(W + "p")));
    }

    [Fact]
    public void A_web_link_becomes_a_hyperlink_with_an_external_relationship()
    {
        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(new Element(
            "Document",
            new Element("P", new Run("See "), new Element("Link", new Run("the site")) { LinkAction = "<< /S /URI /URI (https://example.com/a?b=1&c=2) >>" })));

        XElement paragraph = Assert.Single(Paragraphs(package));
        Assert.Equal("See the site", TextOf(paragraph));
        XElement hyperlink = Assert.Single(paragraph.Elements(W + "hyperlink"));
        Assert.Equal(" the site", TextOf(hyperlink));
        Assert.Equal("Hyperlink", (string?)hyperlink.Descendants(W + "rStyle").Single().Attribute(W + "val"));
        (string type, string target, string? mode) = package.Relationships("word/_rels/document.xml.rels")[(string)hyperlink.Attribute(R + "id")!];
        Assert.EndsWith("/hyperlink", type, StringComparison.Ordinal);
        Assert.Equal("https://example.com/a?b=1&c=2", target);
        Assert.Equal("External", mode);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_link_to_a_script_is_written_as_text_and_reported()
    {
        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(new Element(
            "Document",
            new Element("P", new Element("Link", new Run("Click")) { LinkAction = "<< /S /URI /URI (javascript:alert\\(1\\)) >>" })));

        XElement paragraph = Assert.Single(Paragraphs(package));
        Assert.Equal("Click", TextOf(paragraph));
        Assert.Empty(paragraph.Elements(W + "hyperlink"));
        Assert.DoesNotContain(package.Relationships("word/_rels/document.xml.rels").Values, static relationship => relationship.Type.EndsWith("/hyperlink", StringComparison.Ordinal));
        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(OfficeDiagnostics.LinkNotExported, diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("page 1", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_JPEG_figure_is_passed_through_as_a_picture_with_its_alternate_description()
    {
        byte[] pdf = Build(content => content.Image(ImageSource.FromFile(Jpeg), "A test photo"));
        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(pdf);

        XElement drawing = Assert.Single(Body(package).Descendants(W + "drawing"));
        Assert.Equal("A test photo", (string?)drawing.Descendants(Wp + "docPr").Single().Attribute("descr"));
        string id = (string)drawing.Descendants(A + "blip").Single().Attribute(R + "embed")!;
        (string type, string target, _) = package.Relationships("word/_rels/document.xml.rels")[id];
        Assert.EndsWith("/image", type, StringComparison.Ordinal);
        Assert.Equal("media/image1.jpeg", target);
        Assert.Equal(File.ReadAllBytes(Jpeg), package.Bytes("word/media/image1.jpeg"));
        Assert.True(long.Parse((string)drawing.Descendants(Wp + "extent").Single().Attribute("cx")!, System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_figure_that_is_not_one_JPEG_is_written_as_its_alternate_description_and_reported_unless_images_are_off()
    {
        byte[] pdf = Build(content => content.Drawing(Length.Points(100), Length.Points(50), "A red box", static (canvas, box) =>
        {
            canvas.Rectangle(box.Left, box.Bottom, box.Width, box.Height);
            canvas.Fill();
        }));

        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(pdf);
        (OfficePackage off, IReadOnlyList<Diagnostic> none) = Export(pdf, new DocxSaveOptions().WithImages(false));

        Assert.Empty(Body(package).Descendants(W + "drawing"));
        Assert.Contains("A red box", Paragraphs(package).Select(TextOf));
        Assert.Equal(OfficeDiagnostics.FigureNotExported, Assert.Single(diagnostics).Code);
        Assert.Contains("A red box", Paragraphs(off).Select(TextOf));
        Assert.Empty(none);
    }

    [Fact]
    public void Page_breaks_are_written_where_a_page_starts_only_when_asked()
    {
        var root = new Element("Document", new Element("P", new Run("One")), TaggedSample.PageBreak, new Element("P", new Run("Two")));

        (OfficePackage flowing, _) = Export(root);
        (OfficePackage paged, _) = Export(root, new DocxSaveOptions().WithPageBreaks(true));

        Assert.Empty(Body(flowing).Descendants(W + "br"));
        XElement[] blocks = [.. Body(paged).Elements(W + "p")];
        Assert.Equal(3, blocks.Length);
        Assert.Equal("page", (string?)Assert.Single(blocks[1].Descendants(W + "br")).Attribute(W + "type"));
        Assert.Equal(["One", "", "Two"], blocks.Select(TextOf));
    }

    [Fact]
    public void The_same_tree_gives_the_same_bytes_whatever_the_stream()
    {
        byte[] pdf = TaggedSample.Build(new Element(
            "Document",
            new Element("H1", new Run("Title")),
            new Element("L", Item("1.", "One")) { Entries = "/A << /O /List /ListNumbering /Decimal >>" },
            Table(Row(Cell("TH", "A"), Cell("TH", "B")), Row(Cell("TD", "1"), Cell("TD", "2")))));
        using PdfDocument document = PdfDocument.Open(pdf);
        LayoutTree tree = document.ExtractLayout();

        var first = new MemoryStream();
        var second = new MemoryStream();
        var forward = new MemoryStream();
        tree.SaveDocx(first);
        tree.SaveDocx(second);
        using (var forwardOnly = new ForwardOnly(forward))
        {
            tree.SaveDocx(forwardOnly);
        }

        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.Equal(first.ToArray(), forward.ToArray());
    }

    [Fact]
    public void An_empty_tree_writes_an_empty_body_and_reports_nothing()
    {
        (OfficePackage package, IReadOnlyList<Diagnostic> diagnostics) = Export(new Element("Document"));

        Assert.Equal([""], Body(package).Elements(W + "p").Select(TextOf));
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void A_strict_document_throws_the_first_loss_after_the_file_is_written()
    {
        byte[] pdf = TaggedSample.Build(new Element(
            "Document", new Element("P", new Element("Link", new Run("Click")) { LinkAction = "<< /S /URI /URI (file:///etc/passwd) >>" })));
        using PdfDocument document = PdfDocument.Open(pdf, new PdfOptions().UseStrict());
        var stream = new MemoryStream();

        DiagnosticException exception = Assert.Throws<DiagnosticException>(() => document.SaveDocx(stream));

        Assert.Equal(OfficeDiagnostics.LinkNotExported, exception.Diagnostic.Code);
        Assert.Equal("Click", TextOf(Assert.Single(Paragraphs(new OfficePackage(stream.ToArray())))));
    }

    [Fact]
    public void Characters_XML_cannot_carry_are_replaced()
    {
        int replaced = 0;

        string clean = XmlText.Clean("a\u0001b\uD800c\U0001F600￾", ref replaced);

        Assert.Equal("a�b�c\U0001F600�", clean);
        Assert.Equal(3, replaced);
    }

    [Fact]
    public void Null_arguments_and_a_read_only_stream_are_refused()
    {
        using PdfDocument document = PdfDocument.Open(TaggedSample.Build(new Element("Document")));
        LayoutTree tree = document.ExtractLayout();

        Assert.Throws<ArgumentNullException>(() => tree.SaveDocx(null!));
        Assert.Throws<ArgumentException>(() => tree.SaveDocx(new MemoryStream([], writable: false)));
    }

    internal static Element Item(string label, string body) => new("LI", new Element("Lbl", new Run(label)), new Element("LBody", new Run(body)));

    internal static Element Table(params Element[] rows) => new("Table", rows);

    internal static Element Row(params Element[] cells) => new("TR", cells);

    internal static Element Cell(string type, string text, string entries = "") => new(type, new Run(text)) { Entries = entries };

    private static (OfficePackage Package, IReadOnlyList<Diagnostic> Diagnostics) Export(Element root, DocxSaveOptions? options = null) =>
        Export(TaggedSample.Build(root), options);

    private static (OfficePackage Package, IReadOnlyList<Diagnostic> Diagnostics) Export(byte[] pdf, DocxSaveOptions? options = null)
    {
        using PdfDocument document = PdfDocument.Open(pdf);
        var stream = new MemoryStream();
        document.ExtractLayout().SaveDocx(stream, options);
        return (new OfficePackage(stream.ToArray()), [.. document.Diagnostics.Where(static d => d.Code.StartsWith("Office", StringComparison.Ordinal))]);
    }

    private static byte[] Build(Action<ContainerBuilder> content)
    {
        using PdfDocument built = PdfDocument.Create(doc => doc.Content(content));
        var stream = new MemoryStream();
        built.Save(stream);
        return stream.ToArray();
    }

    private static XElement Body(OfficePackage package) => package.Xml("word/document.xml").Root!.Element(W + "body")!;

    private static XElement[] Paragraphs(OfficePackage package) => [.. Body(package).Elements(W + "p").Where(static p => TextOf(p).Length > 0)];

    private static string TextOf(XElement element) => string.Concat(element.Descendants(W + "t").Select(static t => t.Value));

    private static string? StyleOf(XElement paragraph) => (string?)paragraph.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val");

    private static (string? Level, string? Id) Numbering(XElement paragraph)
    {
        XElement? numbering = paragraph.Element(W + "pPr")?.Element(W + "numPr");
        return ((string?)numbering?.Element(W + "ilvl")?.Attribute(W + "val"), (string?)numbering?.Element(W + "numId")?.Attribute(W + "val"));
    }

    private static string? FormatOf(XElement numbering, string abstractId) =>
        (string?)numbering.Elements(W + "abstractNum").Single(element => (string?)element.Attribute(W + "abstractNumId") == abstractId)
            .Elements(W + "lvl").First().Element(W + "numFmt")!.Attribute(W + "val");
}
