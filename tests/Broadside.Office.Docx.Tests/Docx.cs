using Broadside.Diagnostics;
using Broadside.Structure;
using Broadside.Text;

namespace Broadside.Office.Docx.Tests;

/// <summary>Converts test packages and reads back what the PDF holds: text, structure elements, diagnostics.</summary>
internal static class Docx
{
    public static PdfDocument Convert(DocxPackageBuilder package, DocxOptions? options = null) =>
        DocxConverter.Create(new MemoryStream(package.Build()), options ?? new DocxOptions());

    public static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    public static PdfDocument Reopen(PdfDocument document) => PdfDocument.Open(Saved(document));

    /// <summary>Converts <paramref name="package"/>, saves the result and opens the saved file.</summary>
    public static PdfDocument Open(DocxPackageBuilder package, DocxOptions? options = null)
    {
        using PdfDocument converted = Convert(package, options);
        return Reopen(converted);
    }

    /// <summary>The plain text of every page, pages separated by a form feed.</summary>
    public static string Text(PdfDocument document) => string.Join('\f', document.Pages.Select(static page => page.ExtractText().PlainText));

    /// <summary>The plain text of <paramref name="page"/> with its artifacts (page headers and footers, repeated table headers).</summary>
    public static string PageText(PdfPage page) => page.ExtractText(new TextExtractionOptions().WithArtifacts()).PlainText;

    public static IEnumerable<PdfStructureElement> Elements(PdfDocument document) =>
        document.StructureTree is { } tree ? tree.Children.SelectMany(Descendants) : [];

    public static IEnumerable<PdfStructureElement> Descendants(PdfStructureElement element) =>
        [element, .. element.Children.OfType<PdfStructureElement>().SelectMany(Descendants)];

    public static string[] Types(PdfDocument document) => [.. Elements(document).Select(static element => element.StructureType?.Value ?? string.Empty)];

    /// <summary>The text of the glyphs marked as <paramref name="element"/> or its descendants, over every page.</summary>
    public static string Text(PdfDocument document, PdfStructureElement element)
    {
        HashSet<PdfStructureElement> owners = [.. Descendants(element)];
        return string.Concat(document.Pages.Select(page =>
        {
            TextPage text = page.ExtractText();
            return string.Concat(text.Glyphs.Where(glyph => glyph.StructureElement is { } owner && owners.Contains(owner)).Select(glyph => text.Text.Substring(glyph.TextStart, glyph.TextLength)));
        })).Trim();
    }

    public static string[] Codes(PdfDocument document) => [.. document.Diagnostics.Select(static diagnostic => diagnostic.Code)];

    public static bool Has(PdfDocument document, DiagnosticCode code) => document.Diagnostics.Any(diagnostic => diagnostic.Code == code.Name);
}
