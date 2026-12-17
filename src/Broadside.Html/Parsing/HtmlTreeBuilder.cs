using System.Collections.Frozen;
using Broadside.Html.Dom;

namespace Broadside.Html.Parsing;

/// <summary>The bounds an HTML parse stays within, because the input is untrusted.</summary>
/// <param name="MaxLength">The most characters read; the rest is dropped.</param>
/// <param name="MaxDepth">The deepest nesting of open elements; deeper start tags are dropped, their text kept.</param>
/// <param name="MaxElements">The most elements created; later start tags are dropped, their text kept.</param>
internal readonly record struct HtmlParseLimits(int MaxLength, int MaxDepth, int MaxElements)
{
    /// <summary>Gets the default limits: 16 Mi characters, 256 levels, 100,000 elements.</summary>
    public static HtmlParseLimits Default { get; } = new(16 * 1024 * 1024, 256, 100_000);
}

/// <summary>
/// Builds the document tree from the tokenizer's tokens: the insertion modes HTML templates hit, without the adoption agency
/// algorithm. Knows nothing of CSS, so the style engine and other converters (EPUB) reuse it as is.
/// </summary>
/// <remarks>
/// HTML Standard §13.2.6 (tree construction): implied <c>html</c>, <c>head</c> and <c>body</c> (§13.2.6.4.1 to §13.2.6.4.7); head
/// content kept in <c>head</c> until the body starts; the end of a <c>p</c> implied by a block start tag (in button scope), of <c>li</c>,
/// <c>dd</c> and <c>dt</c> by their siblings, of a heading by another heading; implied <c>tbody</c> and <c>tr</c>, cells and rows closed by
/// their siblings, and text and elements misplaced in a table inserted before it (foster parenting, §13.2.6.1); void elements; an
/// end tag closes the nearest open element of its name unless a special element (§13.2.4.2) is open above it. Not implemented: the
/// adoption agency algorithm and the reconstruction of active formatting elements, so a misnested formatting end tag closes the
/// elements opened inside it; frames; foreign content beyond honoring self-closing tags inside <c>svg</c> and <c>math</c>. The
/// contents of <c>script</c> and <c>template</c> are dropped; comments and the DOCTYPE are not kept.
/// </remarks>
internal sealed class HtmlTreeBuilder
{
    private static readonly FrozenSet<string> VoidElements = FrozenSet.Create(StringComparer.Ordinal,
        "area", "base", "br", "col", "embed", "hr", "img", "input", "keygen", "link", "meta", "param", "source", "track", "wbr");

    private static readonly FrozenSet<string> ClosesParagraph = FrozenSet.Create(StringComparer.Ordinal,
        "address", "article", "aside", "blockquote", "center", "details", "dialog", "dir", "div", "dl", "fieldset", "figcaption", "figure",
        "footer", "header", "hgroup", "main", "menu", "nav", "ol", "p", "search", "section", "summary", "ul", "h1", "h2", "h3", "h4", "h5",
        "h6", "pre", "listing", "form", "table", "hr", "xmp", "plaintext", "li", "dd", "dt");

    private static readonly FrozenSet<string> HeadElements = FrozenSet.Create(StringComparer.Ordinal,
        "base", "basefont", "bgsound", "link", "meta", "noframes", "script", "style", "template", "title");

    private static readonly FrozenSet<string> Special = FrozenSet.Create(StringComparer.Ordinal,
        "address", "applet", "area", "article", "aside", "base", "basefont", "bgsound", "blockquote", "body", "br", "button", "caption",
        "center", "col", "colgroup", "dd", "details", "dir", "div", "dl", "dt", "embed", "fieldset", "figcaption", "figure", "footer", "form",
        "frame", "frameset", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "iframe", "img", "input", "keygen",
        "li", "link", "listing", "main", "marquee", "menu", "meta", "nav", "noembed", "noframes", "noscript", "object", "ol", "p", "param",
        "plaintext", "pre", "script", "search", "section", "select", "source", "style", "summary", "table", "tbody", "td", "template",
        "textarea", "tfoot", "th", "thead", "title", "tr", "track", "ul", "wbr", "xmp");

    private static readonly FrozenSet<string> ScopeBoundaries = FrozenSet.Create(StringComparer.Ordinal,
        "applet", "caption", "html", "table", "td", "th", "marquee", "object", "template");

    private static readonly FrozenSet<string> TableContext = FrozenSet.Create(StringComparer.Ordinal, "table", "tbody", "thead", "tfoot", "tr");

    private readonly HtmlTokenizer _tokenizer;
    private readonly HtmlParseLimits _limits;
    private readonly Action<string>? _onLimit;
    private readonly List<HtmlElement> _open = [];
    private readonly HtmlElement _html = new("html");
    private readonly HtmlElement _head = new("head");
    private HtmlElement? _body;
    private int _elements = 3;
    private int _template;
    private bool _depthReported;
    private bool _countReported;

    private HtmlTreeBuilder(string html, HtmlParseLimits limits, Action<string>? onLimit)
    {
        _limits = limits;
        _onLimit = onLimit;
        if (html.Length > limits.MaxLength)
        {
            onLimit?.Invoke($"input length ({html.Length} characters, limit {limits.MaxLength})");
        }

        _tokenizer = new HtmlTokenizer(html, limits.MaxLength);
        _html.Append(_head);
        _open.Add(_html);
    }

    private HtmlElement Current => _open[^1];

    /// <summary>Parses <paramref name="html"/> into a document tree.</summary>
    /// <param name="html">The markup.</param>
    /// <param name="limits">The bounds to stay within.</param>
    /// <param name="onLimit">Receives a description of each bound passed, once per bound; null to ignore.</param>
    /// <returns>The document; it always has <c>html</c>, <c>head</c> and <c>body</c>.</returns>
    public static HtmlDocument Parse(string html, HtmlParseLimits limits, Action<string>? onLimit = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        var builder = new HtmlTreeBuilder(html, limits, onLimit);
        return builder.Run();
    }

    private HtmlDocument Run()
    {
        while (true)
        {
            HtmlToken token = _tokenizer.Next();
            switch (token.Kind)
            {
                case HtmlTokenKind.EndOfFile:
                    EnsureBody();
                    Number(_html);
                    return new HtmlDocument(_html, _head, _body!, _elements);
                case HtmlTokenKind.Text:
                    OnText(token);
                    break;
                case HtmlTokenKind.StartTag:
                    OnStartTag(token);
                    break;
                case HtmlTokenKind.EndTag:
                    OnEndTag(Name(token.Start, token.Length));
                    break;
            }
        }
    }

    private void OnText(HtmlToken token)
    {
        if (_template > 0 || token.Length == 0)
        {
            return;
        }

        ReadOnlySpan<char> raw = _tokenizer.Source.AsSpan(token.Start, token.Length);
        if (Current.Name is "script")
        {
            return;
        }

        string text = token.HasReferences && !token.Raw ? HtmlCharacterReferences.Decode(raw, inAttribute: false) : raw.ToString();
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            text = text.Replace("\0", string.Empty, StringComparison.Ordinal);
        }

        if (text.Length == 0)
        {
            return;
        }

        if (_body is null)
        {
            if (Current == _head || Current.Parent == _head || Current == _html)
            {
                if (Current != _html && Current != _head)
                {
                    // Text of a head element (title, style, noframes).
                    AppendText(Current, text);
                    return;
                }

                int content = LeadingWhiteSpace(text);
                if (content == text.Length)
                {
                    return;
                }

                text = text[content..];
                EnsureBody();
            }
        }

        if (TableContext.Contains(Current.Name))
        {
            if (LeadingWhiteSpace(text) == text.Length)
            {
                AppendText(Current, text);
                return;
            }

            FosterParent(new HtmlText(text));
            return;
        }

        AppendText(Current, text);
    }

    private static int LeadingWhiteSpace(string text)
    {
        int index = 0;
        while (index < text.Length && text[index] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            index++;
        }

        return index;
    }

    private static void AppendText(HtmlElement parent, string text)
    {
        if (parent.LastChild is HtmlText last)
        {
            last.Text += text;
        }
        else
        {
            parent.Append(new HtmlText(text));
        }
    }

    private void OnStartTag(HtmlToken token)
    {
        string name = Name(token.Start, token.Length);
        if (_template > 0)
        {
            if (name == "template")
            {
                _template++;
            }

            return;
        }

        switch (name)
        {
            case "template":
                _template = 1;
                return;
            case "html":
                AddAttributes(_html, token);
                return;
            case "head":
                return;
            case "body":
                EnsureBody();
                AddAttributes(_body!, token);
                return;
            case "image":
                name = "img";
                break;
            case "frameset" or "frame":
                return;
        }

        if (_body is null)
        {
            if (HeadElements.Contains(name) || name == "noscript")
            {
                HtmlElement? headElement = Create(name, token);
                if (headElement is null)
                {
                    return;
                }

                _head.Append(headElement);
                if (!VoidElements.Contains(name))
                {
                    _open.Add(headElement);
                }

                return;
            }

            EnsureBody();
        }

        // Close what the new element closes.
        if (name is "tr" or "td" or "th" or "tbody" or "thead" or "tfoot" or "caption" or "colgroup" or "col")
        {
            if (!PrepareTablePart(name))
            {
                return;
            }
        }
        else if (TableContext.Contains(Current.Name) && name is not ("table" or "style" or "script" or "template" or "input"))
        {
            // An element where only table parts belong is inserted before the table (foster parenting).
            HtmlElement? fostered = Create(name, token);
            if (fostered is not null)
            {
                FosterParent(fostered);
                if (!VoidElements.Contains(name) && !token.SelfClosing)
                {
                    _open.Add(fostered);
                }
            }

            return;
        }
        else
        {
            if (name == "table" && TableContext.Contains(Current.Name))
            {
                // A table directly in a table closes the first one (§13.2.6.4.9).
                PopUntil("table");
            }

            if (ClosesParagraph.Contains(name) && HasInScope("p", ScopeKind.Button))
            {
                PopUntil("p");
            }

            if (name is "li")
            {
                CloseListItem(static n => n is "li");
            }
            else if (name is "dd" or "dt")
            {
                CloseListItem(static n => n is "dd" or "dt");
            }
            else if (name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6" && Current.Name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
            {
                _open.RemoveAt(_open.Count - 1);
            }
            else if (name is "a" && HasInScope("a", ScopeKind.Default))
            {
                PopUntil("a");
            }
            else if (name is "option" && Current.Name == "option")
            {
                _open.RemoveAt(_open.Count - 1);
            }
        }

        HtmlElement? element = Create(name, token);
        if (element is null)
        {
            return;
        }

        bool foreign = IsInForeignContent();
        Current.Append(element);
        if (VoidElements.Contains(name) || (token.SelfClosing && (foreign || name is "svg" or "math")))
        {
            return;
        }

        _open.Add(element);
    }

    /// <summary>Closes what a table part start tag closes and inserts the parts it implies; false when the tag is ignored.</summary>
    private bool PrepareTablePart(string name)
    {
        if (!HasInScope("table", ScopeKind.Table))
        {
            // A table part outside a table is ignored (§13.2.6.4.7, "in body").
            return false;
        }

        switch (name)
        {
            case "caption" or "colgroup" or "tbody" or "thead" or "tfoot":
                PopUntilCurrentIs("table");
                return true;
            case "col":
                PopUntilCurrentIs("table", "colgroup");
                return true;
            case "tr":
                PopUntilCurrentIs("table", "tbody", "thead", "tfoot");
                if (Current.Name == "table")
                {
                    InsertImplied("tbody");
                }

                return true;
            default:
                // td, th
                PopUntilCurrentIs("table", "tbody", "thead", "tfoot", "tr");
                if (Current.Name == "table")
                {
                    InsertImplied("tbody");
                }

                if (Current.Name != "tr")
                {
                    InsertImplied("tr");
                }

                return true;
        }
    }

    private void InsertImplied(string name)
    {
        var element = new HtmlElement(name);
        _elements++;
        Current.Append(element);
        _open.Add(element);
    }

    private void PopUntilCurrentIs(params ReadOnlySpan<string> names)
    {
        while (_open.Count > 1)
        {
            foreach (string name in names)
            {
                if (Current.Name == name)
                {
                    return;
                }
            }

            _open.RemoveAt(_open.Count - 1);
        }
    }

    private void CloseListItem(Func<string, bool> isItem)
    {
        for (int i = _open.Count - 1; i > 0; i--)
        {
            HtmlElement node = _open[i];
            if (isItem(node.Name))
            {
                _open.RemoveRange(i, _open.Count - i);
                break;
            }

            if (Special.Contains(node.Name) && node.Name is not ("address" or "div" or "p"))
            {
                break;
            }
        }

        if (HasInScope("p", ScopeKind.Button))
        {
            PopUntil("p");
        }
    }

    private void OnEndTag(string name)
    {
        if (_template > 0)
        {
            if (name == "template")
            {
                _template--;
            }

            return;
        }

        switch (name)
        {
            case "html" or "body" or "head" or "template":
                return;
            case "br":
                EnsureBody();
                if (Count())
                {
                    Current.Append(new HtmlElement("br"));
                }

                return;
            case "p":
                if (HasInScope("p", ScopeKind.Button))
                {
                    PopUntil("p");
                }

                return;
            case "address" or "article" or "aside" or "blockquote" or "button" or "center" or "details" or "dialog" or "dir" or "div" or "dl"
                or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "listing" or "main" or "menu" or "nav" or "ol"
                or "pre" or "search" or "section" or "summary" or "ul" or "form" or "dd" or "dt":
                // §13.2.6.4.7, "an end tag whose tag name is one of": close everything opened inside it.
                if (HasInScope(name, ScopeKind.Default))
                {
                    PopUntil(name);
                }

                return;
            case "li":
                if (HasInScope("li", ScopeKind.ListItem))
                {
                    PopUntil("li");
                }

                return;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                for (int i = _open.Count - 1; i > 0; i--)
                {
                    string open = _open[i].Name;
                    if (open is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                    {
                        _open.RemoveRange(i, _open.Count - i);
                        return;
                    }

                    if (ScopeBoundaries.Contains(open))
                    {
                        return;
                    }
                }

                return;
            case "table" or "tbody" or "thead" or "tfoot" or "tr" or "td" or "th" or "caption" or "colgroup":
                if (HasInScope(name, ScopeKind.Table))
                {
                    PopUntil(name);
                }

                return;
        }

        // Any other end tag: close the nearest open element of the name, unless a special element is open above it.
        for (int i = _open.Count - 1; i > 0; i--)
        {
            HtmlElement node = _open[i];
            if (node.Name == name)
            {
                _open.RemoveRange(i, _open.Count - i);
                return;
            }

            if (Special.Contains(node.Name))
            {
                return;
            }
        }
    }

    private enum ScopeKind
    {
        Default,
        Button,
        ListItem,
        Table,
    }

    /// <summary>Whether an element named <paramref name="name"/> is open in the given scope (§13.2.4.2).</summary>
    private bool HasInScope(string name, ScopeKind kind)
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            string open = _open[i].Name;
            if (open == name)
            {
                return true;
            }

            bool boundary = kind switch
            {
                ScopeKind.Table => open is "html" or "table" or "template",
                ScopeKind.Button => ScopeBoundaries.Contains(open) || open == "button",
                ScopeKind.ListItem => ScopeBoundaries.Contains(open) || open is "ol" or "ul",
                _ => ScopeBoundaries.Contains(open),
            };
            if (boundary)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Pops open elements up to and including the nearest one named <paramref name="name"/>.</summary>
    private void PopUntil(string name)
    {
        for (int i = _open.Count - 1; i > 0; i--)
        {
            if (_open[i].Name == name)
            {
                _open.RemoveRange(i, _open.Count - i);
                return;
            }
        }
    }

    private bool IsInForeignContent()
    {
        for (int i = _open.Count - 1; i > 0; i--)
        {
            if (_open[i].Name is "svg" or "math")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Inserts <paramref name="node"/> before the nearest open table, in the table's parent (§13.2.6.1).</summary>
    private void FosterParent(HtmlNode node)
    {
        for (int i = _open.Count - 1; i > 0; i--)
        {
            if (_open[i].Name == "table")
            {
                HtmlElement table = _open[i];
                if (table.Parent is { } parent)
                {
                    parent.InsertBefore(node, table);
                }
                else
                {
                    _open[i - 1].Append(node);
                }

                return;
            }
        }

        Current.Append(node);
    }

    private void EnsureBody()
    {
        if (_body is not null)
        {
            return;
        }

        // Leave the head: close whatever head element is still open.
        while (_open.Count > 1)
        {
            _open.RemoveAt(_open.Count - 1);
        }

        _body = new HtmlElement("body");
        _html.Append(_body);
        _open.Add(_body);
    }

    /// <summary>Creates the element of a start tag, or null when a bound drops it.</summary>
    private HtmlElement? Create(string name, HtmlToken token)
    {
        if (_open.Count >= _limits.MaxDepth && !VoidElements.Contains(name))
        {
            if (!_depthReported)
            {
                _depthReported = true;
                _onLimit?.Invoke($"element nesting depth (limit {_limits.MaxDepth})");
            }

            return null;
        }

        if (!Count())
        {
            return null;
        }

        var element = new HtmlElement(name);
        AddAttributes(element, token);
        return element;
    }

    private bool Count()
    {
        if (_elements >= _limits.MaxElements)
        {
            if (!_countReported)
            {
                _countReported = true;
                _onLimit?.Invoke($"element count (limit {_limits.MaxElements})");
            }

            return false;
        }

        _elements++;
        return true;
    }

    private void AddAttributes(HtmlElement element, HtmlToken token)
    {
        string source = _tokenizer.Source;
        for (int i = 0; i < token.AttributeCount; i++)
        {
            HtmlAttributeRange range = _tokenizer.GetAttribute(i);
            string name = Name(range.NameStart, range.NameLength);
            ReadOnlySpan<char> raw = source.AsSpan(range.ValueStart, range.ValueLength);
            string value = range.HasReferences ? HtmlCharacterReferences.Decode(raw, inAttribute: true) : raw.ToString();
            element.AddAttribute(name, value);
        }
    }

    /// <summary>The lowercase name at a range of the source, shared for the names HTML defines.</summary>
    private string Name(int start, int length) => HtmlNames.Get(_tokenizer.Source.AsSpan(start, length));

    /// <summary>Numbers every element among its parent's element children (<see cref="HtmlElement.ElementIndex"/>).</summary>
    private static void Number(HtmlElement root)
    {
        var stack = new Stack<HtmlElement>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            HtmlElement element = stack.Pop();
            int index = 0;
            for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
            {
                if (node is HtmlElement child)
                {
                    child.ElementIndex = ++index;
                    stack.Push(child);
                }
            }
        }
    }
}
