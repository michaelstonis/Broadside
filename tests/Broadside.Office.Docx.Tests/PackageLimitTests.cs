using System.IO.Compression;
using System.Text;
using Broadside.Diagnostics;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>
/// Untrusted input (issue #655): the package, inflated bytes, part count, XML depth and element count are bounded, DTDs are refused
/// and nothing outside the package is fetched (ISO/IEC 29500-2 §9.1, §9.3).
/// </summary>
public sealed class PackageLimitTests
{
    [Fact]
    public void Input_that_is_not_a_package_throws_InvalidDataException()
    {
        Assert.Throws<InvalidDataException>(() => DocxConverter.Create(new MemoryStream("%PDF-1.7 not a package"u8.ToArray())));
        Assert.Throws<InvalidDataException>(() => DocxConverter.Create(new MemoryStream([])));
    }

    [Fact]
    public void A_legacy_or_encrypted_document_throws_NotSupportedException()
    {
        byte[] ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504]];
        Assert.Throws<NotSupportedException>(() => DocxConverter.Create(new MemoryStream(ole)));
    }

    [Fact]
    public void A_package_without_a_main_document_throws_InvalidDataException()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream entry = zip.CreateEntry("xl/workbook.xml").Open();
            entry.Write("<workbook/>"u8);
        }

        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => DocxConverter.Create(stream));
    }

    [Fact]
    public void A_package_larger_than_the_bound_throws_before_it_is_read()
    {
        byte[] package = new DocxPackageBuilder { Body = P("Small") }.Build();
        DocxOptions options = new DocxOptions().WithMaxPackageSize(package.Length - 1);

        Assert.Throws<InvalidDataException>(() => DocxConverter.Create(new MemoryStream(package), options));
        Assert.Throws<InvalidDataException>(() => DocxConverter.Create(new NonSeekableStream(package), options));
        using PdfDocument fits = DocxConverter.Create(new NonSeekableStream(package), new DocxOptions().WithMaxPackageSize(package.Length));
    }

    [Fact]
    public void A_part_that_inflates_past_its_bound_is_skipped_and_reported()
    {
        // 8 MiB of spaces in the styles part compresses to a few KiB: a small zip bomb.
        var package = new DocxPackageBuilder { Body = P("Still converted"), Styles = DefaultStyles + new string(' ', 8 << 20) };
        using PdfDocument pdf = Docx.Convert(package, new DocxOptions().WithMaxPartSize(1 << 20));

        Diagnostic limit = Assert.Single(pdf.Diagnostics, static d => d.Code == "DocxLimitExceeded");
        Assert.Contains("styles.xml", limit.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticSeverity.Error, limit.Severity);
        using PdfDocument reopened = Docx.Reopen(pdf);
        Assert.Contains("Still converted", Docx.Text(reopened), StringComparison.Ordinal);
    }

    [Fact]
    public void Inflating_past_the_package_bound_stops_reading()
    {
        var package = new DocxPackageBuilder { Body = P("Body"), Styles = DefaultStyles + new string(' ', 2 << 20) };
        DocxOptions options = new DocxOptions().WithMaxExpandedSize(1 << 20);

        Exception? thrown = Record.Exception(() => Docx.Convert(package, options).Dispose());
        if (thrown is null)
        {
            using PdfDocument pdf = Docx.Convert(package, options);
            Assert.Contains(pdf.Diagnostics, static d => d.Code == "DocxLimitExceeded" && d.Message.Contains("inflate", StringComparison.Ordinal));
        }
        else
        {
            Assert.IsType<InvalidDataException>(thrown);
        }
    }

    [Fact]
    public void Parts_past_the_count_bound_are_not_read()
    {
        var package = new DocxPackageBuilder { Body = P("Body") };
        for (int index = 0; index < 40; index++)
        {
            package.AddPart($"customXml/item{index}.xml", "<x/>"u8.ToArray());
        }

        using PdfDocument pdf = Docx.Convert(package, new DocxOptions().WithMaxPartCount(20));
        Assert.Contains(pdf.Diagnostics, static d => d.Code == "DocxLimitExceeded" && d.Message.Contains("20", StringComparison.Ordinal));
    }

    [Fact]
    public void A_document_type_declaration_is_refused_and_no_entity_is_expanded()
    {
        var package = new DocxPackageBuilder { Body = P("Body") };
        package.Styles = null;
        package.AddRelationship("rIdStyles", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml", external: false);
        package.AddPart("word/styles.xml", Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><!DOCTYPE lol [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"><!ENTITY ext SYSTEM \"file:///etc/passwd\">]>" +
            $"<w:styles {Namespaces}><w:style w:type=\"paragraph\" w:styleId=\"X\"><w:name w:val=\"&b;&ext;\"/></w:style></w:styles>"));
        using PdfDocument pdf = Docx.Convert(package);

        Diagnostic malformed = Assert.Single(pdf.Diagnostics, static d => d.Code == "DocxPartMalformed");
        Assert.Contains("styles.xml", malformed.Message, StringComparison.Ordinal);
        using PdfDocument reopened = Docx.Reopen(pdf);
        Assert.Contains("Body", Docx.Text(reopened), StringComparison.Ordinal);
    }

    [Fact]
    public void Nesting_past_the_depth_bound_is_skipped_and_reported_once()
    {
        var body = new StringBuilder();
        for (int index = 0; index < 40; index++)
        {
            body.Append("<w:sdt><w:sdtContent>");
        }

        body.Append(P("Too deep"));
        for (int index = 0; index < 40; index++)
        {
            body.Append("</w:sdtContent></w:sdt>");
        }

        body.Append(P("Shallow"));
        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Body = body.ToString() }, new DocxOptions().WithMaxXmlDepth(32));

        Assert.Single(pdf.Diagnostics, static d => d.Code == "DocxLimitExceeded");
        using PdfDocument reopened = Docx.Reopen(pdf);
        string text = Docx.Text(reopened);
        Assert.Contains("Shallow", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Too deep", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_element_budget_stops_reading_and_keeps_what_was_read()
    {
        var body = new StringBuilder();
        for (int index = 0; index < 400; index++)
        {
            body.Append(P($"Paragraph {index}"));
        }

        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Body = body.ToString() }, new DocxOptions().WithMaxElementCount(300));

        Assert.Contains(pdf.Diagnostics, static d => d.Code == "DocxLimitExceeded" && d.Severity == DiagnosticSeverity.Error);
        using PdfDocument reopened = Docx.Reopen(pdf);
        string text = Docx.Text(reopened);
        Assert.Contains("Paragraph 0", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Paragraph 399", text, StringComparison.Ordinal);
    }

    [Fact]
    public void External_pictures_are_never_fetched()
    {
        var package = new DocxPackageBuilder();
        package.AddRelationship("rIdExt", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", "http://127.0.0.1:9/picture.png", external: true);
        package.Body = P("Before") + "<w:p>" + Picture("rIdExt", 100, 100, "Remote").Replace("r:embed=", "r:link=", StringComparison.Ordinal) + "</w:p>";
        using PdfDocument pdf = Docx.Convert(package);

        Assert.True(Docx.Has(pdf, DocxDiagnostics.DocxImageNotDecoded));
        using PdfDocument reopened = Docx.Reopen(pdf);
        Assert.DoesNotContain("Figure", Docx.Types(reopened));
    }

    [Fact]
    public void Strict_mode_throws_on_the_first_warning()
    {
        DocxOptions options = new DocxOptions().WithPdfOptions(new PdfOptions().UseStrict());
        var package = new DocxPackageBuilder { Body = P("Orphan", "NoSuchStyle") };

        Assert.Throws<DiagnosticException>(() => Docx.Convert(package, options));
        using PdfDocument clean = Docx.Convert(new DocxPackageBuilder { Body = P("Clean") }, options);
    }

    [Fact]
    public void Option_bounds_must_be_positive()
    {
        var options = new DocxOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaxPackageSize(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => options.WithMaxXmlDepth(-1));
        Assert.Equal(DocxOptions.DefaultMaxPartCount, options.WithMaxPartSize(5).MaxPartCount);
        Assert.Equal(5, options.WithMaxPartSize(5).MaxPartSize);
        Assert.Equal(DocxOptions.DefaultMaxPartSize, options.MaxPartSize);
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
