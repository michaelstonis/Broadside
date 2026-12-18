using System.Xml.Linq;
using Broadside.Html.Dom;
using Broadside.Html.Layout;
using Broadside.Html.Parsing;

namespace Broadside.Html.Epub;

/// <summary>An entry of the table of contents: its label, the content document and fragment it goes to, and its children.</summary>
/// <param name="Title">The label.</param>
/// <param name="Path">The target's path in the container, or null when it has none (a heading <c>span</c>).</param>
/// <param name="Fragment">The target's fragment, or null.</param>
/// <param name="Children">The nested entries.</param>
internal sealed record EpubNavPoint(string Title, string? Path, string? Fragment, List<EpubNavPoint> Children);

/// <summary>
/// Reads the table of contents of a publication: the <c>toc nav</c> of the EPUB 3 navigation document, or the <c>navMap</c> of the
/// EPUB 2 NCX when there is no navigation document. Bounded in entries and depth.
/// </summary>
/// <remarks>
/// EPUB 3.3 §7.3 (the <c>nav</c> element: one <c>ol</c> of <c>li</c>, each an <c>a</c> or a <c>span</c> and an optional nested
/// <c>ol</c>) and §7.4.2 (the <c>toc nav</c>, <c>epub:type="toc"</c>). The NCX is the EPUB 2 table of contents (IDPF OPF 2.0.1, NCX
/// <c>navMap</c> of <c>navPoint</c> with <c>navLabel</c> and <c>content src</c>).
/// </remarks>
internal static class EpubNavigation
{
    /// <summary>The most entries read.</summary>
    public const int MaxEntries = 10_000;

    /// <summary>The deepest nesting read.</summary>
    public const int MaxDepth = 16;

    /// <summary>Reads the table of contents, or returns an empty list when the publication has none.</summary>
    public static List<EpubNavPoint> Read(OcfContainer container, EpubPackage package, long maxCharacters)
    {
        int budget = MaxEntries;
        if (package.Navigation is { } nav && container.Read(nav.Path) is { } bytes)
        {
            string text = ResourceLoader.Decode(bytes);
            string html = XhtmlSerializer.ToHtml(text, maxCharacters) ?? text;
            HtmlDocument document = HtmlTreeBuilder.Parse(html, HtmlParseLimits.Default);
            HtmlElement? toc = null;
            HtmlElement? first = null;
            foreach (HtmlElement element in document.Descendants())
            {
                if (element.Name != "nav")
                {
                    continue;
                }

                first ??= element;
                if (EpubXml.Words(element.GetAttribute("epub:type")).Contains("toc", StringComparer.Ordinal))
                {
                    toc = element;
                    break;
                }
            }

            if ((toc ?? first)?.Element("ol") is { } list)
            {
                List<EpubNavPoint> points = FromList(list, OcfContainer.DirectoryOf(nav.Path), 0, ref budget);
                if (points.Count > 0)
                {
                    return points;
                }
            }
        }

        if (package.Ncx is { } ncx && EpubXml.Load(container.Read(ncx.Path)) is { } ncxDocument
            && ncxDocument.DescendantsNamed("navMap").FirstOrDefault() is { } navMap)
        {
            return FromNavMap(navMap, OcfContainer.DirectoryOf(ncx.Path), 0, ref budget);
        }

        return [];
    }

    private static List<EpubNavPoint> FromList(HtmlElement list, string directory, int depth, ref int budget)
    {
        var points = new List<EpubNavPoint>();
        if (depth >= MaxDepth)
        {
            return points;
        }

        foreach (HtmlElement item in list.Elements())
        {
            if (item.Name != "li" || --budget < 0)
            {
                continue;
            }

            HtmlElement? label = item.Elements().FirstOrDefault(static e => e.Name is "a" or "span");
            List<EpubNavPoint> children = item.Element("ol") is { } nested ? FromList(nested, directory, depth + 1, ref budget) : [];
            string title = label is null ? string.Empty : EpubXml.Collapse(label.TextContent());
            string? href = label?.Name == "a" ? label.GetAttribute("href") : null;
            points.Add(Point(title, href, directory, children));
        }

        return points;
    }

    private static List<EpubNavPoint> FromNavMap(XElement parent, string directory, int depth, ref int budget)
    {
        var points = new List<EpubNavPoint>();
        if (depth >= MaxDepth)
        {
            return points;
        }

        foreach (XElement navPoint in parent.ElementsNamed("navPoint"))
        {
            if (--budget < 0)
            {
                break;
            }

            string title = EpubXml.Collapse(navPoint.ElementsNamed("navLabel").FirstOrDefault()?.ElementsNamed("text").FirstOrDefault()?.Value ?? string.Empty);
            string? src = navPoint.ElementsNamed("content").FirstOrDefault()?.Attr("src");
            points.Add(Point(title, src, directory, FromNavMap(navPoint, directory, depth + 1, ref budget)));
        }

        return points;
    }

    private static EpubNavPoint Point(string title, string? href, string directory, List<EpubNavPoint> children)
    {
        if (href is null)
        {
            return new EpubNavPoint(title, null, null, children);
        }

        // A link to a fragment of the navigation document itself has no path part; it is not a content document.
        string? path = href.StartsWith('#') ? null : OcfContainer.Combine(directory, href);
        return new EpubNavPoint(title, path, path is null ? null : OcfContainer.FragmentOf(href), children);
    }
}
