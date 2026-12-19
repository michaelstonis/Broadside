using System.Collections.Frozen;

namespace Broadside.Html.Parsing;

/// <summary>Lowercase element and attribute names, shared so that parsing a known name allocates nothing.</summary>
/// <remarks>HTML Standard §13.2.5.8 (tag name state: names are lowercased) and §4 (the elements of HTML).</remarks>
internal static class HtmlNames
{
    private static readonly FrozenDictionary<string, string> Known = Create();

    private static readonly FrozenDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup = Known.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>The lowercase form of <paramref name="name"/>.</summary>
    public static string Get(ReadOnlySpan<char> name) =>
        Lookup.TryGetValue(name, out string? known) ? known : name.ToString().ToLowerInvariant();

    private static FrozenDictionary<string, string> Create()
    {
        string[] names =
        [
            "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br", "button",
            "canvas", "caption", "center", "cite", "code", "col", "colgroup", "data", "dd", "del", "details", "dfn", "dialog", "dir", "div",
            "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "font", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
            "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label", "legend", "li", "link", "main",
            "mark", "math", "menu", "meta", "meter", "nav", "noscript", "object", "ol", "optgroup", "option", "output", "p", "picture",
            "pre", "progress", "q", "s", "samp", "script", "search", "section", "select", "small", "source", "span", "strike", "strong",
            "style", "sub", "summary", "sup", "svg", "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title",
            "tr", "tt", "u", "ul", "var", "video", "wbr", "xmp",
            "alt", "border", "cellpadding", "cellspacing", "charset", "class", "colspan", "content", "dir", "headers", "height", "href",
            "id", "lang", "media", "name", "rel", "rowspan", "scope", "src", "start", "style", "type", "valign", "width", "align", "bgcolor",
            "reversed", "value", "color", "face", "size", "hidden", "xml:lang",
        ];
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            map.TryAdd(name, name);
        }

        return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }
}
