using System.Xml;
using System.Xml.Linq;

namespace Broadside.Html.Epub;

/// <summary>
/// Loads the XML files of a publication (the container file, the encryption file, the package document, the NCX) without DTD
/// processing or any resolver: a document type declaration is skipped, nothing outside the container is ever read, and entity
/// expansion is bounded.
/// </summary>
/// <remarks>EPUB 3.3 §4.2.6.3 (files in <c>META-INF</c>) and §5 (package document); the files are XML 1.0.</remarks>
internal static class EpubXml
{
    /// <summary>The most characters read from one XML file.</summary>
    public const long MaxCharacters = 16 * 1024 * 1024;

    /// <summary>The settings every XML file of the container is read with.</summary>
    public static XmlReaderSettings Settings { get; } = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharacters,
        MaxCharactersFromEntities = 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>Parses <paramref name="bytes"/>, or returns null when they are not well-formed XML.</summary>
    public static XDocument? Load(byte[]? bytes)
    {
        if (bytes is null)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, Settings);
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The value of the attribute named <paramref name="localName"/> in no namespace, trimmed, or null.</summary>
    public static string? Attr(this XElement element, string localName) =>
        element.Attribute(localName)?.Value.Trim() is { Length: > 0 } value ? value : null;

    /// <summary>The descendants of <paramref name="element"/> named <paramref name="localName"/>, in any namespace.</summary>
    public static IEnumerable<XElement> DescendantsNamed(this XContainer element, string localName) =>
        element.Descendants().Where(e => e.Name.LocalName == localName);

    /// <summary>The children of <paramref name="element"/> named <paramref name="localName"/>, in any namespace.</summary>
    public static IEnumerable<XElement> ElementsNamed(this XContainer element, string localName) =>
        element.Elements().Where(e => e.Name.LocalName == localName);

    /// <summary>Splits a space-separated list, such as the <c>properties</c> attribute (EPUB 3.3 §5.3.5).</summary>
    public static string[] Words(string? value) =>
        value is null ? [] : value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Collapses runs of white space to one space and trims.</summary>
    public static string Collapse(string text) => string.Join(' ', Words(text));
}
