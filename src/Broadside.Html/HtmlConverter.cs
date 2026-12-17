using Broadside.Html.Layout;
using Broadside.Layout.Flow;

namespace Broadside.Html;

/// <summary>
/// Converts HTML and CSS to tagged PDF through the document builder. Covers the print subset templates use (invoices, receipts,
/// statements, letters, reports): block and inline text, headings, lists, tables, images, links, page size and margins, running
/// headers and footers with page numbers, and page breaks. Never runs script and loads nothing unless
/// <see cref="HtmlOptions.ResourceResolver"/> does; what is outside the subset is left out and reported as a diagnostic on the
/// document.
/// </summary>
/// <remarks>
/// HTML Standard §13.2 (parsing HTML documents), CSS 2.1 (visual formatting, the cascade), Selectors Level 3, CSS Paged Media Module
/// Level 3, and ISO 32000-2 §14.8 (tagged PDF): headings, paragraphs, lists, tables, figures and links are tagged from their elements,
/// and with a language and <see cref="DocumentBuilder.WithPdfUAConformance"/> set by <c>configure</c> the document saves as PDF/UA-2.
/// </remarks>
public static class HtmlConverter
{
    /// <summary>
    /// Writes a new document from <paramref name="html"/>. The title comes from <c>title</c>, the language from <c>html lang</c>, the
    /// author, subject and keywords from <c>meta</c>; <paramref name="configure"/> runs after them and may override any.
    /// </summary>
    /// <param name="html">The HTML. Every string is accepted; malformed markup is repaired the way browsers repair it.</param>
    /// <param name="options">The conversion options, or null for <see cref="HtmlOptions.Default"/>.</param>
    /// <param name="configure">Configures the document (conformance, theme, metadata) before the content is added, or null.</param>
    /// <returns>The document, ready to save; dispose it when done.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    /// <exception cref="InvalidOperationException">A declared conformance's requirement is unmet, such as PDF/UA without a language.</exception>
    /// <remarks>ISO 32000-2 §14.3.3 (document information) and §14.8 (tagged PDF).</remarks>
    public static PdfDocument Create(string html, HtmlOptions? options = null, Action<DocumentBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        var conversion = new HtmlConversion(html, options ?? HtmlOptions.Default);
        PdfDocument document = PdfDocument.Create(builder =>
        {
            conversion.Describe(builder);
            configure?.Invoke(builder);
            PageSetup page = builder.Theme.Page;
            _ = builder.Section(section => conversion.BuildSection(section, page));
        });
        conversion.Report.Flush(document);
        return document;
    }

    /// <summary>
    /// Writes a new document from the HTML in <paramref name="html"/>, decoded as UTF-8 unless a byte order mark says UTF-16.
    /// </summary>
    /// <param name="html">The stream; read to its end, not closed.</param>
    /// <param name="options">The conversion options, or null for <see cref="HtmlOptions.Default"/>.</param>
    /// <returns>The document, ready to save; dispose it when done.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    /// <remarks>HTML Standard §13.2.3 (the input byte stream), limited to the byte order mark and UTF-8.</remarks>
    public static PdfDocument Create(Stream html, HtmlOptions? options)
    {
        ArgumentNullException.ThrowIfNull(html);
        using var buffer = new MemoryStream();
        html.CopyTo(buffer);
        return Create(ResourceLoader.Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)), options);
    }

    /// <summary>
    /// Lays <paramref name="html"/> out on new pages after the last page of <paramref name="document"/>, under its existing structure.
    /// Its title, language and other metadata are kept.
    /// </summary>
    /// <param name="document">The document to append to.</param>
    /// <param name="html">The HTML.</param>
    /// <param name="options">The conversion options, or null for <see cref="HtmlOptions.Default"/>.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <remarks>ISO 32000-2 §14.7.2 (structure hierarchy).</remarks>
    public static void AppendPages(PdfDocument document, string html, HtmlOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(html);
        var conversion = new HtmlConversion(html, options ?? HtmlOptions.Default);
        document.AppendPages(builder =>
        {
            PageSetup page = builder.Theme.Page;
            _ = builder.Section(section => conversion.BuildSection(section, page));
        });
        conversion.Report.Flush(document);
    }
}
