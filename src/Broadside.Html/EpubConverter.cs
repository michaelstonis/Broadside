using Broadside.Html.Epub;
using Broadside.Layout.Flow;

namespace Broadside.Html;

/// <summary>
/// Converts an EPUB 2 or EPUB 3 publication to tagged PDF through the HTML converter: the content documents of the spine are laid out
/// in reading order, each from a new page; the package metadata becomes the document's title, author, subject, keywords and language;
/// the table of contents (the EPUB 3 navigation document, else the EPUB 2 NCX) becomes the outline; and links between content
/// documents go to their targets. Style sheets, images and fonts (obfuscated fonts included) load from the container only; nothing is
/// fetched from outside it, and no script is run.
/// </summary>
/// <remarks>
/// EPUB 3.3 §4 (Open Container Format), §4.4 (font obfuscation), §5 (package document), §6.1 (XHTML content documents) and §7
/// (navigation document); EPUB Accessibility 1.1 §2.2 (package metadata). Fixed layouts (§8.2) are laid out as reflowable content and
/// reported. With <see cref="DocumentBuilder.WithPdfUAConformance"/> set by <c>configure</c> the document saves as PDF/UA-2
/// (ISO 14289-2), its language from <c>dc:language</c>.
/// </remarks>
public static class EpubConverter
{
    /// <summary>Writes a new document from the publication in <paramref name="epub"/>.</summary>
    /// <param name="epub">The publication, an OCF ZIP container. It is read, not disposed.</param>
    /// <param name="options">The conversion options, or null for <see cref="EpubOptions.Default"/>.</param>
    /// <param name="configure">Configures the document (conformance, theme, metadata) after the publication's metadata is applied, or null.</param>
    /// <returns>The document, ready to save; dispose it when done.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="epub"/> is null.</exception>
    /// <exception cref="InvalidDataException">The input is not a ZIP archive, has no container file or package document, or no content document.</exception>
    /// <exception cref="NotSupportedException">The publication is encrypted (DRM).</exception>
    /// <exception cref="InvalidOperationException">A declared conformance's requirement is unmet, such as PDF/UA without a language.</exception>
    /// <remarks>EPUB 3.3 §4.2.6.3.1 (the container file) and §5.7 (spine); ISO 32000-2 §12.3.3 (document outline).</remarks>
    public static PdfDocument Create(Stream epub, EpubOptions? options = null, Action<DocumentBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(epub);
        using var conversion = new EpubConversion(epub, options ?? EpubOptions.Default);
        return conversion.Create(configure);
    }
}
