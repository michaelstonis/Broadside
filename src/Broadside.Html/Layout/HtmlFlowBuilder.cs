using System.Globalization;
using System.Text;
using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Html.Css;
using Broadside.Html.Dom;
using Broadside.Layout.Flow;

namespace Broadside.Html.Layout;

/// <summary>
/// Lays a styled document out through the document builder: block boxes become paragraphs, headings, groups, lists, tables, images and
/// rules, each tagged by its element; inline boxes become styled spans and links inside the paragraph of their block.
/// </summary>
/// <remarks>
/// CSS 2.1 §9.2.1 and §9.2.2 (block-level and inline-level boxes, anonymous block boxes), §8.3.1 (collapsing vertical margins, the
/// larger of adjoining margins), §16.6 (white space), §13.3.1 (page breaks), §17 (tables, without the collapsing border model) and
/// §12.5.1 (list markers). The structure follows the elements: <c>h1</c>-<c>h6</c> are headings, <c>section</c> and <c>article</c>
/// are <c>Sect</c>, <c>aside</c> is <c>Aside</c>, lists are <c>L</c>, tables are <c>Table</c> with header cells, images are
/// <c>Figure</c> with their <c>alt</c> text (ISO 32000-2 §14.8.4).
/// </remarks>
internal sealed class HtmlFlowBuilder
{
    /// <summary>The deepest nesting of groups written; deeper blocks are written into their ancestor's group.</summary>
    public const int MaxGroupDepth = 32;

    private static readonly HashSet<string> IgnoredElements = new(StringComparer.Ordinal)
    {
        "iframe", "object", "embed", "video", "audio", "canvas", "svg", "math", "input", "select", "textarea", "button", "applet", "frameset",
        "frame", "portal", "dialog", "meter", "progress", "output",
    };

    private readonly HtmlConversion _conversion;
    private readonly StyleResolver _resolver;
    private readonly double _contentWidth;
    private readonly Dictionary<HtmlElement, ComputedStyle> _styles = [];
    private readonly HashSet<string> _usedIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _pendingIds = new();
    private readonly FontCatalog _fonts;
    private readonly double _rootFontSize;
    private double _pending;
    private bool _emitted;
    private bool _pendingImageFallback;
    private bool _breakPending;

    /// <summary>Creates a builder over <paramref name="conversion"/>'s document.</summary>
    public HtmlFlowBuilder(HtmlConversion conversion, StyleResolver resolver, double contentWidth)
    {
        _conversion = conversion;
        _resolver = resolver;
        _contentWidth = contentWidth;
        _fonts = new FontCatalog(conversion);
        ComputedStyle root = StyleOf(conversion.Document.Root);
        _rootFontSize = root.FontSize;
    }

    private ConversionReport Report => _conversion.Report;

    /// <summary>Lays the body out into <paramref name="container"/>.</summary>
    public void Build(ContainerBuilder container)
    {
        HtmlElement body = _conversion.Document.Body;
        ComputedStyle rootStyle = StyleOf(_conversion.Document.Root);
        ComputedStyle bodyStyle = StyleOf(body);

        // The page margins stand for the canvas; the body's margin (8px by default) is not added again, its padding is.
        CheckUnsupportedBox(body, bodyStyle, isBody: true);
        if (rootStyle.Background is { IsTransparent: false } || bodyStyle.Background is { IsTransparent: false })
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color on the page");
        }

        _pending = bodyStyle.Padding[0];
        if (_conversion.Scope is { } scope)
        {
            _pendingIds.Enqueue(scope.StartAnchor);
        }

        Blocks(container, body, bodyStyle, 0);
    }

    /// <summary>The anchor an element's <c>id</c> becomes: the id itself, or its name in the scope of a document of several conversions.</summary>
    private string? AnchorOf(HtmlElement element) =>
        element.GetAttribute("id") is not { Length: > 0 } id ? null : _conversion.Scope is { } scope ? scope.AnchorOf(id) : id;

    /// <summary>Computes the style of a page-margin box from its declarations, over the root element's style.</summary>
    public ComputedStyle MarginBoxStyle(IReadOnlyList<CssDeclaration> declarations) =>
        _resolver.ComputeDeclarations(declarations, StyleOf(_conversion.Document.Root), _rootFontSize);

    /// <summary>The computed style of <paramref name="element"/>, computing its ancestors first.</summary>
    private ComputedStyle StyleOf(HtmlElement element)
    {
        if (_styles.TryGetValue(element, out ComputedStyle? style))
        {
            return style;
        }

        ComputedStyle? parent = element.Parent is { } p ? StyleOf(p) : null;
        style = _resolver.Compute(element, parent, parent is null ? 12 : _rootFontSize);
        _styles[element] = style;
        return style;
    }

    // Blocks.

    private void Blocks(ContainerBuilder container, HtmlElement parent, ComputedStyle parentStyle, int depth)
    {
        var run = new List<InlineItem>();
        for (HtmlNode? node = parent.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is HtmlText text)
            {
                run.Add(new InlineItem(text.Text, parentStyle, null, false));
                continue;
            }

            var element = (HtmlElement)node;
            ComputedStyle style = StyleOf(element);
            if (IgnoredElements.Contains(element.Name))
            {
                if (style.Display != CssDisplay.None)
                {
                    Report.Add(LayoutDiagnostics.HtmlElementIgnored, element.Name);
                }

                continue;
            }

            if (style.Display == CssDisplay.None)
            {
                continue;
            }

            if (IsBlockLevel(element, style))
            {
                FlushRun(container, run, parentStyle);
                Block(container, element, style, parentStyle, depth);
            }
            else
            {
                Collect(element, style, null, run, 0);
            }
        }

        FlushRun(container, run, parentStyle);
    }

    private static bool IsBlockLevel(HtmlElement element, ComputedStyle style) =>
        element.Name is "img" or "hr" || style.Display is not (CssDisplay.Inline or CssDisplay.InlineBlock);

    private void Block(ContainerBuilder container, HtmlElement element, ComputedStyle style, ComputedStyle parentStyle, int depth)
    {
        if (style.BreakBefore == CssBreak.Page && _emitted)
        {
            _breakPending = true;
        }

        if (style.DisplayFallback is { } fallback)
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "display: " + fallback + " (laid out as block)");
        }

        if (AnchorOf(element) is { } id && !_usedIds.Contains(id) && _pendingIds.Count < 64)
        {
            _pendingIds.Enqueue(id);
        }

        _pending = Math.Max(_pending, Math.Max(0, style.Margin[0]));
        switch (element.Name)
        {
            case "hr":
                BeforeContent(container);
                RuleElement rule = container.Rule().SpaceBefore(TakePending()).SpaceAfter(0);
                if (style.UsedBorder(0) > 0)
                {
                    _ = rule.Thickness(style.UsedBorder(0));
                }

                Emitted();
                _pending = Math.Max(0, style.Margin[2]);
                break;
            case "img":
                Image(container, element, style, parentStyle);
                _pending = Math.Max(_pending, Math.Max(0, style.Margin[2]));
                break;
            case "table":
                Table(container, element, style, depth);
                _pending = Math.Max(_pending, Math.Max(0, style.Margin[2]));
                break;
            case "ul" or "ol" or "menu" or "dir":
                List(container, element, style, depth);
                _pending = Math.Max(_pending, Math.Max(0, style.Margin[2]));
                break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                CheckUnsupportedBox(element, style, isBody: false);
                Leaf(container, element, style, level: element.Name[1] - '0');
                _pending = Math.Max(_pending, Math.Max(0, style.Margin[2]));
                break;
            default:
                if (style.Display == CssDisplay.Table && element.Name != "table")
                {
                    Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "display: table on " + element.Name + " (laid out as block)");
                }

                if (HasBlockChildren(element) || NeedsGroup(element, style))
                {
                    Container(container, element, style, depth);
                }
                else
                {
                    CheckUnsupportedBox(element, style, isBody: false);
                    _pending += style.Padding[0] + style.UsedBorder(0);
                    Leaf(container, element, style, level: 0);
                    _pending = Math.Max(_pending + style.Padding[2] + style.UsedBorder(2), Math.Max(0, style.Margin[2]));
                }

                break;
        }

        if (style.BreakAfter == CssBreak.Page && _emitted)
        {
            // Written before the next content, so a break after the last block adds no empty page.
            _breakPending = true;
        }
    }

    private bool HasBlockChildren(HtmlElement element)
    {
        foreach (HtmlElement child in element.Elements())
        {
            ComputedStyle style = StyleOf(child);
            if (style.Display != CssDisplay.None && !IgnoredElements.Contains(child.Name) && IsBlockLevel(child, style))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NeedsGroup(HtmlElement element, ComputedStyle style) =>
        element.Name is "section" or "article" or "aside" or "nav" or "blockquote" or "figure" or "main" or "header" or "footer" or "address"
        || Indent(style, 3) > 0 || Indent(style, 1) > 0 || style.AvoidBreakInside;

    private static double Indent(ComputedStyle style, int side) => Math.Max(0, style.Margin[side]) + style.Padding[side] + style.UsedBorder(side);

    private void Container(ContainerBuilder container, HtmlElement element, ComputedStyle style, int depth)
    {
        CheckUnsupportedBox(element, style, isBody: false);
        double top = style.Padding[0] + style.UsedBorder(0);
        double bottom = style.Padding[2] + style.UsedBorder(2);
        if (depth >= MaxGroupDepth || !NeedsGroup(element, style))
        {
            if (depth >= MaxGroupDepth && NeedsGroup(element, style))
            {
                Report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"group nesting (limit {MaxGroupDepth}; deeper blocks keep their ancestor's indent)");
            }

            _pending += top;
            Blocks(container, element, style, depth);
            _pending = Math.Max(_pending + bottom, Math.Max(0, style.Margin[2]));
            return;
        }

        BeforeContent(container);
        if (_pending > 0)
        {
            container.Spacer(TakePending());
        }

        _pending = top;
        GroupElement group = container.Group(inner =>
        {
            Blocks(inner, element, style, depth + 1);
            if (bottom > 0)
            {
                inner.Spacer(_pending + bottom);
                _pending = 0;
            }
        });
        _ = group.Role(element.Name switch { "section" or "article" => "Sect", "aside" => "Aside", _ => "Div" });
        double left = Indent(style, 3), right = Indent(style, 1);
        if (left > 0 || right > 0)
        {
            _ = group.Indent(left, right);
        }

        if (style.AvoidBreakInside)
        {
            _ = group.KeepTogether();
        }

        Emitted();
        _pending = Math.Max(_pending, Math.Max(0, style.Margin[2]));
    }

    private void CheckUnsupportedBox(HtmlElement element, ComputedStyle style, bool isBody)
    {
        if (!isBody && style.Background is { IsTransparent: false })
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color (outside tables)");
        }

        if (style.UsedBorder(0) + style.UsedBorder(1) + style.UsedBorder(2) + style.UsedBorder(3) > 0 && element.Name != "hr")
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "border (outside tables)");
        }

        if (!double.IsNaN(style.Width) || !double.IsNaN(style.WidthPercent))
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "width (outside tables and images)");
        }
    }

    /// <summary>A block holding only inline content: one paragraph, or a heading when <paramref name="level"/> is 1 to 6.</summary>
    private void Leaf(ContainerBuilder container, HtmlElement element, ComputedStyle style, int level)
    {
        var run = new List<InlineItem>();
        for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is HtmlText text)
            {
                run.Add(new InlineItem(text.Text, style, null, false));
            }
            else if (node is HtmlElement child && StyleOf(child) is { Display: not CssDisplay.None } childStyle)
            {
                if (IgnoredElements.Contains(child.Name))
                {
                    Report.Add(LayoutDiagnostics.HtmlElementIgnored, child.Name);
                    continue;
                }

                Collect(child, childStyle, null, run, 0);
            }
        }

        WriteParagraph(container, run, style, level, style.AvoidBreakInside);
    }

    private void FlushRun(ContainerBuilder container, List<InlineItem> run, ComputedStyle style)
    {
        if (run.Count == 0)
        {
            return;
        }

        WriteParagraph(container, run, style, 0, keepTogether: false);
        run.Clear();
    }

    private void WriteParagraph(ContainerBuilder container, List<InlineItem> run, ComputedStyle style, int level, bool keepTogether)
    {
        List<InlineItem> segments = Normalize(run);
        if (segments.Count == 0)
        {
            return;
        }

        if (_pendingImageFallback)
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "images beside text (placed between paragraphs)");
            _pendingImageFallback = false;
        }

        BeforeContent(container);
        ParagraphElement paragraph = level > 0
            ? container.Heading(level, t => Emit(t, segments))
            : container.Paragraph(t => Emit(t, segments));
        _ = paragraph.Style(ParagraphStyle(style) with { SpaceBefore = TakePending(), SpaceAfter = Length.Zero });
        if (keepTogether)
        {
            _ = paragraph.KeepTogether();
        }

        if (TakeId() is { } id)
        {
            _ = paragraph.Id(id);
        }

        Emitted();
    }

    /// <summary>Writes a page break a block asked for, before the content that follows it.</summary>
    private void BeforeContent(ContainerBuilder container)
    {
        if (_breakPending)
        {
            container.PageBreak();
            _breakPending = false;
            _pending = 0;
        }
    }

    private double TakePending()
    {
        double pending = _pending;
        _pending = 0;
        return pending;
    }

    private string? TakeId()
    {
        while (_pendingIds.TryDequeue(out string? id))
        {
            if (_usedIds.Add(id))
            {
                return id;
            }
        }

        return null;
    }

    private void Emitted()
    {
        _emitted = true;
        _pendingImageFallback = false;
    }

    // Inline content.

    /// <summary>A piece of inline content: text with its style and link, or a line break (text "\n" when forced, empty at a block's edge).</summary>
    private readonly record struct InlineItem(string Text, ComputedStyle Style, string? Href, bool IsBreak);

    private void Collect(HtmlElement element, ComputedStyle style, string? href, List<InlineItem> items, int depth)
    {
        if (depth > 256)
        {
            return;
        }

        switch (element.Name)
        {
            case "br":
                items.Add(new InlineItem("\n", style, href, true));
                return;
            case "img":
                Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "images inside inline elements (alternate text shown)");
                if (element.GetAttribute("alt") is { Length: > 0 } alt)
                {
                    items.Add(new InlineItem(alt, style, href, false));
                }

                return;
            case "a" when element.GetAttribute("href") is { } link:
                href = link.Trim();
                break;
            case "wbr":
                return;
        }

        if (AnchorOf(element) is { } id && !_usedIds.Contains(id) && _pendingIds.Count < 64)
        {
            _pendingIds.Enqueue(id);
        }

        if (style.Display == CssDisplay.InlineBlock)
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "display: inline-block (laid out inline)");
        }

        bool block = style.Display is not (CssDisplay.Inline or CssDisplay.InlineBlock);
        if (block)
        {
            items.Add(new InlineItem(string.Empty, style, href, true));
        }

        for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is HtmlText text)
            {
                items.Add(new InlineItem(text.Text, style, href, false));
            }
            else if (node is HtmlElement child && StyleOf(child) is { Display: not CssDisplay.None } childStyle)
            {
                if (IgnoredElements.Contains(child.Name))
                {
                    Report.Add(LayoutDiagnostics.HtmlElementIgnored, child.Name);
                    continue;
                }

                Collect(child, childStyle, href, items, depth + 1);
            }
        }

        if (block)
        {
            items.Add(new InlineItem(string.Empty, style, href, true));
        }
    }

    /// <summary>
    /// Applies white-space processing (CSS 2.1 §16.6.1) and text-transform across the run: collapsible white space becomes one space,
    /// spaces at the start and end of lines go, preserved line feeds become breaks. Returns the pieces to write; empty when the run
    /// holds nothing visible.
    /// </summary>
    private static List<InlineItem> Normalize(List<InlineItem> run)
    {
        var result = new List<InlineItem>(run.Count);
        bool lineStart = true;
        bool spacePending = false;
        bool visible = false;
        foreach (InlineItem item in run)
        {
            if (item.IsBreak)
            {
                // A <br> or a preserved line feed always breaks; the edge of a block inside an inline only ends a line that has content.
                if (item.Text.Length > 0 || !lineStart)
                {
                    result.Add(item);
                    lineStart = true;
                    spacePending = false;
                    visible |= item.Text.Length > 0;
                }

                continue;
            }

            CssWhiteSpace mode = item.Style.WhiteSpace;
            bool preserveSpaces = mode is CssWhiteSpace.Pre or CssWhiteSpace.PreWrap;
            bool preserveBreaks = preserveSpaces || mode == CssWhiteSpace.PreLine;
            var text = new StringBuilder(item.Text.Length);
            foreach (char c in item.Text)
            {
                if (c == '\n' && preserveBreaks)
                {
                    Flush(text, item, result);
                    result.Add(item with { Text = "\n", IsBreak = true });
                    spacePending = false;
                    lineStart = true;
                    continue;
                }

                if (c == '\r')
                {
                    continue;
                }

                if (c is ' ' or '\t' or '\n' or '\f')
                {
                    if (preserveSpaces)
                    {
                        _ = text.Append(c == '\t' ? "    " : " ");
                        lineStart = false;
                    }
                    else if (!lineStart)
                    {
                        spacePending = true;
                    }

                    continue;
                }

                if (spacePending)
                {
                    _ = text.Append(' ');
                    spacePending = false;
                }

                _ = text.Append(c);
                lineStart = false;
                visible = true;
            }

            Flush(text, item, result);
        }

        // A block's last line break draws no empty line (CSS 2.1 §16.6.1: the end of a line); block-edge breaks there go too.
        while (result.Count > 0 && result[^1].IsBreak && result[^1].Text.Length == 0)
        {
            result.RemoveAt(result.Count - 1);
        }

        if (result.Count > 0 && result[^1].IsBreak)
        {
            result.RemoveAt(result.Count - 1);
        }

        return visible && result.Count > 0 ? result : [];

        static void Flush(StringBuilder text, InlineItem item, List<InlineItem> result)
        {
            if (text.Length > 0)
            {
                result.Add(item with { Text = Transform(text.ToString(), item.Style.TextTransform) });
                _ = text.Clear();
            }
        }
    }

    private static string Transform(string text, CssTextTransform transform) => transform switch
    {
        CssTextTransform.Uppercase => text.ToUpperInvariant(),
        CssTextTransform.Lowercase => text.ToLowerInvariant(),
        CssTextTransform.Capitalize => Capitalize(text),
        _ => text,
    };

    private static string Capitalize(string text)
    {
        var builder = new StringBuilder(text);
        bool wordStart = true;
        for (int i = 0; i < builder.Length; i++)
        {
            char c = builder[i];
            if (char.IsLetter(c))
            {
                if (wordStart)
                {
                    builder[i] = char.ToUpperInvariant(c);
                }

                wordStart = false;
            }
            else
            {
                wordStart = c is ' ' or ' ' or '-';
            }
        }

        return builder.ToString();
    }

    private void Emit(TextBuilder text, List<InlineItem> segments)
    {
        int i = 0;
        while (i < segments.Count)
        {
            InlineItem item = segments[i];
            if (item.IsBreak)
            {
                text.LineBreak();
                i++;
                continue;
            }

            if (item.Href is { } href)
            {
                var label = new StringBuilder(item.Text);
                int j = i + 1;
                while (j < segments.Count && !segments[j].IsBreak && segments[j].Href == href)
                {
                    _ = label.Append(segments[j].Text);
                    j++;
                }

                _ = Link(text, label.ToString(), href).Style(SpanStyle(item.Style));
                i = j;
                continue;
            }

            _ = text.Text(item.Text).Style(SpanStyle(item.Style));
            i++;
        }
    }

    private SpanElement Link(TextBuilder text, string label, string href)
    {
        if (_conversion.Scope is { } scope && scope.ResolveLink(href) is { Handled: true } scoped)
        {
            return scoped.Anchor is { } anchor ? text.Link(label, anchor) : text.Text(label);
        }

        if (href.StartsWith('#'))
        {
            string target = Uri.UnescapeDataString(href[1..]);
            return target.Length > 0 ? text.Link(label, target) : text.Text(label);
        }

        if (_conversion.Resources.Resolve(href) is { IsAbsoluteUri: true } uri && uri.Scheme is "http" or "https" or "mailto" or "tel" or "ftp" or "file")
        {
            return text.Link(label, uri);
        }

        return text.Text(label);
    }

    // Styles.

    /// <summary>The span style of <paramref name="style"/>: font, size, weight, slant, color and decorations.</summary>
    public Style SpanStyle(ComputedStyle style) => new()
    {
        FontFamily = _fonts.Resolve(style.FontFamilies),
        FontSize = Math.Clamp(style.FontSize, 0.5, 1600),
        Bold = style.Bold,
        Italic = style.Italic,
        Color = ToPdf(style.Color),
        Underline = style.Underline,
        StrikeThrough = style.LineThrough,
        Language = style.Language,
    };

    private Style ParagraphStyle(ComputedStyle style) => SpanStyle(style) with
    {
        Alignment = style.TextAlign switch
        {
            CssTextAlign.Center => TextAlignment.Center,
            CssTextAlign.Right => TextAlignment.Right,
            CssTextAlign.Justify => TextAlignment.Justify,
            _ => TextAlignment.Left,
        },
        LineHeight = style.LineHeight > 0 ? Math.Clamp(style.LineHeight, 0.5, 10) : null,
        FirstLineIndent = style.TextIndent > 0 ? Math.Min(style.TextIndent, _contentWidth / 2) : null,
    };

    /// <summary>Converts a CSS color to a device RGB color, blending a translucent one over white paper.</summary>
    internal static PdfColor ToPdf(CssColor color)
    {
        double alpha = Math.Clamp(color.Alpha, 0, 1);
        return PdfColor.FromRgb(
            (float)((color.Red * alpha) + (1 - alpha)),
            (float)((color.Green * alpha) + (1 - alpha)),
            (float)((color.Blue * alpha) + (1 - alpha)));
    }

    // Lists.

    private void List(ContainerBuilder container, HtmlElement element, ComputedStyle style, int depth)
    {
        var items = new List<HtmlElement>();
        foreach (HtmlElement child in element.Elements())
        {
            ComputedStyle childStyle = StyleOf(child);
            if (childStyle.Display == CssDisplay.None)
            {
                continue;
            }

            if (child.Name == "li" || childStyle.Display == CssDisplay.ListItem)
            {
                items.Add(child);
            }
            else
            {
                Report.Add(LayoutDiagnostics.HtmlLayoutFallback, element.Name + " children other than li (left out)");
            }
        }

        if (items.Count == 0)
        {
            return;
        }

        BeforeContent(container);
        double before = TakePending();
        ListElement list = container.List(builder =>
        {
            foreach (HtmlElement item in items)
            {
                builder.Item(inner =>
                {
                    double saved = _pending;
                    _pending = 0;
                    Blocks(inner, item, StyleOf(item), depth + 1);
                    _pending = saved;
                });
            }
        });
        _ = list.Style(SpanStyle(style) with { SpaceBefore = before, SpaceAfter = Length.Zero });
        _ = style.ListStyleType switch
        {
            "decimal" or "decimal-leading-zero" => list.Numbering(ListNumbering.Decimal),
            "lower-alpha" or "lower-latin" => list.Numbering(ListNumbering.LowerAlpha),
            "upper-alpha" or "upper-latin" => list.Numbering(ListNumbering.UpperAlpha),
            "lower-roman" => list.Numbering(ListNumbering.LowerRoman),
            "upper-roman" => list.Numbering(ListNumbering.UpperRoman),
            "circle" => list.Bullet("◦"),
            "square" => list.Bullet("▪"),
            "none" => list.Bullet(" "),
            "disc" => list.Bullet("•"),
            _ => UnsupportedMarker(list, style.ListStyleType),
        };

        if (element.Name == "ol" && element.GetAttribute("start") is { } start && int.TryParse(start.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int first) && first >= 1)
        {
            _ = list.StartAt(Math.Min(first, 1_000_000));
        }

        if (style.AvoidBreakInside)
        {
            _ = list.KeepTogether();
        }

        Emitted();
    }

    private ListElement UnsupportedMarker(ListElement list, string type)
    {
        Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "list-style-type: " + type);
        return element(list);

        static ListElement element(ListElement l) => l.Bullet("•");
    }

    // Images.

    /// <summary>
    /// The image source of <paramref name="data"/>, or null when it is in no supported format or its data is damaged. The builder
    /// decodes images only when it lays the document out, where a damaged image would throw, so the image is laid out once on its
    /// own first (untrusted input).
    /// </summary>
    private static ImageSource? Decodable(ReadOnlyMemory<byte> data)
    {
        try
        {
            ImageSource source = ImageSource.FromBytes(data);
            bool svg = IsSvg(data.Span);
            using PdfDocument trial = PdfDocument.Create(builder => builder.Content(c =>
            {
                if (svg)
                {
                    _ = c.Svg(source, "Image", 10, 10);
                }
                else
                {
                    _ = c.DecorativeImage(source).Size(10, 10);
                }
            }));
            return source;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or StackOverflowException or InsufficientExecutionStackException))
        {
            return null;
        }
    }

    private void Image(ContainerBuilder container, HtmlElement element, ComputedStyle style, ComputedStyle parentStyle)
    {
        string? alt = element.GetAttribute("alt");
        ReadOnlyMemory<byte>? bytes = element.GetAttribute("src") is { } src ? _conversion.Resources.Load(src) : null;
        ImageSource? source = null;
        if (bytes is { } data)
        {
            source = Decodable(data);
            if (source is null)
            {
                Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "an image in an unsupported format or with damaged data");
            }
        }

        if (source is null)
        {
            if (alt is { Length: > 0 })
            {
                WriteParagraph(container, [new InlineItem(alt, style, null, false)], parentStyle, 0, keepTogether: false);
            }

            return;
        }

        BeforeContent(container);
        double width = !double.IsNaN(style.Width) ? style.Width : !double.IsNaN(style.WidthPercent) ? style.WidthPercent * _contentWidth / 100 : double.NaN;
        double height = style.Height;
        width = double.IsNaN(width) ? width : Math.Clamp(width, 1, 14_400);
        height = double.IsNaN(height) ? height : Math.Clamp(height, 1, 14_400);
        bool svg = IsSvg(bytes!.Value.Span);
        if (svg)
        {
            string text = alt is { Length: > 0 } ? alt : "Image";
            if (alt is null)
            {
                Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "img without alt");
            }

            DrawingElement drawing = container.Svg(source, text, double.IsNaN(width) ? null : width, double.IsNaN(height) ? null : height);
            _ = drawing.SpaceBefore(TakePending()).SpaceAfter(0);
            Emitted();
            return;
        }

        ImageElement image;
        if (alt is null)
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "img without alt (marked decorative)");
            image = container.DecorativeImage(source);
        }
        else if (alt.Trim().Length == 0)
        {
            image = container.DecorativeImage(source);
        }
        else
        {
            image = container.Image(source, alt);
        }

        if (!double.IsNaN(width) && !double.IsNaN(height))
        {
            _ = image.Size(width, height);
        }
        else if (!double.IsNaN(width))
        {
            _ = image.Width(width);
        }
        else if (!double.IsNaN(height))
        {
            _ = image.Height(height);
        }

        _ = parentStyle.TextAlign switch
        {
            CssTextAlign.Center => image.AlignCenter(),
            CssTextAlign.Right => image.AlignRight(),
            _ => image.AlignLeft(),
        };
        _ = image.SpaceBefore(TakePending()).SpaceAfter(0);
        if (TakeId() is { } id)
        {
            _ = image.Id(id);
        }

        Emitted();
        _pendingImageFallback = false;
    }

    /// <summary>Whether <paramref name="span"/> holds SVG markup.</summary>
    private static bool IsSvg(ReadOnlySpan<byte> span)
    {
        int i = 0;
        while (i < span.Length && i < 1024 && span[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF)
        {
            i++;
        }

        ReadOnlySpan<byte> rest = span[i..];
        return rest.StartsWith("<svg"u8) || rest.StartsWith("<?xml"u8) || rest.StartsWith("<!DOCTYPE svg"u8);
    }

    // Tables.

    private void Table(ContainerBuilder container, HtmlElement element, ComputedStyle style, int depth)
    {
        var header = new List<HtmlElement>();
        var body = new List<HtmlElement>();
        var footer = new List<HtmlElement>();
        var columns = new List<HtmlElement>();
        HtmlElement? caption = null;
        foreach (HtmlElement child in element.Elements())
        {
            ComputedStyle childStyle = StyleOf(child);
            if (childStyle.Display == CssDisplay.None)
            {
                continue;
            }

            switch (child.Name)
            {
                case "caption":
                    caption ??= child;
                    break;
                case "colgroup":
                    columns.AddRange(child.Elements().Where(static c => c.Name == "col"));
                    if (!child.Elements().Any(static c => c.Name == "col"))
                    {
                        columns.Add(child);
                    }

                    break;
                case "col":
                    columns.Add(child);
                    break;
                case "thead":
                    header.AddRange(Rows(child));
                    break;
                case "tfoot":
                    footer.AddRange(Rows(child));
                    break;
                case "tbody":
                    body.AddRange(Rows(child));
                    break;
                case "tr":
                    body.Add(child);
                    break;
                default:
                    Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "content directly inside table (left out)");
                    break;
            }
        }

        List<HtmlElement> rows = [.. header, .. body, .. footer];
        if (rows.Count == 0)
        {
            return;
        }

        int columnCount = CountColumns(rows);
        if (columnCount == 0)
        {
            return;
        }

        ColumnWidth[] widths = ColumnWidths(columns, rows[0], columnCount);
        BeforeContent(container);
        double before = TakePending();
        string? id = TakeId();
        HtmlElement? firstCell = rows.SelectMany(static r => r.Elements()).FirstOrDefault(static c => c.Name is "td" or "th");
        TableElement table = container.Table(builder =>
        {
            builder.Columns(widths);
            // A row span ends with its row group: the header rows, or the body and footer rows the layout keeps as one (HTML Standard
            // §4.9.12); the layout refuses a span past them.
            foreach ((HtmlElement row, int index) in header.Select(static (row, index) => (row, index)))
            {
                int limit = header.Count - index;
                Row(builder.Header(r => Cells(r, row, columnCount, depth, limit)), row);
            }

            List<HtmlElement> rest = [.. body, .. footer];
            foreach ((HtmlElement row, int index) in rest.Select(static (row, index) => (row, index)))
            {
                int limit = rest.Count - index;
                Row(builder.Row(r => Cells(r, row, columnCount, depth, limit)), row);
            }
        });

        _ = table.SpaceBefore(before).SpaceAfter(0).HeaderBackground(null).RepeatHeaderRows(true);
        (double borderWidth, CssColor? borderColor) = TableBorderOf(style, firstCell is null ? null : StyleOf(firstCell));
        _ = borderWidth > 0 ? table.Border(new TableBorder(borderWidth, ToPdf(borderColor ?? style.Color))) : table.Border(TableBorder.None);
        if (firstCell is not null)
        {
            _ = table.Padding(StyleOf(firstCell).Padding[3]);
        }

        double width = !double.IsNaN(style.Width) ? style.Width : !double.IsNaN(style.WidthPercent) && style.WidthPercent < 100 ? style.WidthPercent * _contentWidth / 100 : double.NaN;
        if (!double.IsNaN(width) && width > 0)
        {
            _ = table.Width(Math.Min(width, _contentWidth));
        }

        if (element.GetAttribute("align")?.Trim().ToLowerInvariant() is "center")
        {
            _ = table.AlignCenter();
        }

        if (caption is not null && InlineText(caption) is { Length: > 0 } captionText)
        {
            _ = table.Caption(captionText);
        }

        if (id is not null)
        {
            _ = table.Id(id);
        }

        if (style.AvoidBreakInside)
        {
            _ = table.KeepTogether();
        }

        if (style.Background is { IsTransparent: false })
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color on table (use rows or cells)");
        }

        Emitted();
    }

    private IEnumerable<HtmlElement> Rows(HtmlElement group) =>
        group.Elements().Where(r => r.Name == "tr" && StyleOf(r).Display != CssDisplay.None);

    private static IEnumerable<HtmlElement> CellsOf(HtmlElement row) => row.Elements().Where(static c => c.Name is "td" or "th");

    private static int Span(HtmlElement cell, string attribute, int max) =>
        cell.GetAttribute(attribute) is { } text && int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int span) && span >= 1 ? Math.Min(span, max) : 1;

    /// <summary>The column count of the row grid, with cells spanning rows occupying the rows below (HTML Standard §4.9.12).</summary>
    private int CountColumns(List<HtmlElement> rows)
    {
        const int maxColumns = 200;
        var occupied = new List<int>();
        int columns = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            int column = 0;
            foreach (HtmlElement cell in CellsOf(rows[r]))
            {
                while (column < occupied.Count && occupied[column] > 0)
                {
                    column++;
                }

                int colspan = Span(cell, "colspan", maxColumns);
                int rowspan = Span(cell, "rowspan", rows.Count - r);
                for (int c = column; c < column + colspan && c < maxColumns; c++)
                {
                    while (occupied.Count <= c)
                    {
                        occupied.Add(0);
                    }

                    occupied[c] = Math.Max(occupied[c], rowspan);
                }

                column += colspan;
            }

            columns = Math.Max(columns, Math.Max(column, occupied.FindLastIndex(static o => o > 0) + 1));
            for (int c = 0; c < occupied.Count; c++)
            {
                occupied[c] = Math.Max(0, occupied[c] - 1);
            }
        }

        if (columns > maxColumns)
        {
            Report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"table columns (limit {maxColumns})");
        }

        return Math.Min(columns, maxColumns);
    }

    private ColumnWidth[] ColumnWidths(List<HtmlElement> columns, HtmlElement firstRow, int count)
    {
        var widths = new ColumnWidth[count];
        Array.Fill(widths, ColumnWidth.Auto);
        int index = 0;
        foreach (HtmlElement col in columns)
        {
            int span = Span(col, "span", count);
            ColumnWidth? width = WidthOf(StyleOf(col));
            for (int i = 0; i < span && index < count; i++, index++)
            {
                if (width is { } w)
                {
                    widths[index] = w;
                }
            }
        }

        index = 0;
        foreach (HtmlElement cell in CellsOf(firstRow))
        {
            int span = Span(cell, "colspan", count);
            if (span == 1 && index < count && widths[index].Kind == ColumnWidthKind.Auto && WidthOf(StyleOf(cell)) is { } w)
            {
                widths[index] = w;
            }

            index += span;
        }

        return widths;
    }

    private static ColumnWidth? WidthOf(ComputedStyle style) =>
        !double.IsNaN(style.Width) && style.Width > 0 ? ColumnWidth.Fixed(Math.Min(style.Width, 14_400))
        : !double.IsNaN(style.WidthPercent) && style.WidthPercent > 0 ? ColumnWidth.Percent(Math.Min(style.WidthPercent, 100))
        : null;

    private static (double Width, CssColor? Color) TableBorderOf(ComputedStyle table, ComputedStyle? cell)
    {
        double width = Math.Max(Math.Max(table.UsedBorder(0), table.UsedBorder(1)), Math.Max(table.UsedBorder(2), table.UsedBorder(3)));
        if (width > 0)
        {
            return (width, table.BorderColor[0]);
        }

        if (cell is not null)
        {
            width = Math.Max(Math.Max(cell.UsedBorder(0), cell.UsedBorder(1)), Math.Max(cell.UsedBorder(2), cell.UsedBorder(3)));
            return (width, cell.BorderColor[0] ?? cell.Color);
        }

        return (0, null);
    }

    private void Row(RowElement row, HtmlElement element)
    {
        ComputedStyle style = StyleOf(element);
        if (style.Background is { IsTransparent: false } background)
        {
            _ = row.Background(ToPdf(background));
        }

        if (style.AvoidBreakInside)
        {
            _ = row.KeepTogether();
        }
    }

    private void Cells(RowBuilder row, HtmlElement element, int columnCount, int depth, int spanLimit)
    {
        int written = 0;
        foreach (HtmlElement cellElement in CellsOf(element))
        {
            if (written >= columnCount)
            {
                break;
            }

            ComputedStyle style = StyleOf(cellElement);
            void Content(ContainerBuilder inner)
            {
                double saved = _pending;
                _pending = 0;
                Blocks(inner, cellElement, style, depth + 1);
                _pending = saved;
            }

            CellElement cell = cellElement.Name == "th" ? row.HeaderCell(Content) : row.Cell(Content);
            int colspan = Math.Min(Span(cellElement, "colspan", columnCount), columnCount - written);
            if (colspan > 1)
            {
                _ = cell.ColumnSpan(colspan);
            }

            int rowspan = Span(cellElement, "rowspan", spanLimit);
            if (rowspan > 1)
            {
                _ = cell.RowSpan(rowspan);
            }

            if (style.Background is { IsTransparent: false } background)
            {
                _ = cell.Background(ToPdf(background));
            }

            _ = style.TextAlign switch
            {
                CssTextAlign.Center => cell.AlignCenter(),
                CssTextAlign.Right => cell.AlignRight(),
                _ => cell.AlignLeft(),
            };
            _ = cell.Padding(Math.Clamp(Math.Max(style.Padding[3], style.Padding[0]), 0, 144));
            written += colspan;
        }
    }

    private string InlineText(HtmlElement element)
    {
        var items = new List<InlineItem>();
        Collect(element, StyleOf(element), null, items, 0);
        return string.Concat(Normalize(items).Select(static i => i.IsBreak ? " " : i.Text)).Trim();
    }
}
