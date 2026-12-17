using Broadside.Layout.Flow;
using Broadside.Structure;

namespace Broadside.Html.Tests;

internal static class HtmlTestSupport
{
    /// <summary>A 1 by 1 red PNG, as a <c>data:</c> URL.</summary>
    public const string PixelPng = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";

    public static PdfDocument Convert(string html, HtmlOptions? options = null) =>
        HtmlConverter.Create(html, options, doc => doc.WithLanguage("en"));

    public static byte[] Save(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    public static string Shape(PdfDocument document) => "Document(" + Shape(document.StructureTree!.Children[0].Children.OfType<PdfStructureElement>()) + ")";

    public static string Shape(IEnumerable<PdfStructureElement> elements) =>
        string.Join(",", elements.Select(element =>
        {
            PdfStructureElement[] children = [.. element.Children.OfType<PdfStructureElement>()];
            return children.Length == 0 ? element.StructureType!.Value : $"{element.StructureType!.Value}({Shape(children)})";
        }));

    public static IEnumerable<PdfStructureElement> Descendants(PdfStructureElement element)
    {
        foreach (PdfStructureElement child in element.Children.OfType<PdfStructureElement>())
        {
            yield return child;
            foreach (PdfStructureElement descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    public static string TextOf(PdfDocument document) =>
        string.Join("\n", document.Pages.Select(page => page.ExtractText().PlainText.Trim())).ReplaceLineEndings("\n");
}
