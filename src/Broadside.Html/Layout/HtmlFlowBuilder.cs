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
    private double _contentWidth;
    private readonly Dictionary<HtmlElement, ComputedStyle> _styles = [];
    private readonly HashSet<string> _usedIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _pendingIds = new();
    private readonly FontCatalog _fonts;
    private readonly double _rootFontSize;
    private readonly Dictionary<HtmlElement, LoadedImage?> _images = [];
    private readonly Dictionary<string, ImageSource?> _backgrounds = new(StringComparer.Ordinal);
    private readonly Dictionary<HtmlElement, bool> _tableFrames = [];
    private double _pending;
    private double _available;
    private bool _emitted;
    private bool _breakPending;
    private bool _marginTaken;

    /// <summary>Creates a builder over <paramref name="conversion"/>'s document.</summary>
    public HtmlFlowBuilder(HtmlConversion conversion, StyleResolver resolver, double contentWidth)
    {
        _conversion = conversion;
        _resolver = resolver;
        _contentWidth = contentWidth;
        _fonts = new FontCatalog(conversion);
        _available = contentWidth;
        ComputedStyle root = StyleOf(conversion.Document.Root);
        _rootFontSize = root.FontSize;
    }

    private ConversionReport Report => _conversion.Report;

    /// <summary>Lays the body out into <paramref name="container"/>.</summary>
    public void Build(ContainerBuilder container)
    {
        Prepare();
        BuildRun(container, new PageRun(string.Empty, null, null), _contentWidth, documentStart: true);
    }

    /// <summary>A run of the body's children on one page type: from <see cref="From"/> (null for the first child) up to <see cref="Until"/> (null for the end).</summary>
    /// <param name="Name">The page type name; the empty string for unnamed pages.</param>
    /// <param name="From">The first node of the run, or null for the body's first child.</param>
    /// <param name="Until">The node after the run, or null for the end of the body.</param>
    public sealed record PageRun(string Name, HtmlNode? From, HtmlNode? Until);

    /// <summary>
    /// Splits the body's children into runs of one page type (CSS Paged Media Module Level 3 §8.1): a child's type is its <c>page</c>, or
    /// its nearest ancestor's that is not <c>auto</c>, or the empty string. A different <c>page</c> deeper inside a child is reported and
    /// follows the child's.
    /// </summary>
    public IReadOnlyList<PageRun> PageRuns()
    {
        HtmlElement body = _conversion.Document.Body;
        string bodyPage = StyleOf(body).Page ?? StyleOf(_conversion.Document.Root).Page ?? string.Empty;
        var runs = new List<PageRun>();
        string current = bodyPage;
        HtmlNode? start = body.FirstChild;
        bool seen = false;
        for (HtmlNode? node = body.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is not HtmlElement element || StyleOf(element) is not { Display: not CssDisplay.None } style)
            {
                continue;
            }

            string page = style.Page ?? bodyPage;
            if (DeeperPage(element, page))
            {
                Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "page on elements inside the body's children (the child's page used)");
            }

            if (!seen)
            {
                // The first page's type is that of the first box (CSS Paged Media Module Level 3 §8.1).
                (current, seen) = (page, true);
            }
            else if (page != current)
            {
                runs.Add(new PageRun(current, start, node));
                (current, start) = (page, node);
            }
        }

        runs.Add(new PageRun(current, start, null));
        return runs;
    }

    /// <summary>Whether an element inside <paramref name="element"/> names a page other than <paramref name="page"/>.</summary>
    private bool DeeperPage(HtmlElement element, string page)
    {
        var stack = new Stack<HtmlElement>(element.Elements());
        while (stack.Count > 0)
        {
            HtmlElement next = stack.Pop();
            ComputedStyle style = StyleOf(next);
            if (style.Display == CssDisplay.None)
            {
                continue;
            }

            if (style.Page is { } named && named != page)
            {
                return true;
            }

            foreach (HtmlElement child in next.Elements())
            {
                stack.Push(child);
            }
        }

        return false;
    }

    /// <summary>Lays <paramref name="run"/> of the body out into <paramref name="container"/>, a page area <paramref name="contentWidth"/> wide.</summary>
    public void BuildRun(ContainerBuilder container, PageRun run, double contentWidth, bool documentStart)
    {
        HtmlElement body = _conversion.Document.Body;
        ComputedStyle bodyStyle = StyleOf(body);
        _contentWidth = contentWidth;
        _available = contentWidth;
        _breakPending = false;
        _emitted = false;
        _marginTaken = false;
        _pending = documentStart ? bodyStyle.Padding[0] : 0;
        if (documentStart && _conversion.Scope is { } scope)
        {
            _pendingIds.Enqueue(scope.StartAnchor);
        }

        Blocks(container, body, bodyStyle, 0, run.From, run.Until);
    }

    /// <summary>Reports what the page itself does not draw and inserts the generated content, once before the body is laid out.</summary>
    public void Prepare()
    {
        HtmlElement body = _conversion.Document.Body;
        ComputedStyle rootStyle = StyleOf(_conversion.Document.Root);
        ComputedStyle bodyStyle = StyleOf(body);

        // The page margins stand for the canvas; the body's margin (8px by default) is not added again, its padding is.
        if (rootStyle.Background is { IsTransparent: false } || bodyStyle.Background is { IsTransparent: false })
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color on the page");
        }

        if (rootStyle.BackgroundImage is not null || bodyStyle.BackgroundImage is not null)
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-image on the page");
        }

        if (HasBorder(bodyStyle) || HasBorder(rootStyle))
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "border on the page (html and body)");
        }

        if (_resolver.HasPseudoElementRules)
        {
            new GeneratedContent(StyleOf, (element, style) => _styles[element] = style, Report).Generate(body);
        }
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

    private void Blocks(ContainerBuilder container, HtmlElement parent, ComputedStyle parentStyle, int depth, HtmlNode? from = null, HtmlNode? until = null)
    {
        var run = new List<InlineItem>();
        for (HtmlNode? node = from ?? parent.FirstChild; node is not null && node != until; node = node.NextSibling)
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
                Collect(element, style, null, run, 0, role: null);
            }
        }

        FlushRun(container, run, parentStyle);
    }

    private static bool IsBlockLevel(HtmlElement element, ComputedStyle style) =>
        element.Name is "hr" || style.Display is not (CssDisplay.Inline or CssDisplay.InlineBlock);

    /// <summary>Whether <paramref name="style"/> paints a background: a color or an image (CSS 2.1 §14.2).</summary>
    private static bool HasBackground(ComputedStyle style) => style.Background is { IsTransparent: false } || style.BackgroundImage is not null;

    /// <summary>
    /// Whether a table draws a box of its own around its cells: a background, or a border in the separated borders model (CSS 2.1
    /// §17.6.1) with padding inside it or that the edge cells cannot draw on their outer sides (<see cref="TableFrameFitsCells"/>). Laid out as a box, the table
    /// is measured and laid out once more per page it spans, so a border the cells can draw is drawn by them.
    /// </summary>
    private bool IsBoxedTable(HtmlElement element, ComputedStyle style) =>
        HasBackground(style) || (!style.BorderCollapse && HasBorder(style) && (style.Padding.Any(static p => p > 0) || !TableFrameFitsCells(element)));

    /// <summary>
    /// Whether, in the separated borders model, the table's border can be drawn as the outer sides of its edge cells: every row reaches
    /// the last column and no edge cell has a border of its own on an outer side. Adjacent to the cells, as the converter has no
    /// <c>border-spacing</c>, the two are drawn alike.
    /// </summary>
    private bool TableFrameFitsCells(HtmlElement element)
    {
        if (_tableFrames.TryGetValue(element, out bool fits))
        {
            return fits;
        }

        List<HtmlElement> rows = [];
        int headerCount = 0;
        foreach (string group in (string[])["thead", "tbody", "tfoot"])
        {
            foreach (HtmlElement child in element.Elements())
            {
                if (StyleOf(child).Display == CssDisplay.None)
                {
                    continue;
                }

                if (child.Name == group)
                {
                    rows.AddRange(Rows(child));
                }
                else if (group == "tbody" && child.Name == "tr")
                {
                    rows.Add(child);
                }
            }

            if (group == "thead")
            {
                headerCount = rows.Count;
            }
        }

        fits = true;
        int columnCount = rows.Count == 0 ? 0 : CountColumns(rows);
        if (columnCount > 0)
        {
            int[] spanLimits = [.. Enumerable.Range(0, rows.Count).Select(r => r < headerCount ? headerCount - r : rows.Count - r)];
            List<GridCell> cells = PlaceCells(rows, columnCount, spanLimits, out GridCell?[][] owners);
            fits = owners.All(row => row[columnCount - 1] is not null) && cells.All(cell =>
                (cell.Row != 0 || cell.Style.UsedBorder(0) <= 0)
                && (cell.Column + cell.ColumnSpan < columnCount || cell.Style.UsedBorder(1) <= 0)
                && (cell.Row + cell.RowSpan < rows.Count || cell.Style.UsedBorder(2) <= 0)
                && (cell.Column != 0 || cell.Style.UsedBorder(3) <= 0));
        }

        _tableFrames[element] = fits;
        return fits;
    }

    private static bool HasBorder(ComputedStyle style) => style.UsedBorder(0) + style.UsedBorder(1) + style.UsedBorder(2) + style.UsedBorder(3) > 0;

    /// <summary>Whether a block draws a box of its own: a background, a border, or a size (CSS 2.1 §8.1, §10.2 to §10.7).</summary>
    private static bool IsBoxed(HtmlElement element, ComputedStyle style) =>
        HasBackground(style) || HasBorder(style)
        || (element.Name != "img" && (!double.IsNaN(style.Width) || !double.IsNaN(style.WidthPercent) || style.MinWidth.IsSet || style.MaxWidth.IsSet
            || !double.IsNaN(style.Height) || !double.IsNaN(style.MinHeight) || !double.IsNaN(style.MaxHeight)));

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

        if (_marginTaken)
        {
            // The margin already collapsed through the top of the box this block opens (CSS 2.1 §8.3.1).
            _marginTaken = false;
        }
        else
        {
            _pending = Math.Max(_pending, Math.Max(0, style.Margin[0]));
        }

        if (element.Name is "table" ? IsBoxedTable(element, style) : element.Name != "hr" && IsBoxed(element, style))
        {
            if (depth < MaxGroupDepth)
            {
                Box(container, element, style, parentStyle, depth);
                if (style.BreakAfter == CssBreak.Page && _emitted)
                {
                    _breakPending = true;
                }

                return;
            }

            Report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"group nesting (limit {MaxGroupDepth}; deeper borders, backgrounds and sizes are not drawn)");
        }

        switch (element.Name)
        {
            case "hr":
                BeforeContent(container);
                RuleElement rule = container.Rule().SpaceBefore(TakePending()).SpaceAfter(0);
                if (SideOf(style, 0) is { Width: > 0 } line)
                {
                    // The rule is the top border of the hr: its width, style and color (CSS 2.1 §8.5).
                    _ = rule.Thickness(line.Width).LineStyle(line.Style);
                    if (style.BorderColor[0] is not null && line.Color is { } lineColor)
                    {
                        _ = rule.Color(lineColor);
                    }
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
        double left = Indent(style, 3), right = Indent(style, 1);
        double available = _available;
        _available = Math.Max(1, available - left - right);
        GroupElement group = container.Group(inner =>
        {
            Blocks(inner, element, style, depth + 1);
            if (bottom > 0)
            {
                inner.Spacer(_pending + bottom);
                _pending = 0;
            }
        });
        _available = available;
        _ = group.Role(RoleOf(element));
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

    private static string RoleOf(HtmlElement element) => element.Name switch { "section" or "article" => "Sect", "aside" => "Aside", _ => "Div" };

    /// <summary>The border, background, padding and corner radius of <paramref name="style"/> (CSS 2.1 §8.4, §8.5 and §14.2).</summary>
    private BoxDecoration DecorationOf(HtmlElement element, ComputedStyle style)
    {
        var decoration = new BoxDecoration
        {
            Top = SideOf(style, 0),
            Right = SideOf(style, 1),
            Bottom = SideOf(style, 2),
            Left = SideOf(style, 3),
            Background = style.Background is { IsTransparent: false } background ? ToPdf(background) : null,
            Padding = new CellPadding(Clamp(style.Padding[0]), Clamp(style.Padding[1]), Clamp(style.Padding[2]), Clamp(style.Padding[3])),
            CornerRadius = Math.Clamp(style.BorderRadius[0], 0, 14_400),
            BackgroundImage = BackgroundImageOf(style),
            BackgroundRepeat = style.BackgroundRepeat switch
            {
                "repeat-x" => BackgroundRepeat.RepeatX,
                "repeat-y" => BackgroundRepeat.RepeatY,
                "no-repeat" => BackgroundRepeat.NoRepeat,
                _ => BackgroundRepeat.Repeat,
            },
        };
        if (style.BorderRadius[1] != style.BorderRadius[0] || style.BorderRadius[2] != style.BorderRadius[0] || style.BorderRadius[3] != style.BorderRadius[0])
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "border-radius with different corners on " + element.Name + " (the top-left radius on every corner)");
        }

        return decoration;

        static double Clamp(double value) => Math.Clamp(value, 0, 14_400);
    }

    /// <summary>
    /// The raster image <c>background-image</c> names, loaded once per URI, or null for none, an image that does not load, or SVG
    /// (CSS 2.1 §14.2.1). Each case that draws nothing is reported.
    /// </summary>
    private ImageSource? BackgroundImageOf(ComputedStyle style)
    {
        if (style.BackgroundImage is not { } uri)
        {
            return null;
        }

        if (_backgrounds.TryGetValue(uri, out ImageSource? source))
        {
            return source;
        }

        // The resource loader reports a resource it could not load.
        if (_conversion.Resources.Load(uri) is not { } data)
        {
            _backgrounds[uri] = null;
            return null;
        }

        if (IsSvg(data.Span))
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-image in SVG");
        }
        else if (Decodable(data) is { } decoded)
        {
            source = decoded;
        }
        else
        {
            Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "an image in an unsupported format or with damaged data");
        }

        _backgrounds[uri] = source;
        return source;
    }

    private BorderSide SideOf(ComputedStyle style, int side)
    {
        double width = Math.Min(style.UsedBorder(side), 1_440);
        if (width <= 0)
        {
            return BorderSide.None;
        }

        string kind = style.BorderStyle[side];
        BorderLineStyle line = kind switch
        {
            "dashed" => BorderLineStyle.Dashed,
            "dotted" => BorderLineStyle.Dotted,
            "double" => BorderLineStyle.DoubleLine,
            _ => BorderLineStyle.Solid,
        };
        if (kind is "groove" or "ridge")
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "border-style: " + kind + " (drawn solid)");
        }

        CssColor color = style.BorderColor[side] ?? style.Color;
        if (kind is "inset" or "outset" && (side is 0 or 3) == (kind == "inset"))
        {
            // An inset box is shaded on its top and left sides, an outset box on its bottom and right; the shade is the UA's to choose
            // (CSS 2.1 §8.5.3): two thirds of the color.
            color = color with { Red = color.Red * 2 / 3, Green = color.Green * 2 / 3, Blue = color.Blue * 2 / 3 };
        }

        return new BorderSide(width, ToPdf(color), line);
    }

    /// <summary>
    /// A block that draws a box of its own: a group with its decoration and sizes, its margins outside as indents and spacing, its
    /// content inside (CSS 2.1 §8.1). Margins collapse through a top or bottom side with no border or padding (§8.3.1); widths and
    /// heights size the content box unless <c>box-sizing</c> is <c>border-box</c>.
    /// </summary>
    private void Box(ContainerBuilder container, HtmlElement element, ComputedStyle style, ComputedStyle parentStyle, int depth)
    {
        BoxDecoration decoration = DecorationOf(element, style);
        if (element.Name == "table" && style.BorderCollapse)
        {
            // A collapsed table has no padding, and its border belongs to its outer cells (CSS 2.1 §17.6.2): only its background is drawn.
            decoration = new BoxDecoration { Background = decoration.Background, BackgroundImage = decoration.BackgroundImage, BackgroundRepeat = decoration.BackgroundRepeat };
        }

        if (InsetTop(decoration) == 0 && LeadingMargin(element) is > 0 and var leading)
        {
            _pending = Math.Max(_pending, leading);
            _marginTaken = true;
        }

        BeforeContent(container);
        if (_pending > 0)
        {
            container.Spacer(TakePending());
        }

        double marginLeft = Math.Max(0, style.Margin[3]);
        double marginRight = Math.Max(0, style.Margin[1]);
        double available = Math.Max(1, _available - marginLeft - marginRight);
        double horizontal = style.BorderBox ? 0 : decoration.Padding.Left + decoration.Padding.Right + decoration.Left.Width + decoration.Right.Width;
        double vertical = style.BorderBox ? 0 : decoration.Padding.Top + decoration.Padding.Bottom + decoration.Top.Width + decoration.Bottom.Width;
        bool sized = element.Name != "img";
        double width = sized ? Size(!double.IsNaN(style.Width) ? style.Width : style.WidthPercent * available / 100, horizontal) : double.NaN;
        double minWidth = sized ? Size(style.MinWidth.Resolve(available), horizontal) : double.NaN;
        double maxWidth = sized ? Size(style.MaxWidth.Resolve(available), horizontal) : double.NaN;
        double height = sized ? Size(style.Height, vertical) : double.NaN;
        double minHeight = sized ? Size(style.MinHeight, vertical) : double.NaN;
        double maxHeight = sized ? Size(style.MaxHeight, vertical) : double.NaN;
        if (!double.IsNaN(height))
        {
            // A set height is the used height, within the min and max heights; taller content overflows it (CSS 2.1 §10.7).
            height = Math.Max(Math.Min(height, double.IsNaN(maxHeight) ? height : maxHeight), double.IsNaN(minHeight) ? 0 : minHeight);
            (minHeight, maxHeight) = (height, height);
        }

        double used = double.IsNaN(width) ? available : width;
        used = double.IsNaN(maxWidth) ? used : Math.Min(used, maxWidth);
        used = double.IsNaN(minWidth) ? used : Math.Max(used, minWidth);
        double saved = _available;
        _available = Math.Max(1, used - InsetLeft(decoration) - InsetRight(decoration));
        string? role = null;
        double trailing = 0;
        GroupElement group = container.Group(inner =>
        {
            _pending = 0;
            role = BoxContent(inner, element, style, parentStyle, depth + 1);
            _marginTaken = false;
            trailing = _pending;
            _pending = 0;
        });
        _available = saved;
        if (trailing > 0 && InsetBottom(decoration) > 0)
        {
            // The last block's bottom margin stays inside a box with a bottom border or padding (CSS 2.1 §8.3.1): it is space below the
            // content, as the padding is, with the background under both.
            CellPadding padding = decoration.Padding;
            decoration = decoration with { Padding = new CellPadding(padding.Top, padding.Right, padding.Bottom + Math.Min(trailing, 14_400), padding.Left) };
            trailing = 0;
        }

        if (role is not null)
        {
            _ = group.Role(role);
        }

        _ = group.Decoration(decoration);
        if (marginLeft > 0 || marginRight > 0)
        {
            _ = group.Indent(marginLeft, marginRight);
        }

        if (!double.IsNaN(width))
        {
            _ = group.Width(Math.Max(width, 1));
        }

        if (!double.IsNaN(minWidth))
        {
            _ = group.MinWidth(minWidth);
        }

        if (!double.IsNaN(maxWidth))
        {
            _ = group.MaxWidth(maxWidth);
        }

        if (!double.IsNaN(minHeight))
        {
            _ = group.MinHeight(minHeight);
        }

        if (!double.IsNaN(maxHeight))
        {
            _ = group.MaxHeight(maxHeight);
        }

        if (style.AvoidBreakInside)
        {
            _ = group.KeepTogether();
        }

        Emitted();
        _pending = Math.Max(trailing, Math.Max(0, style.Margin[2]));

        static double Size(double value, double insets) => double.IsNaN(value) ? double.NaN : Math.Clamp(value + insets, 0, 14_400);
    }

    private static double InsetTop(BoxDecoration d) => d.Top.Width + d.Padding.Top;

    private static double InsetBottom(BoxDecoration d) => d.Bottom.Width + d.Padding.Bottom;

    private static double InsetLeft(BoxDecoration d) => d.Left.Width + d.Padding.Left;

    private static double InsetRight(BoxDecoration d) => d.Right.Width + d.Padding.Right;

    /// <summary>The top margin of the first block in <paramref name="element"/>, when nothing visible comes before it; 0 otherwise.</summary>
    private double LeadingMargin(HtmlElement element)
    {
        for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is HtmlText text)
            {
                if (!string.IsNullOrWhiteSpace(text.Text))
                {
                    return 0;
                }

                continue;
            }

            var child = (HtmlElement)node;
            ComputedStyle style = StyleOf(child);
            if (style.Display == CssDisplay.None || IgnoredElements.Contains(child.Name))
            {
                continue;
            }

            return IsBlockLevel(child, style) && !IsBoxed(child, style) ? Math.Max(0, style.Margin[0]) : 0;
        }

        return 0;
    }

    /// <summary>Writes the content of a box into its group; returns the structure type the group is tagged as, or null for none.</summary>
    private string? BoxContent(ContainerBuilder inner, HtmlElement element, ComputedStyle style, ComputedStyle parentStyle, int depth)
    {
        switch (element.Name)
        {
            case "img":
                Image(inner, element, style, parentStyle);
                return null;
            case "ul" or "ol" or "menu" or "dir":
                List(inner, element, style, depth);
                return null;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                Leaf(inner, element, style, level: element.Name[1] - '0');
                return null;
            case "table":
                Table(inner, element, style, depth);
                return null;
        }

        if (element.Name is "section" or "article" or "aside" or "nav" or "blockquote" or "figure" or "main" or "header" or "footer" or "address"
            || HasBlockChildren(element))
        {
            Blocks(inner, element, style, depth);
            return RoleOf(element);
        }

        Leaf(inner, element, style, level: 0);
        return null;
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

                Collect(child, childStyle, null, run, 0, role: null);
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

        if (OnlyImages(segments))
        {
            // Images with no text beside them (a logo, a signature) are figures of their own, aligned by the text-align of their block.
            foreach (InlineItem segment in segments)
            {
                if (segment.Object is { } image)
                {
                    Image(container, image.Element, image.Style, style);
                }
            }

            return;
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

    private void Emitted() => _emitted = true;

    private static bool OnlyImages(List<InlineItem> segments)
    {
        bool image = false;
        foreach (InlineItem segment in segments)
        {
            if (segment.Object is { Source: not null })
            {
                image = true;
            }
            else if (segment.Object is not null || !(segment.IsBreak || string.IsNullOrWhiteSpace(segment.Text)))
            {
                return false;
            }
        }

        return image;
    }

    // Inline content.

    /// <summary>
    /// A piece of inline content: text with its style, link and baseline rise, a line break (text "\n" when forced, empty at a block's
    /// edge), or an image or inline block in the line (<see cref="Object"/>). <see cref="Role"/> is the structure type of the text
    /// (<c>Strong</c> or <c>Em</c>), or null for <c>Span</c>.
    /// </summary>
    private readonly record struct InlineItem(string Text, ComputedStyle Style, string? Href, bool IsBreak, double Rise = 0, InlineObject? Object = null, string? Role = null);

    /// <summary>An image in a line (<see cref="Source"/> set) or an inline block (<see cref="Content"/> set), with its element and style.</summary>
    private sealed record InlineObject(HtmlElement Element, ComputedStyle Style, ImageSource? Source, List<InlineItem>? Content);

    /// <summary>An image loaded and checked once: its source, and whether it is SVG.</summary>
    private sealed record LoadedImage(ImageSource Source, bool IsSvg);

    /// <summary>The image of an <c>img</c> element, loaded through the resolver once; null (reported) when it cannot be loaded or decoded.</summary>
    private LoadedImage? LoadImage(HtmlElement element)
    {
        if (_images.TryGetValue(element, out LoadedImage? loaded))
        {
            return loaded;
        }

        ReadOnlyMemory<byte>? bytes = element.GetAttribute("src") is { } src ? _conversion.Resources.Load(src) : null;
        if (bytes is { } data)
        {
            if (Decodable(data) is { } source)
            {
                loaded = new LoadedImage(source, IsSvg(data.Span));
            }
            else
            {
                Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "an image in an unsupported format or with damaged data");
            }
        }

        _images[element] = loaded;
        return loaded;
    }

    /// <summary>
    /// How far <paramref name="style"/>'s <c>vertical-align</c> raises its box above its parent's baseline (CSS 2.1 §10.8): a subscript
    /// a fifth of the parent's font size down, a superscript a third up, a percentage of the element's own line height.
    /// </summary>
    private double RiseOf(HtmlElement element, ComputedStyle style)
    {
        double parentSize = element.Parent is { } parent ? StyleOf(parent).FontSize : style.FontSize;
        return style.VerticalAlign switch
        {
            CssVerticalAlign.Sub => -parentSize / 5,
            CssVerticalAlign.Super => parentSize / 3,
            CssVerticalAlign.Length when !double.IsNaN(style.VerticalAlignPercent) =>
                style.VerticalAlignPercent * (style.LineHeight > 0 ? style.LineHeight : 1.2) * style.FontSize / 100,
            CssVerticalAlign.Length => style.VerticalAlignLength,
            _ => 0,
        };
    }

    /// <summary>
    /// Collects the inline content of <paramref name="element"/>. Text inside <c>strong</c> and <c>b</c> is tagged <c>Strong</c>, inside
    /// <c>em</c> and <c>i</c> <c>Em</c>, the innermost of them deciding (ISO 32000-2 §14.8.4.7.2, Table 368).
    /// </summary>
    private void Collect(HtmlElement element, ComputedStyle style, string? href, List<InlineItem> items, int depth, string? role, double rise = 0)
    {
        if (depth > 256)
        {
            return;
        }

        role = element.Name switch
        {
            "strong" or "b" => "Strong",
            "em" or "i" => "Em",
            _ => role,
        };

        double own = RiseOf(element, style);
        rise = Math.Clamp(rise + own, -1_440, 1_440);
        switch (element.Name)
        {
            case "br":
                items.Add(new InlineItem("\n", style, href, true, Role: role));
                return;
            case "img":
                if (LoadImage(element) is { IsSvg: false } image)
                {
                    items.Add(new InlineItem("\uFFFC", style, href, false, rise - own, new InlineObject(element, style, image.Source, null)));
                }
                else if (element.GetAttribute("alt") is { Length: > 0 } alt)
                {
                    if (LoadImage(element) is { IsSvg: true })
                    {
                        Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "SVG images beside text (alternate text shown)");
                    }

                    items.Add(new InlineItem(alt, style, href, false, rise, Role: role));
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
            // An inline block: its content laid out in a box of its own in the line (CSS 2.1 §9.2.2).
            var content = new List<InlineItem>();
            for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
            {
                if (node is HtmlText inner)
                {
                    content.Add(new InlineItem(inner.Text, style, null, false));
                }
                else if (node is HtmlElement child && StyleOf(child) is { Display: not CssDisplay.None } childStyle && !IgnoredElements.Contains(child.Name))
                {
                    Collect(child, childStyle, null, content, depth + 1, role: null);
                }
            }

            items.Add(new InlineItem("\uFFFC", style, href, false, rise - own, new InlineObject(element, style, null, content)));
            return;
        }

        if (style.VerticalAlign is CssVerticalAlign.Middle or CssVerticalAlign.TextTop or CssVerticalAlign.TextBottom or CssVerticalAlign.Top or CssVerticalAlign.Bottom)
        {
            Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "vertical-align: " + Keyword(style.VerticalAlign) + " on text (baseline used)");
        }

        if (style.Display == CssDisplay.Inline && (HasBackground(style) || HasBorder(style)))
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color and border on inline elements (use display: inline-block)");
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
                items.Add(new InlineItem(text.Text, style, href, false, rise, Role: role));
            }
            else if (node is HtmlElement child && StyleOf(child) is { Display: not CssDisplay.None } childStyle)
            {
                if (IgnoredElements.Contains(child.Name))
                {
                    Report.Add(LayoutDiagnostics.HtmlElementIgnored, child.Name);
                    continue;
                }

                Collect(child, childStyle, href, items, depth + 1, role, rise);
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

            if (item.Object is not null)
            {
                if (spacePending)
                {
                    result.Add(item with { Text = " ", Object = null, Rise = 0 });
                    spacePending = false;
                }

                result.Add(item);
                lineStart = false;
                visible = true;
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

            if (item.Object is { } inline)
            {
                if (item.Href is not null)
                {
                    Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "links on images and inline blocks in a line (not linked)");
                }

                EmitObject(text, item, inline);
                i++;
                continue;
            }

            if (item.Href is { } href)
            {
                var label = new StringBuilder(item.Text);
                int j = i + 1;
                while (j < segments.Count && !segments[j].IsBreak && segments[j].Object is null && segments[j].Href == href && segments[j].Rise == item.Rise)
                {
                    _ = label.Append(segments[j].Text);
                    j++;
                }

                SpanElement link = Link(text, label.ToString(), href).Style(SpanStyle(item.Style));
                if (item.Rise != 0)
                {
                    _ = link.Rise(item.Rise);
                }

                i = j;
                continue;
            }

            SpanElement span = text.Text(item.Text).Style(SpanStyle(item.Style));
            if (item.Rise != 0)
            {
                _ = span.Rise(item.Rise);
            }

            if (item.Role is { } role)
            {
                _ = span.Role(role);
            }

            i++;
        }
    }

    /// <summary>Writes an image or an inline block into the line, aligned by its <c>vertical-align</c> (CSS 2.1 §10.8).</summary>
    private void EmitObject(TextBuilder text, InlineItem item, InlineObject inline)
    {
        ComputedStyle style = inline.Style;
        (InlineAlignment alignment, double rise) = style.VerticalAlign switch
        {
            CssVerticalAlign.Middle => (InlineAlignment.Middle, 0),
            CssVerticalAlign.TextTop => (InlineAlignment.TextTop, 0),
            CssVerticalAlign.TextBottom => (InlineAlignment.TextBottom, 0),
            CssVerticalAlign.Top => (InlineAlignment.Top, 0),
            CssVerticalAlign.Bottom => (InlineAlignment.Bottom, 0),
            _ => (InlineAlignment.Baseline, RiseOf(inline.Element, style)),
        };
        rise = Math.Clamp(rise + item.Rise, -1_440, 1_440);
        if (Math.Max(0, style.Margin[1]) + Math.Max(0, style.Margin[3]) > 0)
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "margin-left and margin-right on images and inline blocks in a line");
        }

        if (inline.Source is { } source)
        {
            string? alt = inline.Element.GetAttribute("alt");
            InlineImageElement image;
            if (alt is null)
            {
                Report.Add(LayoutDiagnostics.HtmlLayoutFallback, "img without alt (marked decorative)");
                image = text.DecorativeImage(source);
            }
            else
            {
                image = alt.Trim().Length == 0 ? text.DecorativeImage(source) : text.Image(source, alt);
            }

            (double imageWidth, double imageHeight) = ImageSize(style);
            if (!double.IsNaN(imageWidth))
            {
                _ = image.Width(imageWidth);
            }

            if (!double.IsNaN(imageHeight))
            {
                _ = image.Height(imageHeight);
            }

            _ = image.Align(alignment);
            if (rise != 0)
            {
                _ = image.Rise(rise);
            }

            return;
        }

        List<InlineItem> content = Normalize(inline.Content!);
        BoxDecoration decoration = DecorationOf(inline.Element, style);
        double horizontal = style.BorderBox ? 0 : InsetLeft(decoration) + InsetRight(decoration);
        InlineBoxElement box = text.Box(inner => Emit(inner, content));
        _ = box.Decoration(decoration).Align(alignment).Style(ParagraphStyle(style) with { FirstLineIndent = null });
        double basis = _available;
        double width = !double.IsNaN(style.Width) ? style.Width : style.WidthPercent * basis / 100;
        if (!double.IsNaN(width))
        {
            _ = box.Width(Math.Clamp(width + horizontal, 1, 14_400));
        }

        if (style.MinWidth.Resolve(basis) is var minWidth && !double.IsNaN(minWidth))
        {
            _ = box.MinWidth(Math.Clamp(minWidth + horizontal, 0, 14_400));
        }

        // An inline block wider than its line wraps its text: its width shrinks to the line at most (CSS 2.1 §10.3.9).
        double maxWidth = style.MaxWidth.Resolve(basis) is var max && !double.IsNaN(max) ? Math.Min(max + horizontal, basis) : basis;
        _ = box.MaxWidth(Math.Clamp(maxWidth, 1, 14_400));
        if (rise != 0)
        {
            _ = box.Rise(rise);
        }

        if (!double.IsNaN(style.Height) || !double.IsNaN(style.MinHeight) || !double.IsNaN(style.MaxHeight))
        {
            Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "height, min-height and max-height on inline blocks (sized to their content)");
        }
    }

    private static string Keyword(CssVerticalAlign align) => align switch
    {
        CssVerticalAlign.TextTop => "text-top",
        CssVerticalAlign.TextBottom => "text-bottom",
        _ => align.ToString().ToLowerInvariant(),
    };

    /// <summary>The CSS width and height of an image, in points; NaN where unset (the other follows the image's aspect ratio).</summary>
    private (double Width, double Height) ImageSize(ComputedStyle style)
    {
        double width = !double.IsNaN(style.Width) ? style.Width : !double.IsNaN(style.WidthPercent) ? style.WidthPercent * _available / 100 : double.NaN;
        double height = style.Height;
        width = double.IsNaN(width) ? width : Math.Clamp(width, 1, 14_400);
        height = double.IsNaN(height) ? height : Math.Clamp(height, 1, 14_400);
        return (width, height);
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
        UnderlineColor = style.Underline && style.UnderlineColor is { } underline ? ToPdf(underline) : null,
        StrikeThroughColor = style.LineThrough && style.LineThroughColor is { } lineThrough ? ToPdf(lineThrough) : null,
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
        Orphans = style.Orphans,
        Widows = style.Widows,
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
                    double available = _available;
                    _pending = 0;
                    _available = Math.Max(1, available - Math.Max(18, style.Padding[3]));
                    ComputedStyle itemStyle = StyleOf(item);
                    if (HasBackground(itemStyle) || HasBorder(itemStyle))
                    {
                        Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "background-color and border on list items (put them on a block inside)");
                    }

                    Blocks(inner, item, itemStyle, depth + 1);
                    _pending = saved;
                    _available = available;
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
        if (LoadImage(element) is not { } loaded)
        {
            if (alt is { Length: > 0 })
            {
                WriteParagraph(container, [new InlineItem(alt, style, null, false)], parentStyle, 0, keepTogether: false);
            }

            return;
        }

        ImageSource source = loaded.Source;
        BeforeContent(container);
        (double width, double height) = ImageSize(style);
        bool svg = loaded.IsSvg;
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

            if (child.Name is "thead" or "tbody" or "tfoot" or "colgroup" or "col" && HasBorder(childStyle))
            {
                Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "border on table row groups and columns");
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
        // A row span ends with its row group: the header rows, or the body and footer rows the layout keeps as one (HTML Standard §4.9.12).
        int[] spanLimits = [.. Enumerable.Range(0, rows.Count).Select(r => r < header.Count ? header.Count - r : rows.Count - r)];
        // Separated, a table border the edge cells can draw is drawn by them rather than by a box around the table.
        bool frame = !style.BorderCollapse && HasBorder(style) && !IsBoxedTable(element, style);
        TableBorders borders = CellBordersOf(style, rows, columnCount, spanLimits, frame);
        TableElement table = container.Table(builder =>
        {
            builder.Columns(widths);
            for (int index = 0; index < rows.Count; index++)
            {
                HtmlElement row = rows[index];
                int limit = spanLimits[index];
                Row(index < header.Count ? builder.Header(r => Cells(r, row, columnCount, depth, borders, limit)) : builder.Row(r => Cells(r, row, columnCount, depth, borders, limit)), row);
            }
        });

        _ = table.SpaceBefore(before).SpaceAfter(0).HeaderBackground(null).RepeatHeaderRows(true);
        _ = table.Border(TableBorder.None).CollapseBorders(style.BorderCollapse);
        if (firstCell is not null)
        {
            _ = table.Padding(StyleOf(firstCell).Padding[3]);
        }

        double width = !double.IsNaN(style.Width) ? style.Width : !double.IsNaN(style.WidthPercent) && style.WidthPercent < 100 ? style.WidthPercent * _available / 100 : double.NaN;
        if (!double.IsNaN(width) && width > 0)
        {
            _ = table.Width(Math.Min(width, _available));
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

    /// <summary>
    /// The border of each cell, side by side. Separated (CSS 2.1 §17.6.1), a cell draws its own border; collapsed (§17.6.2), the border
    /// at each edge is the one that wins among the cells, the row and the table meeting there (§17.6.2.1): <c>hidden</c> turns it off,
    /// then the wider wins, then the style (double, solid, dashed, dotted, ridge, outset, groove, inset), then a cell over a row over the
    /// table, then the element further left or up. With <paramref name="frame"/>, separated, the edge cells draw the table's border on
    /// their outer sides. Empty when no cell draws a border.
    /// </summary>
    private TableBorders CellBordersOf(ComputedStyle table, List<HtmlElement> rows, int columnCount, int[] spanLimits, bool frame)
    {
        var result = new TableBorders();
        List<GridCell> cells = PlaceCells(rows, columnCount, spanLimits, out GridCell?[][] owners);
        foreach (GridCell cell in cells)
        {
            CellBorders sides;
            if (!table.BorderCollapse)
            {
                sides = new CellBorders(
                    frame && cell.Row == 0 ? SideOf(table, 0) : SideOf(cell.Style, 0),
                    frame && cell.Column + cell.ColumnSpan >= columnCount ? SideOf(table, 1) : SideOf(cell.Style, 1),
                    frame && cell.Row + cell.RowSpan >= rows.Count ? SideOf(table, 2) : SideOf(cell.Style, 2),
                    frame && cell.Column == 0 ? SideOf(table, 3) : SideOf(cell.Style, 3));
            }
            else
            {
                int last = cell.Row + cell.RowSpan - 1;
                int right = cell.Column + cell.ColumnSpan;
                ComputedStyle firstRow = StyleOf(rows[cell.Row]);
                ComputedStyle lastRow = StyleOf(rows[last]);
                sides = new CellBorders(
                    Edge(cell, 0, cell.Row == 0 ? null : owners[cell.Row - 1][cell.Column], firstRow, cell.Row > 0 ? StyleOf(rows[cell.Row - 1]) : null, cell.Row == 0),
                    Edge(cell, 1, right >= columnCount ? null : owners[cell.Row][right], firstRow, null, right >= columnCount),
                    Edge(cell, 2, last + 1 >= rows.Count ? null : owners[last + 1][cell.Column], lastRow, last + 1 < rows.Count ? StyleOf(rows[last + 1]) : null, last + 1 >= rows.Count),
                    Edge(cell, 3, cell.Column == 0 ? null : owners[cell.Row][cell.Column - 1], firstRow, null, cell.Column == 0));
            }

            if (sides.Top.Width > 0 || sides.Right.Width > 0 || sides.Bottom.Width > 0 || sides.Left.Width > 0)
            {
                result.Add(cell.Element, sides);
            }
        }

        return result;

        // The winning border of one edge: side 0 top, 1 right, 2 bottom, 3 left; the neighbor cell and row across it, the table outside.
        BorderSide Edge(GridCell cell, int side, GridCell? neighbor, ComputedStyle row, ComputedStyle? neighborRow, bool outer)
        {
            int opposite = (side + 2) % 4;
            bool leftOrTop = side is 0 or 3;
            var candidates = new List<(ComputedStyle Style, int Side, int Origin, int Order)>(5)
            {
                (cell.Style, side, 3, leftOrTop ? 1 : 0),
            };
            if (neighbor is not null)
            {
                candidates.Add((neighbor.Style, opposite, 3, leftOrTop ? 0 : 1));
            }

            // A row's top and bottom lie on every cell's edge; its left and right only on its first and last cells (CSS 2.1 §17.6.2).
            if (side is 0 or 2 || outer)
            {
                candidates.Add((row, side, 2, leftOrTop ? 1 : 0));
            }

            if (side is 0 or 2 && neighborRow is not null)
            {
                candidates.Add((neighborRow, opposite, 2, leftOrTop ? 0 : 1));
            }

            if (outer)
            {
                candidates.Add((table, side, 1, 0));
            }

            (ComputedStyle Style, int Side, int Origin, int Order)? best = null;
            foreach (var candidate in candidates)
            {
                string kind = candidate.Style.BorderStyle[candidate.Side];
                if (kind == "hidden")
                {
                    return BorderSide.None;
                }

                if (candidate.Style.UsedBorder(candidate.Side) <= 0)
                {
                    continue;
                }

                if (best is not { } current || Wins(candidate, current))
                {
                    best = candidate;
                }
            }

            return best is { } winner ? SideOf(winner.Style, winner.Side) : BorderSide.None;
        }

        static bool Wins((ComputedStyle Style, int Side, int Origin, int Order) a, (ComputedStyle Style, int Side, int Origin, int Order) b)
        {
            double aw = a.Style.UsedBorder(a.Side), bw = b.Style.UsedBorder(b.Side);
            if (aw != bw)
            {
                return aw > bw;
            }

            int ar = StyleRank(a.Style.BorderStyle[a.Side]), br = StyleRank(b.Style.BorderStyle[b.Side]);
            if (ar != br)
            {
                return ar > br;
            }

            return a.Origin != b.Origin ? a.Origin > b.Origin : a.Order < b.Order;
        }

        static int StyleRank(string kind) => kind switch
        {
            "double" => 8,
            "solid" => 7,
            "dashed" => 6,
            "dotted" => 5,
            "ridge" => 4,
            "outset" => 3,
            "groove" => 2,
            "inset" => 1,
            _ => 0,
        };
    }

    /// <summary>The border of each cell that has one, each distinct border kept once (a border is large, and cells mostly repeat a few).</summary>
    private sealed class TableBorders
    {
        private readonly Dictionary<HtmlElement, int> _cells = [];
        private readonly Dictionary<CellBorders, int> _indexes = [];
        private readonly List<CellBorders> _distinct = [];

        public void Add(HtmlElement cell, CellBorders borders)
        {
            if (!_indexes.TryGetValue(borders, out int index))
            {
                index = _distinct.Count;
                _distinct.Add(borders);
                _indexes[borders] = index;
            }

            _cells[cell] = index;
        }

        public bool TryGet(HtmlElement cell, out CellBorders borders)
        {
            if (_cells.TryGetValue(cell, out int index))
            {
                borders = _distinct[index];
                return true;
            }

            borders = default;
            return false;
        }
    }

    /// <summary>A cell placed on the table's grid.</summary>
    private sealed record GridCell(HtmlElement Element, ComputedStyle Style, int Row, int Column, int ColumnSpan, int RowSpan);

    /// <summary>Places the cells on the grid as the layout does (HTML Standard §4.9.12); <paramref name="owners"/> gives the cell over each slot.</summary>
    private List<GridCell> PlaceCells(List<HtmlElement> rows, int columnCount, int[] spanLimits, out GridCell?[][] owners)
    {
        owners = new GridCell?[rows.Count][];
        for (int r = 0; r < rows.Count; r++)
        {
            owners[r] = new GridCell?[columnCount];
        }

        var cells = new List<GridCell>();
        for (int r = 0; r < rows.Count; r++)
        {
            int column = 0;
            int written = 0;
            foreach (HtmlElement element in CellsOf(rows[r]))
            {
                if (written >= columnCount)
                {
                    break;
                }

                while (column < columnCount && owners[r][column] is not null)
                {
                    column++;
                }

                if (column >= columnCount)
                {
                    break;
                }

                int colspan = Math.Min(Span(element, "colspan", columnCount), columnCount - column);
                int rowspan = Span(element, "rowspan", spanLimits[r]);
                var cell = new GridCell(element, StyleOf(element), r, column, colspan, rowspan);
                cells.Add(cell);
                for (int y = r; y < r + rowspan; y++)
                {
                    for (int x = column; x < column + colspan; x++)
                    {
                        owners[y][x] ??= cell;
                    }
                }

                column += colspan;
                written += colspan;
            }
        }

        return cells;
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

    private void Cells(RowBuilder row, HtmlElement element, int columnCount, int depth, TableBorders borders, int spanLimit)
    {
        int written = 0;
        foreach (HtmlElement cellElement in CellsOf(element))
        {
            if (written >= columnCount)
            {
                break;
            }

            ComputedStyle style = StyleOf(cellElement);
            int span = Math.Min(Span(cellElement, "colspan", columnCount), columnCount - written);
            void Content(ContainerBuilder inner)
            {
                double saved = _pending;
                double available = _available;
                _pending = 0;

                // The column widths are chosen by the layout; a cell's share of the table is the basis of its percentages here.
                _available = Math.Max(1, (available * span / columnCount) - style.Padding[1] - style.Padding[3]);
                Blocks(inner, cellElement, style, depth + 1);
                _pending = saved;
                _available = available;
            }

            if (style.VerticalAlign is CssVerticalAlign.Middle or CssVerticalAlign.Bottom)
            {
                Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "vertical-align: middle and bottom on table cells (content at the top)");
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
            if (borders.TryGet(cellElement, out CellBorders sides))
            {
                _ = cell.Borders(sides);
            }

            written += colspan;
        }
    }

    private string InlineText(HtmlElement element)
    {
        var items = new List<InlineItem>();
        Collect(element, StyleOf(element), null, items, 0, role: null);
        return string.Concat(Normalize(items).Select(static i => i.IsBreak ? " " : i.Text)).Trim();
    }
}
