using Broadside.Diagnostics;
using Broadside.Structure;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>Paragraphs, runs, breaks, hyperlinks and bookmarks (ISO/IEC 29500-1 §17.3, §17.16.22, §17.13.6).</summary>
public sealed class ParagraphTests
{
    [Fact]
    public void Headings_by_outline_level_or_built_in_name_become_H1_to_H6()
    {
        string body = P("Report", "Heading1") + P("Intro text.") + P("Background", "Heading2") + P("Detail", "Heading3") + P("More text.");
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        string[] types = Docx.Types(pdf);
        Assert.Contains("H1", types);
        Assert.Contains("H2", types);
        Assert.Contains("H3", types);
        PdfStructureElement h2 = Assert.Single(Docx.Elements(pdf), static e => e.StructureType?.Value == "H2");
        Assert.Equal("Background", Docx.Text(pdf, h2));
    }

    [Fact]
    public void Alignment_spacing_and_breaks_are_laid_out()
    {
        string body = "<w:p><w:pPr><w:jc w:val=\"right\"/></w:pPr>" + R("Right aligned") + "</w:p>" +
            "<w:p>" + R("Line one") + "<w:r><w:br/></w:r>" + R("Line two") + "</w:p>" +
            "<w:p>" + R("Before break") + "<w:r><w:br w:type=\"page\"/></w:r>" + R("After break") + "</w:p>";
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        Assert.Equal(2, pdf.Pages.Count);
        string first = pdf.Pages[0].ExtractText().PlainText;
        Assert.Contains("Line one", first, StringComparison.Ordinal);
        Assert.Contains("Before break", first, StringComparison.Ordinal);
        Assert.Contains("After break", pdf.Pages[1].ExtractText().PlainText, StringComparison.Ordinal);
        Text.TextGlyph right = StyleResolutionTests.FirstGlyph(pdf, "R");
        Assert.True(right.Origin.X > 300, $"Right-aligned text starts at {right.Origin.X}.");
    }

    [Fact]
    public void Page_break_before_starts_a_new_page()
    {
        string body = P("First page") + "<w:p><w:pPr><w:pageBreakBefore/></w:pPr>" + R("Second page") + "</w:p>";
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        Assert.Equal(2, pdf.Pages.Count);
    }

    [Fact]
    public void External_hyperlinks_become_link_annotations_and_other_schemes_are_dropped()
    {
        var package = new DocxPackageBuilder();
        string web = package.AddHyperlink("https://example.com/terms");
        string script = package.AddHyperlink("javascript:alert(1)");
        package.Body = $"<w:p><w:hyperlink r:id=\"{web}\">{R("terms", "<w:rStyle w:val=\"Hyperlink\"/>")}</w:hyperlink>{R(" and ")}<w:hyperlink r:id=\"{script}\">{R("script")}</w:hyperlink></w:p>";
        using PdfDocument converted = Docx.Convert(package);
        using PdfDocument pdf = Docx.Reopen(converted);

        Assert.Contains(pdf.Pages[0].Annotations, static a => a is Annotations.PdfLinkAnnotation);
        Assert.Single(pdf.Pages[0].Annotations.OfType<Annotations.PdfLinkAnnotation>());
        Assert.Contains("Link", Docx.Types(pdf));
        Assert.Contains("script", Docx.Text(pdf), StringComparison.Ordinal);
        Assert.True(Docx.Has(converted, DocxDiagnostics.DocxLinkDropped));
    }

    [Fact]
    public void Internal_hyperlinks_go_to_bookmarks()
    {
        string body = $"<w:p><w:hyperlink w:anchor=\"target\">{R("Go to the target")}</w:hyperlink></w:p>" +
            "<w:p><w:r><w:br w:type=\"page\"/></w:r></w:p>" +
            $"<w:p><w:bookmarkStart w:id=\"0\" w:name=\"target\"/>{R("The target")}<w:bookmarkEnd w:id=\"0\"/></w:p>" +
            $"<w:p><w:hyperlink w:anchor=\"missing\">{R("Nowhere")}</w:hyperlink></w:p>";
        using PdfDocument converted = Docx.Convert(new DocxPackageBuilder { Body = body });
        using PdfDocument pdf = Docx.Reopen(converted);

        Assert.Single(pdf.Pages[0].Annotations.OfType<Annotations.PdfLinkAnnotation>());
        Diagnostic dropped = Assert.Single(converted.Diagnostics, static d => d.Code == "DocxLinkDropped");
        Assert.Contains("missing", dropped.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tracked_changes_are_shown_accepted_and_comments_dropped()
    {
        string body = "<w:p>" + R("Kept ") +
            "<w:ins w:id=\"1\" w:author=\"A\">" + R("inserted ") + "</w:ins>" +
            "<w:del w:id=\"2\" w:author=\"A\"><w:r><w:delText>deleted </w:delText></w:r></w:del>" +
            "<w:commentRangeStart w:id=\"3\"/>" + R("commented") + "<w:commentRangeEnd w:id=\"3\"/><w:r><w:commentReference w:id=\"3\"/></w:r></w:p>";
        using PdfDocument converted = Docx.Convert(new DocxPackageBuilder { Body = body });
        using PdfDocument pdf = Docx.Reopen(converted);

        string text = Docx.Text(pdf);
        Assert.Contains("Kept inserted commented", text, StringComparison.Ordinal);
        Assert.DoesNotContain("deleted", text, StringComparison.Ordinal);
        Assert.True(Docx.Has(converted, DocxDiagnostics.DocxTrackedChangesAccepted));
        Assert.True(Docx.Has(converted, DocxDiagnostics.DocxCommentsDropped));
        Assert.All(converted.Diagnostics.Where(static d => d.Code.StartsWith("Docx", StringComparison.Ordinal)), static d => Assert.Equal(DiagnosticSeverity.Information, d.Severity));
    }

    [Fact]
    public void Content_controls_and_custom_xml_show_their_content()
    {
        string body = "<w:sdt><w:sdtPr><w:alias w:val=\"Name\"/></w:sdtPr><w:sdtContent>" + P("Inside a block control") + "</w:sdtContent></w:sdt>" +
            "<w:p><w:sdt><w:sdtContent>" + R("inline control") + "</w:sdtContent></w:sdt><w:smartTag w:element=\"x\">" + R(" smart tag") + "</w:smartTag></w:p>";
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        string text = Docx.Text(pdf);
        Assert.Contains("Inside a block control", text, StringComparison.Ordinal);
        Assert.Contains("inline control smart tag", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Unsupported_content_is_reported_by_element_and_left_out()
    {
        string body = "<w:p>" + R("Before") + "<w:r><w:footnoteReference w:id=\"1\"/></w:r><w:r><w:pict/></w:r><m:oMath><m:r><m:t>x</m:t></m:r></m:oMath>" + R(" after") + "</w:p>";
        using PdfDocument converted = Docx.Convert(new DocxPackageBuilder { Body = body });

        Assert.True(Docx.Has(converted, DocxDiagnostics.DocxNotesDropped));
        string[] dropped = [.. converted.Diagnostics.Where(static d => d.Code == "DocxContentDropped").Select(static d => d.Message)];
        Assert.Contains(dropped, static m => m.Contains("w:pict", StringComparison.Ordinal));
        Assert.Contains(dropped, static m => m.Contains("m:oMath", StringComparison.Ordinal));
        using PdfDocument pdf = Docx.Reopen(converted);
        Assert.Contains("Before after", Docx.Text(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_paragraphs_are_space_not_structure()
    {
        string body = P("One") + "<w:p/><w:p/>" + P("Two");
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        Assert.Equal(2, Docx.Types(pdf).Count(static t => t == "P"));
    }
}
