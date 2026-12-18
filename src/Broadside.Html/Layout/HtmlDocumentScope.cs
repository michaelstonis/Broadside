namespace Broadside.Html.Layout;

/// <summary>
/// How the ids and links of one HTML document map to the anchors of an output document that holds several, such as the content
/// documents of an EPUB publication: each document's ids get names of their own, the document's first block carries
/// <see cref="StartAnchor"/>, and links between the documents go to those names instead of out of the document.
/// </summary>
/// <param name="startAnchor">The anchor of the document's first block.</param>
/// <param name="anchorOf">The anchor an element id becomes, or null to write none (an id that stands for the start anchor).</param>
/// <param name="resolveLink">How a link target resolves: handled with the anchor it goes to (null for none), or not handled.</param>
internal sealed class HtmlDocumentScope(string startAnchor, Func<string, string?> anchorOf, Func<string, ScopedLink> resolveLink)
{
    /// <summary>Gets the anchor of the document's first block.</summary>
    public string StartAnchor { get; } = startAnchor;

    /// <summary>Returns the anchor <paramref name="id"/> becomes, or null to write none.</summary>
    public string? AnchorOf(string id) => anchorOf(id);

    /// <summary>Resolves the target of a link: <see cref="ScopedLink.Handled"/> false leaves it to the converter.</summary>
    public ScopedLink ResolveLink(string href) => resolveLink(href);
}

/// <summary>The resolution of a link by a <see cref="HtmlDocumentScope"/>.</summary>
/// <param name="Handled">Whether the scope resolved the link; false leaves it to the converter (an external URI).</param>
/// <param name="Anchor">The anchor the link goes to, or null to write its text without a link.</param>
internal readonly record struct ScopedLink(bool Handled, string? Anchor);
