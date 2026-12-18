using Broadside.Tests.Writing;
using Broadside.TestSupport;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>A converted document with headings, a list, a table, a link and a figure passes veraPDF's PDF/UA-2 profile (ISO 14289-2).</summary>
[Trait("Category", "VeraPdf")]
public sealed class PdfUATests
{
    [Fact]
    public void A_converted_document_conforms_to_PDF_UA_2()
    {
        var package = new DocxPackageBuilder();
        string image = package.AddImage(PngSamples.Rgb(16, 8, alpha: false, interlaced: false));
        string link = package.AddHyperlink("https://example.com/");
        package.Body = P("Report", "Heading1") + P("An introduction.") + P("Details", "Heading2") +
            Item("First point", 1) + Item("Second point", 1) +
            "<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"4000\"/><w:gridCol w:w=\"4000\"/></w:tblGrid>" +
            "<w:tr><w:trPr><w:tblHeader/></w:trPr><w:tc>" + P("Name") + "</w:tc><w:tc>" + P("Value") + "</w:tc></w:tr><w:tr><w:tc>" + P("Alpha") + "</w:tc><w:tc>" + P("1") + "</w:tc></w:tr></w:tbl>" +
            $"<w:p><w:hyperlink r:id=\"{link}\">{R("A link")}</w:hyperlink></w:p>" +
            "<w:p>" + Picture(image, 144, 72, "A chart") + "</w:p>";
        using PdfDocument pdf = Docx.Convert(package, new DocxOptions().WithPdfUAConformance(PdfUAConformance.PdfUA2));

        Assert.Empty(VeraPdf.FailedRules(Docx.Saved(pdf), "ua2"));
    }
}
