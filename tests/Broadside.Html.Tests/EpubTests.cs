using Broadside.Annotations;
using Broadside.Diagnostics;
using Broadside.Html.Epub;
using Broadside.Structure;
using Broadside.TestSupport;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>EPUB 2 and EPUB 3 to tagged PDF (issue #841): the container, the package document, navigation, resources and the bounds.</summary>
public sealed class EpubTests
{
    private static PdfDocument Convert(EpubBuilder epub, EpubOptions? options = null, bool ua = false)
    {
        using var stream = new MemoryStream(epub.Build());
        return EpubConverter.Create(stream, options, ua ? doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2) : null);
    }

    private static string[] Subjects(PdfDocument document, DiagnosticCode code) =>
        [.. document.Diagnostics.Where(d => d.Kind == code).Select(static d => d.Message)];

    private static string OutlineShape(IEnumerable<PdfOutlineItem> items) =>
        string.Join(",", items.Select(item => item.Children.Count == 0 ? item.Title : $"{item.Title}({OutlineShape(item.Children)})"));

    [Fact]
    public void An_EPUB_3_publication_is_laid_out_in_spine_order_with_each_content_document_on_new_pages()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3());

        Assert.Equal(2, document.Pages.Count);
        string first = document.Pages[0].ExtractText().PlainText;
        string second = document.Pages[1].ExtractText().PlainText;
        Assert.StartsWith("Chapter One", first.Trim(), StringComparison.Ordinal);
        Assert.Contains("An empty anchor follows: and the text goes on.", first, StringComparison.Ordinal);
        Assert.StartsWith("Chapter Two", second.Trim(), StringComparison.Ordinal);
        Assert.DoesNotContain("Contents", first + second, StringComparison.Ordinal);
        Assert.DoesNotContain(document.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void The_package_metadata_becomes_the_document_information_and_language()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3());

        Assert.Equal("A Minimal Book", document.Properties.Title);
        Assert.Equal("Ada Writer, Bo Editor", document.Properties.Author);
        Assert.Equal("Testing, EPUB", document.Properties.Keywords);
        Assert.Equal("Headings and a table of contents; the image has alternate text.", document.Properties.Subject);
        Assert.Equal("en-US", document.Language);
    }

    [Fact]
    public void The_navigation_document_becomes_the_outline_with_structure_destinations()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3());

        Assert.Equal("Chapter One,Chapter Two(A Later Section)", OutlineShape(document.Outline!.Items));
        foreach (PdfOutlineItem item in document.Outline.Items.Concat(document.Outline.Items[1].Children))
        {
            var action = Assert.IsType<PdfGoToAction>(item.Action);
            Assert.NotNull(action.StructureDestination);
        }

        PdfOutlineItem later = document.Outline.Items[1].Children[0];
        Assert.Same(document.Pages[1].Dictionary, ((PdfGoToAction)later.Action!).StructureDestination!.Page?.Dictionary);
    }

    [Fact]
    public void Links_between_content_documents_go_to_named_destinations_and_external_links_stay_external()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3());

        Assert.NotNull(document.GetNamedDestination("OEBPS/text/chapter2.xhtml#later"));
        Assert.NotNull(document.GetNamedDestination("OEBPS/text/chapter 1.xhtml"));
        PdfLinkAnnotation[] links = [.. document.Pages.SelectMany(static p => p.Annotations).OfType<PdfLinkAnnotation>()];
        Assert.Equal(3, links.Length);
        Assert.Contains(links, static link => link.Action is PdfUriAction { Uri: "https://example.com/" });
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.AnchorNotFound);
    }

    [Fact]
    public void A_content_document_with_named_pages_lays_out_one_section_per_page_type_and_keeps_its_anchors()
    {
        EpubBuilder epub = EpubSamples.Epub3(
            extraManifest: """<item id="ch3" href="text/chapter3.xhtml" media-type="application/xhtml+xml"/>""",
            extraSpine: """<itemref idref="ch3"/>""")
            .Add("OEBPS/text/chapter3.xhtml", EpubSamples.Xhtml("Chapter Three", """
                <h1>Chapter Three</h1>
                <p>Before the wide page.</p>
                <aside id="wide"><p>On the wide page.</p></aside>
                <p>After the wide page.</p>
                """, "<style>@page wide { size: 600pt 300pt } aside { page: wide }</style>"));

        using PdfDocument document = Convert(epub);

        Assert.Equal(5, document.Pages.Count);
        Assert.Equal(2, document.GetNamedDestination("OEBPS/text/chapter3.xhtml")?.PageIndex);
        Assert.Equal(3, document.GetNamedDestination("OEBPS/text/chapter3.xhtml#wide")?.PageIndex);
        Assert.Equal(600, document.Pages[3].MediaBox.Width, 3);
        Assert.Contains("On the wide page.", document.Pages[3].ExtractText().PlainText, StringComparison.Ordinal);
        Assert.Contains("After the wide page.", document.Pages[4].ExtractText().PlainText, StringComparison.Ordinal);
        Assert.NotNull(document.GetNamedDestination("OEBPS/text/chapter2.xhtml#later"));
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == LayoutDiagnostics.AnchorNotFound);
    }

    [Fact]
    public void Style_sheets_and_images_resolve_inside_the_container()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3());

        Assert.Empty(Subjects(document, LayoutDiagnostics.HtmlResourceNotLoaded));
        PdfStructureElement figure = Descendants(document.StructureTree!.Children[0]).First(static e => e.StructureType?.Value == "Figure");
        Assert.Equal("A red pixel", figure.AlternateDescription);
    }

    [Fact]
    public void An_EPUB_2_publication_reads_its_NCX_and_content_documents_with_HTML_named_entities()
    {
        using PdfDocument document = Convert(EpubSamples.Epub2());

        Assert.Equal("Part One(Details),Part Two", OutlineShape(document.Outline!.Items));
        Assert.Contains("Café crème.", document.Pages[0].ExtractText().PlainText, StringComparison.Ordinal);
        Assert.Equal("fr", document.Language);
        Assert.Equal("An Older Book", document.Properties.Title);
        Assert.Equal("Cy Author", document.Properties.Author);
        Assert.Equal("A book in the EPUB 2 format.", document.Properties.Subject);
        Assert.DoesNotContain(document.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Without_navigation_the_outline_comes_from_the_headings()
    {
        using var stream = new MemoryStream(new EpubBuilder()
            .Add("META-INF/container.xml", EpubSamples.ContainerXml("p.opf"))
            .Add("p.opf", """
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="u"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="u">x</dc:identifier><dc:title>T</dc:title><dc:language>en</dc:language></metadata>
                <manifest><item id="a" href="a.xhtml" media-type="application/xhtml+xml"/></manifest><spine><itemref idref="a"/></spine></package>
                """)
            .Add("a.xhtml", EpubSamples.Xhtml("A", "<h1>Heading</h1><p>Text.</p>"))
            .Build());

        using PdfDocument document = EpubConverter.Create(stream);

        Assert.Equal("Heading", OutlineShape(document.Outline!.Items));
    }

    [Fact]
    public void An_EPUB_3_publication_saves_as_PDF_UA_2_with_nothing_non_conformant()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3(), ua: true);

        byte[] saved = Save(document);

        Assert.DoesNotContain(document.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == SavingDiagnostics.PdfUANonConformant);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfUAPart);
        Assert.Equal("en-US", reopened.Language);
    }

    [Fact]
    [Trait("Category", "VeraPdf")]
    public void An_EPUB_3_publication_passes_verapdf_PDF_UA_2()
    {
        using PdfDocument document = Convert(EpubSamples.Epub3(), ua: true);

        Assert.Empty(Broadside.Tests.Writing.VeraPdf.FailedRules(Save(document), "ua2"));
    }

    [Fact]
    public void Fixed_layout_and_scripted_content_are_reported_and_converted_as_reflowable_content_without_scripts()
    {
        EpubBuilder epub = EpubSamples.Epub3(
            extraMetadata: """<meta property="rendition:layout">pre-paginated</meta>""",
            extraManifest: """<item id="s" href="s.xhtml" media-type="application/xhtml+xml" properties="scripted"/>""",
            extraSpine: """<itemref idref="s" properties="rendition:layout-reflowable"/>""")
            .Add("OEBPS/s.xhtml", EpubSamples.Xhtml("S", """<p>Before</p><script src="x.js"/><p>After</p>"""));

        using PdfDocument document = Convert(epub);

        Assert.Equal(3, document.Pages.Count);
        string fixedLayout = Assert.Single(Subjects(document, LayoutDiagnostics.EpubFixedLayoutUnsupported));
        Assert.Contains("OEBPS/text/chapter 1.xhtml, OEBPS/text/chapter2.xhtml.", fixedLayout, StringComparison.Ordinal);
        Assert.DoesNotContain("s.xhtml", fixedLayout, StringComparison.Ordinal);
        Assert.Contains("OEBPS/s.xhtml", Assert.Single(Subjects(document, LayoutDiagnostics.EpubScriptedContentIgnored)), StringComparison.Ordinal);
        Assert.Contains("Before\nAfter", document.Pages[2].ExtractText().PlainText.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_obfuscated_font_is_restored_and_loaded()
    {
        byte[] font = EpubSamples.Obfuscate(VerticalTestFont.Program.Span, EpubSamples.Identifier);
        EpubBuilder epub = EpubSamples.Epub3(extraManifest: """<item id="f" href="fonts/f.otf" media-type="font/otf"/>""")
            .Add("META-INF/encryption.xml", EpubSamples.EncryptionXml("OEBPS/fonts/f.otf"))
            .Add("OEBPS/fonts/f.otf", font)
            .Add("OEBPS/css/book.css", """@font-face { font-family: "Book"; src: url("../fonts/f.otf"); } p { font-family: "Book"; }""");

        using PdfDocument document = Convert(epub);

        Assert.Empty(Subjects(document, LayoutDiagnostics.HtmlResourceNotLoaded));
    }

    [Fact]
    public void The_obfuscation_key_is_the_SHA1_of_the_identifier_without_white_space_and_applies_to_1040_bytes()
    {
        byte[] key = FontObfuscation.Key(" urn:uuid:A\t1\r\n ");
#pragma warning disable CA5350
        Assert.Equal(System.Security.Cryptography.SHA1.HashData("urn:uuid:A1"u8), key);
#pragma warning restore CA5350
        byte[] data = new byte[2000];
        FontObfuscation.Apply(data, key);
        Assert.Equal(key[5], data[1025]);
        Assert.Equal(0, data[1040]);
        FontObfuscation.Apply(data, key);
        Assert.All(data, static b => Assert.Equal(0, b));
    }

    [Fact]
    public void Encryption_other_than_font_obfuscation_is_DRM_and_not_supported()
    {
        EpubBuilder epub = EpubSamples.Epub3().Add("META-INF/encryption.xml", EpubSamples.EncryptionXml("OEBPS/text/chapter2.xhtml", "http://www.w3.org/2001/04/xmlenc#aes128-cbc"));

        Assert.Throws<NotSupportedException>(() => Convert(epub));
    }

    [Fact]
    public void Input_that_is_not_an_EPUB_publication_throws_invalid_data()
    {
        Assert.Throws<InvalidDataException>(() => EpubConverter.Create(new MemoryStream("not a zip"u8.ToArray())));
        Assert.Throws<InvalidDataException>(() => Convert(new EpubBuilder().Add("a.txt", "x")));
        Assert.Throws<InvalidDataException>(() => Convert(new EpubBuilder().Add("META-INF/container.xml", EpubSamples.ContainerXml("missing.opf"))));
        Assert.Throws<ArgumentNullException>(() => EpubConverter.Create(null!));
    }

    [Fact]
    public void Breaks_of_the_container_and_package_rules_are_repaired_and_reported()
    {
        EpubBuilder epub = EpubSamples.Epub3(
            extraManifest: """<item id="pic" href="images/pixel.png" media-type="image/png"/>""",
            extraSpine: """<itemref idref="nothing"/><itemref idref="pic"/><itemref idref="ch1"/>""")
            .Add("OEBPS/../evil.css", "p { color: red }");
        epub.WriteMimetype = false;
        epub.Add("OEBPS/text/chapter2.xhtml", EpubSamples.Xhtml("Two", """<h1>Two</h1><p><a href="chapter%201.xhtml#missing">Lost</a></p>"""));

        using PdfDocument document = Convert(epub);

        string repaired = Assert.Single(Subjects(document, LayoutDiagnostics.EpubPackageRepaired));
        Assert.Contains("the mimetype file is missing", repaired, StringComparison.Ordinal);
        Assert.Contains("an entry with an unsafe file name was skipped", repaired, StringComparison.Ordinal);
        Assert.Contains("spine item nothing is not in the manifest", repaired, StringComparison.Ordinal);
        Assert.Contains("spine item pic (image/png) has no XHTML content document", repaired, StringComparison.Ordinal);
        Assert.Contains("spine repeats OEBPS/text/chapter 1.xhtml", repaired, StringComparison.Ordinal);
        Assert.Contains("missing link target (document start used) OEBPS/text/chapter 1.xhtml#missing", repaired, StringComparison.Ordinal);
        Assert.Equal(2, document.Pages.Count);
    }

    [Fact]
    public void Container_bounds_stop_reading_and_are_reported()
    {
        EpubBuilder epub = EpubSamples.Epub3().Add("OEBPS/css/book.css", new string(' ', 5000) + "h1 { color: red }");

        using PdfDocument document = Convert(epub, EpubOptions.Default.WithLimits(100, 4096, 1 << 20, 3));

        string limits = Assert.Single(Subjects(document, LayoutDiagnostics.EpubInputLimitExceeded));
        Assert.Contains("expanded size of an entry (limit 4096 bytes)", limits, StringComparison.Ordinal);
        Assert.Contains("book.css", Assert.Single(Subjects(document, LayoutDiagnostics.HtmlResourceNotLoaded)), StringComparison.Ordinal);

        using PdfDocument deep = Convert(EpubSamples.Epub3().Add("a/b/c/d/e.css", "x"), EpubOptions.Default.WithLimits(100, 1 << 20, 1 << 20, 3));
        Assert.Contains("path depth (limit 3)", Assert.Single(Subjects(deep, LayoutDiagnostics.EpubInputLimitExceeded)), StringComparison.Ordinal);

        Assert.Throws<InvalidDataException>(() => Convert(EpubSamples.Epub3(), EpubOptions.Default.WithLimits(2, 1 << 20, 1 << 20, 8)));
        Assert.Throws<ArgumentOutOfRangeException>(() => EpubOptions.Default.WithLimits(1, 10, 5, 8));
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_buffered_within_the_total_bound()
    {
        byte[] bytes = EpubSamples.Epub3().Build();

        using PdfDocument document = EpubConverter.Create(new ForwardOnlyStream(bytes));
        Assert.Equal(2, document.Pages.Count);
        Assert.Throws<InvalidDataException>(() => EpubConverter.Create(new ForwardOnlyStream(bytes), EpubOptions.Default.WithLimits(100, 100, 100, 8)));
    }

    [Theory]
    [InlineData("OEBPS/text/", "../images/a.png", "OEBPS/images/a.png")]
    [InlineData("OEBPS/text/", "../../../../../etc/passwd", "etc/passwd")]
    [InlineData("OEBPS/", "/root.css", "root.css")]
    [InlineData("OEBPS/", "chapter%201.xhtml#x", "OEBPS/chapter 1.xhtml")]
    [InlineData("OEBPS/", "./a/./b/../c.css?v=1", "OEBPS/a/c.css")]
    [InlineData("OEBPS/", "#only-a-fragment", null)]
    public void Relative_URLs_resolve_inside_the_container_and_never_leave_it(string directory, string href, string? expected)
    {
        Assert.Equal(expected, OcfContainer.Combine(directory, href));
    }

    [Fact]
    public void Absolute_URLs_and_empty_segments_are_not_container_paths()
    {
        Assert.Null(OcfContainer.Combine("OEBPS/", "https://example.com/a.css"));
        Assert.Null(OcfContainer.Combine("OEBPS/", "//example.com/a.css"));
        Assert.Null(OcfContainer.Combine("OEBPS/", "file:///etc/passwd"));
        Assert.False(OcfContainer.IsSafeName("a//b", 8, out _));
    }

    [Theory]
    [InlineData("OEBPS/a.xhtml", true)]
    [InlineData("../evil", false)]
    [InlineData("/abs", false)]
    [InlineData("a/./b", false)]
    [InlineData("a\\b", false)]
    [InlineData("C:/x", false)]
    [InlineData("a\u0001b", false)]
    public void Unsafe_entry_names_are_refused(string name, bool safe)
    {
        Assert.Equal(safe, OcfContainer.IsSafeName(name, 8, out _));
    }

    [Fact]
    public void Well_formed_XHTML_is_rewritten_as_equivalent_HTML()
    {
        string? html = XhtmlSerializer.ToHtml("""
            <?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" xml:lang="de"><head><title>T &amp; U</title>
            <style>p &gt; a { color: red }</style><script src="a.js"/></head>
            <body><p epub:type="x">a<a id="e"/>b<br/>c</p><svg xmlns="http://www.w3.org/2000/svg"><rect/></svg><![CDATA[<x>]]></body></html>
            """, 1 << 20);

        Assert.Equal(
            """<html lang="de"><head><title>T &amp; U</title>""" + "\n" + """<style>p > a { color: red }</style><script src="a.js"></script></head>""" + "\n"
            + """<body><p epub:type="x">a<a id="e"></a>b<br>c</p><svg></svg>&lt;x&gt;</body></html>""",
            html);
        Assert.Null(XhtmlSerializer.ToHtml("<p>&nbsp;</p>", 1 << 20));
    }

    [Fact]
    public void The_generator_writes_the_same_bytes_every_time()
    {
        Assert.Equal(EpubSamples.Epub3().Build(), EpubSamples.Epub3().Build());
        Assert.Equal(EpubSamples.Epub2().Build(), EpubSamples.Epub2().Build());
    }

    private sealed class ForwardOnlyStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
