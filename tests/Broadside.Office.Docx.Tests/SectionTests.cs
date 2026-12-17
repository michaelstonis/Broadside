using Broadside.Diagnostics;
using Broadside.Structure;
using Broadside.TestSupport;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>
/// Sections (ISO/IEC 29500-1 §17.6): page size, orientation and margins, headers and footers with page fields (§17.10, §17.16.5),
/// pictures (§20.4) and the document's title and language.
/// </summary>
public sealed class SectionTests
{
    private static string Section(string inner = "", int width = 12240, int height = 15840) =>
        $"<w:sectPr>{inner}<w:pgSz w:w=\"{width}\" w:h=\"{height}\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>";

    [Fact]
    public void Page_size_comes_from_each_section()
    {
        string body = P("Portrait letter") + $"<w:p><w:pPr>{Section()}</w:pPr></w:p>" + P("Landscape A4") + Section(width: 16838, height: 11906);
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        Assert.Equal(2, pdf.Pages.Count);
        Assert.Equal(612, pdf.Pages[0].MediaBox.Width, 1);
        Assert.Equal(792, pdf.Pages[0].MediaBox.Height, 1);
        Assert.Equal(841.9, pdf.Pages[1].MediaBox.Width, 1);
        Assert.Equal(595.3, pdf.Pages[1].MediaBox.Height, 1);
    }

    [Fact]
    public void A_continuous_section_break_starts_a_new_page_and_is_reported()
    {
        string body = P("First") + $"<w:p><w:pPr>{Section()}</w:pPr></w:p>" + P("Second") + Section("<w:type w:val=\"continuous\"/>");
        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Body = body });

        Assert.True(Docx.Has(pdf, DocxDiagnostics.DocxSectionBreakApproximated));
    }

    [Fact]
    public void Headers_and_footers_show_page_numbers_on_every_page()
    {
        var package = new DocxPackageBuilder();
        string header = package.AddHeaderFooter("header", "<w:p><w:pPr><w:jc w:val=\"right\"/></w:pPr>" + R("Quarterly report") + "</w:p>");
        string footer = package.AddHeaderFooter("footer",
            "<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr>" + R("Page ") +
            "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> PAGE </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" +
            R(" of ") + "<w:fldSimple w:instr=\" NUMPAGES \"><w:r><w:t>1</w:t></w:r></w:fldSimple></w:p>");
        package.Body = P("One") + "<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>" + P("Two") +
            Section($"<w:headerReference w:type=\"default\" r:id=\"{header}\"/><w:footerReference w:type=\"default\" r:id=\"{footer}\"/>");
        using PdfDocument pdf = Docx.Open(package);

        Assert.Equal(2, pdf.Pages.Count);
        for (int index = 0; index < 2; index++)
        {
            string text = pdf.Pages[index].ExtractText().PlainText;
            Assert.Contains("Quarterly report", text, StringComparison.Ordinal);
            Assert.Contains($"Page {index + 1} of 2", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_title_page_uses_its_first_page_header()
    {
        var package = new DocxPackageBuilder();
        string first = package.AddHeaderFooter("header", P("Cover header"));
        string rest = package.AddHeaderFooter("header", P("Running header"));
        package.Body = P("Cover") + "<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>" + P("Body") +
            Section($"<w:headerReference w:type=\"first\" r:id=\"{first}\"/><w:headerReference w:type=\"default\" r:id=\"{rest}\"/><w:titlePg/>");
        using PdfDocument pdf = Docx.Open(package);

        Assert.Contains("Cover header", pdf.Pages[0].ExtractText().PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain("Running header", pdf.Pages[0].ExtractText().PlainText, StringComparison.Ordinal);
        Assert.Contains("Running header", pdf.Pages[1].ExtractText().PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Body_fields_show_their_cached_result()
    {
        string body = "<w:p>" + R("Updated ") + "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText> DATE \\@ \"MMMM d, yyyy\" </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r>" + R("March 3, 2026") + "<w:r><w:fldChar w:fldCharType=\"end\"/></w:r></w:p>";
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = body });

        string text = Docx.Text(pdf);
        Assert.Contains("Updated March 3, 2026", text, StringComparison.Ordinal);
        Assert.DoesNotContain("DATE", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Pictures_become_figures_with_their_alternate_text()
    {
        var package = new DocxPackageBuilder();
        string image = package.AddImage(PngSamples.Rgb(16, 8, alpha: false, interlaced: false));
        package.Body = "<w:p>" + Picture(image, 144, 72, "Sales by region") + "</w:p>" + "<w:p>" + Picture(image, 72, 36, null, decorative: true) + "</w:p>" + "<w:p>" + Picture(image, 72, 36, null) + "</w:p>";
        using PdfDocument converted = Docx.Convert(package);
        using PdfDocument pdf = Docx.Reopen(converted);

        PdfStructureElement figure = Assert.Single(Docx.Elements(pdf), static e => e.StructureType?.Value == "Figure");
        Assert.Equal("Sales by region", figure.AlternateDescription);
        Diagnostic missing = Assert.Single(converted.Diagnostics, static d => d.Code == "DocxImageAlternateTextMissing");
        Assert.Equal(DiagnosticSeverity.Warning, missing.Severity);
    }

    [Fact]
    public void Floating_pictures_are_placed_inline_and_reported()
    {
        var package = new DocxPackageBuilder();
        string image = package.AddImage(PngSamples.Rgb(8, 8, alpha: false, interlaced: false));
        package.Body = "<w:p>" + Picture(image, 72, 72, "Logo", anchored: true) + R("Text beside") + "</w:p>";
        using PdfDocument pdf = Docx.Convert(package);

        Assert.True(Docx.Has(pdf, DocxDiagnostics.DocxFloatPlacedInline));
        using PdfDocument reopened = Docx.Reopen(pdf);
        Assert.Contains("Figure", Docx.Types(reopened));
    }

    [Fact]
    public void A_picture_that_is_not_an_image_is_reported()
    {
        var package = new DocxPackageBuilder();
        string image = package.AddImage("not an image"u8.ToArray());
        package.Body = "<w:p>" + Picture(image, 72, 72, "Broken") + "</w:p>" + P("After");
        using PdfDocument pdf = Docx.Convert(package);

        Assert.True(Docx.Has(pdf, DocxDiagnostics.DocxImageNotDecoded));
    }

    [Fact]
    public void Title_and_language_come_from_the_core_properties_and_the_output_is_tagged()
    {
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Title = "Annual Report", Language = "de-DE", Body = P("Inhalt") });

        Assert.Equal("Annual Report", pdf.Information?.Title);
        Assert.Equal("de-DE", pdf.Language);
        Assert.NotNull(pdf.StructureTree);
    }

    [Fact]
    public void Without_a_title_the_first_heading_is_used_and_reported()
    {
        using PdfDocument converted = Docx.Convert(new DocxPackageBuilder { Title = null, Body = P("Findings", "Heading1") + P("Text.") });
        using PdfDocument pdf = Docx.Reopen(converted);

        Assert.Equal("Findings", pdf.Information?.Title);
        Assert.True(Docx.Has(converted, DocxDiagnostics.DocxTitleMissing));
    }

    [Fact]
    public void Tagging_can_be_turned_off()
    {
        using PdfDocument pdf = Docx.Open(new DocxPackageBuilder { Body = P("Plain") }, new DocxOptions().WithTagging(false));

        Assert.Null(pdf.StructureTree);
        Assert.Contains("Plain", Docx.Text(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Converting_from_a_path_matches_converting_from_a_stream()
    {
        string path = Path.Combine(Path.GetTempPath(), $"broadside-{Guid.NewGuid():N}.docx");
        File.WriteAllBytes(path, new DocxPackageBuilder { Body = P("From a file") }.Build());
        try
        {
            using PdfDocument converted = DocxConverter.Create(path);
            using PdfDocument pdf = Docx.Reopen(converted);
            Assert.Contains("From a file", Docx.Text(pdf), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
