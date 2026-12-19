using Broadside.Diagnostics;
using Broadside.Html.Css;
using Broadside.Layout.Flow;

namespace Broadside.Html.Layout;

/// <summary>
/// The pages a document asks for through <c>@page</c>: for each page type, its size and margins, and the text of its top and bottom
/// page-margin boxes with the page counters, on left and right pages and on the first page of the document.
/// </summary>
/// <remarks>
/// CSS 2.1 §13.2 (page boxes) and CSS Paged Media Module Level 3 §3.3 (page progression: the first page is a right page), §4.1 (the @page
/// rule), §4.2 (page selectors: page type names, <c>:left</c> and <c>:right</c> §4.2.1, <c>:first</c> §4.2.2, <c>:blank</c> §4.2.3),
/// §4.4 (cascading by page specificity), §5 (page-margin boxes: <c>top-left</c>, <c>top-center</c>, <c>top-right</c>, <c>bottom-left</c>,
/// <c>bottom-center</c>, <c>bottom-right</c>), §6.1 (the <c>page</c> and <c>pages</c> counters), §7.1 (<c>size</c>) and §8.1 (named
/// pages). Margin boxes on the sides and corners, and size and margins of <c>:first</c>, <c>:left</c> and <c>:right</c> pages, are
/// reported as unsupported; no page is blank, as the converter adds no page to make a break land on a left or right page.
/// </remarks>
internal sealed class PagedMedia
{
    private static readonly Dictionary<string, (double Width, double Height)> Sizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a5"] = (419.528, 595.276),
        ["a4"] = (595.276, 841.89),
        ["a3"] = (841.89, 1190.551),
        ["b5"] = (498.898, 708.661),
        ["b4"] = (708.661, 1000.63),
        ["jis-b5"] = (515.906, 728.504),
        ["jis-b4"] = (728.504, 1031.811),
        ["letter"] = (612, 792),
        ["legal"] = (612, 1008),
        ["ledger"] = (792, 1224),
    };

    private readonly List<CssPageRule> _rules;
    private readonly PageSetup _fallback;
    private readonly ConversionReport _report;
    private readonly Dictionary<string, PageSetup> _pages = new(StringComparer.Ordinal);

    /// <summary>Reads the page rules of <paramref name="sheets"/> over <paramref name="fallback"/>.</summary>
    public PagedMedia(IEnumerable<CssStyleSheet> sheets, PageSetup fallback, ConversionReport report)
    {
        _report = report;
        _fallback = fallback;
        _rules = [.. sheets.SelectMany(static s => s.PageRules).OrderBy(static r => r.Specificity).ThenBy(static r => r.Order)];
        foreach (CssPageRule rule in _rules)
        {
            if (rule.Declarations.Count == 0 || rule.PseudoClasses.Count == 0 || rule.PseudoClasses.Contains("blank"))
            {
                continue;
            }

            report.Add(LayoutDiagnostics.HtmlCssRuleUnsupported, rule.PseudoClasses.Contains("first") ? "@page :first size and margins" : "@page :left and :right size and margins");
        }

        foreach (string name in _rules.SelectMany(static r => r.MarginBoxes.Keys).Distinct(StringComparer.Ordinal))
        {
            if (name is not ("top-left" or "top-center" or "top-right" or "bottom-left" or "bottom-center" or "bottom-right"))
            {
                report.Add(LayoutDiagnostics.HtmlCssRuleUnsupported, "@" + name);
            }
        }

        Page = PageFor(string.Empty);
    }

    /// <summary>Gets the page of the unnamed page type.</summary>
    public PageSetup Page { get; }

    /// <summary>The size and margins of pages of type <paramref name="name"/> (the empty string for unnamed pages): the rules without pseudo-classes that select them, by specificity.</summary>
    public PageSetup PageFor(string name)
    {
        if (_pages.TryGetValue(name, out PageSetup cached))
        {
            return cached;
        }

        double width = _fallback.Width, height = _fallback.Height;
        double[] margins = [_fallback.Margins.Top, _fallback.Margins.Right, _fallback.Margins.Bottom, _fallback.Margins.Left];
        foreach (CssPageRule rule in _rules)
        {
            if (rule.PseudoClasses.Count == 0 && (rule.Name is null || rule.Name == name))
            {
                ApplyPageDeclarations(rule.Declarations, ref width, ref height, margins);
            }
        }

        width = Math.Clamp(width, 72, 14_400);
        height = Math.Clamp(height, 72, 14_400);
        double horizontal = Math.Min(margins[1] + margins[3], width - 36);
        double vertical = Math.Min(margins[0] + margins[2], height - 36);
        double scaleX = margins[1] + margins[3] > 0 ? horizontal / (margins[1] + margins[3]) : 1;
        double scaleY = margins[0] + margins[2] > 0 ? vertical / (margins[0] + margins[2]) : 1;
        var page = new PageSetup(width, height, new PageMargins(margins[3] * scaleX, margins[0] * scaleY, margins[1] * scaleX, margins[2] * scaleY));
        _pages[name] = page;
        return page;
    }

    /// <summary>
    /// The margin boxes of a page of type <paramref name="name"/>: the first page of the document when <paramref name="first"/>, a
    /// left page when <paramref name="left"/>. Each box's declarations are those of every rule that selects the page, in cascade order.
    /// </summary>
    private Dictionary<string, IReadOnlyList<CssDeclaration>> BoxesFor(string name, bool first, bool left)
    {
        var boxes = new Dictionary<string, IReadOnlyList<CssDeclaration>>(StringComparer.Ordinal);
        foreach (CssPageRule rule in _rules)
        {
            if ((rule.Name is not null && rule.Name != name) || !rule.PseudoClasses.All(p => p switch { "first" => first, "left" => left, "right" => !left, _ => false }))
            {
                continue;
            }

            foreach ((string box, IReadOnlyList<CssDeclaration> declarations) in rule.MarginBoxes)
            {
                boxes[box] = boxes.TryGetValue(box, out IReadOnlyList<CssDeclaration>? earlier) ? [.. earlier, .. declarations] : declarations;
            }
        }

        return boxes;
    }

    /// <summary>
    /// Adds the headers and footers the margin boxes of pages of type <paramref name="name"/> describe to <paramref name="section"/>:
    /// on right pages, on left pages when they differ, and on the first page of the document when <paramref name="documentStart"/> and
    /// it differs. The first page is a right page (CSS Paged Media Module Level 3 §3.3, left-to-right page progression).
    /// </summary>
    public void ApplyMarginBoxes(SectionBuilder section, HtmlFlowBuilder flow, string name, bool documentStart)
    {
        Dictionary<string, IReadOnlyList<CssDeclaration>> right = BoxesFor(name, first: false, left: false);
        Dictionary<string, IReadOnlyList<CssDeclaration>> left = BoxesFor(name, first: false, left: true);
        if (Build(right, "top", flow, _report) is { } header)
        {
            _ = section.Header(header);
        }

        if (Build(right, "bottom", flow, _report) is { } footer)
        {
            _ = section.Footer(footer);
        }

        if (!Same(left, right))
        {
            // An empty header stands for none, so a left page does not fall back to the right page's.
            _ = section.EvenPageHeader(Build(left, "top", flow, _report) ?? Empty);
            _ = section.EvenPageFooter(Build(left, "bottom", flow, _report) ?? Empty);
        }

        if (documentStart && BoxesFor(name, first: true, left: false) is var firstPage && !Same(firstPage, right))
        {
            // The first page's boxes cascade over a right page's (CSS Paged Media Module Level 3 §4.2.2, §4.4).
            _ = section.FirstPageHeader(Build(firstPage, "top", flow, _report) ?? Empty);
            _ = section.FirstPageFooter(Build(firstPage, "bottom", flow, _report) ?? Empty);
        }

        static void Empty(HeaderFooterBuilder builder)
        {
        }
    }

    /// <summary>Whether two sets of margin boxes hold the same declarations.</summary>
    private static bool Same(Dictionary<string, IReadOnlyList<CssDeclaration>> a, Dictionary<string, IReadOnlyList<CssDeclaration>> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out IReadOnlyList<CssDeclaration>? other) && pair.Value.SequenceEqual(other));

    /// <summary>
    /// The header or footer of the boxes along <paramref name="edge"/>, or null for none. A text its font cannot show (the builder
    /// rejects it) is tried again with every character outside ASCII as a question mark, then left out, with a diagnostic.
    /// </summary>
    private static Action<HeaderFooterBuilder>? Build(Dictionary<string, IReadOnlyList<CssDeclaration>> boxes, string edge, HtmlFlowBuilder flow, ConversionReport report)
    {
        Action<HeaderFooterBuilder>? action = Build(boxes, edge, flow, asciiOnly: false);
        if (action is null || Lays(action))
        {
            return action;
        }

        action = Build(boxes, edge, flow, asciiOnly: true);
        if (action is not null && Lays(action))
        {
            report.Add(LayoutDiagnostics.HtmlLayoutFallback, "@" + edge + " margin box text its font cannot show (shown as ?)");
            return action;
        }

        report.Add(LayoutDiagnostics.HtmlLayoutFallback, "@" + edge + " margin box text its font cannot show (left out)");
        return null;
    }

    /// <summary>Whether the builder accepts <paramref name="header"/>: lays it out once over a page of its own.</summary>
    private static bool Lays(Action<HeaderFooterBuilder> header)
    {
        try
        {
            using PdfDocument trial = PdfDocument.Create(builder => builder.Section(section => section.Header(header).Content(static c => c.Paragraph("."))));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Action<HeaderFooterBuilder>? Build(Dictionary<string, IReadOnlyList<CssDeclaration>> boxes, string edge, HtmlFlowBuilder flow, bool asciiOnly)
    {
        var parts = new List<(string Position, PageText Text, Style Style)>();
        foreach (string position in (string[])["left", "center", "right"])
        {
            if (boxes.TryGetValue(edge + "-" + position, out IReadOnlyList<CssDeclaration>? declarations)
                && flow.MarginBoxStyle(declarations) is { Content: { } content } style
                && ToPageText(content, asciiOnly) is { } text)
            {
                parts.Add((position, text, flow.SpanStyle(style)));
            }
        }

        if (parts.Count == 0)
        {
            return null;
        }

        return builder =>
        {
            _ = builder.Style(parts[0].Style);
            foreach ((string position, PageText text, Style _) in parts)
            {
                _ = position switch
                {
                    "left" => builder.Left(text),
                    "center" => builder.Center(text),
                    _ => builder.Right(text),
                };
            }
        };
    }

    /// <summary>Turns a <c>content</c> value into page text: strings, <c>counter(page)</c> and <c>counter(pages)</c>; null for none.</summary>
    internal static PageText? ToPageText(IReadOnlyList<CssComponent> content, bool asciiOnly = false)
    {
        var text = new PageText(0, 0);
        bool any = false;
        foreach (CssComponent component in content)
        {
            if (component.Token.Kind == CssTokenKind.String && !component.IsFunction && component.Block == '\0')
            {
                text.AppendLiteral(asciiOnly ? Ascii(component.Token.Value) : component.Token.Value);
                any = true;
            }
            else if (component.IsFunctionNamed("counter") && CssParser.Trim([.. component.Children!]) is [{ } argument] && argument.Token.Kind == CssTokenKind.Ident)
            {
                if (argument.Token.IsIdent("page"))
                {
                    text.AppendFormatted(PageField.Number);
                    any = true;
                }
                else if (argument.Token.IsIdent("pages"))
                {
                    text.AppendFormatted(PageField.Count);
                    any = true;
                }
            }
        }

        return any ? text : null;

        static string Ascii(string value) => string.Create(value.Length, value, static (span, source) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = source[i] is >= ' ' and <= '~' ? source[i] : '?';
            }
        });
    }

    private static void ApplyPageDeclarations(IReadOnlyList<CssDeclaration> declarations, ref double width, ref double height, double[] margins)
    {
        var lengths = new CssLengthContext(12, 12, double.NaN);
        foreach (CssDeclaration declaration in declarations)
        {
            List<CssComponent> words = [.. declaration.Value.Where(static c => !(c.Token.Kind == CssTokenKind.WhiteSpace && c.Block == '\0' && !c.IsFunction))];
            switch (declaration.Property)
            {
                case "size":
                    ApplySize(words, lengths, ref width, ref height);
                    break;
                case "margin":
                    if (words.Count is >= 1 and <= 4 && words.All(w => CssValues.TryLength(w, lengths, out double v) && v >= 0))
                    {
                        double Get(int i) => CssValues.TryLength(words[i], lengths, out double v) ? v : 0;
                        double top = Get(0), right = words.Count > 1 ? Get(1) : top, bottom = words.Count > 2 ? Get(2) : top, left = words.Count > 3 ? Get(3) : right;
                        margins[0] = top;
                        margins[1] = right;
                        margins[2] = bottom;
                        margins[3] = left;
                    }

                    break;
                case "margin-top" or "margin-right" or "margin-bottom" or "margin-left":
                    if (words.Count == 1 && CssValues.TryLength(words[0], lengths, out double margin) && margin >= 0)
                    {
                        margins[declaration.Property switch { "margin-top" => 0, "margin-right" => 1, "margin-bottom" => 2, _ => 3 }] = margin;
                    }

                    break;
            }
        }
    }

    private static void ApplySize(List<CssComponent> words, CssLengthContext lengths, ref double width, ref double height)
    {
        double? w = null, h = null;
        bool? landscape = null;
        var numbers = new List<double>();
        foreach (CssComponent word in words)
        {
            if (word.Token.Kind == CssTokenKind.Ident && !word.IsFunction)
            {
                string name = word.Token.Value;
                if (Sizes.TryGetValue(name, out (double Width, double Height) size))
                {
                    (w, h) = size;
                }
                else if (name.Equals("landscape", StringComparison.OrdinalIgnoreCase))
                {
                    landscape = true;
                }
                else if (name.Equals("portrait", StringComparison.OrdinalIgnoreCase))
                {
                    landscape = false;
                }
                else if (!name.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            else if (CssValues.TryLength(word, lengths, out double length) && length > 0)
            {
                numbers.Add(length);
            }
            else
            {
                return;
            }
        }

        if (numbers.Count == 1)
        {
            w = h = numbers[0];
        }
        else if (numbers.Count == 2)
        {
            (w, h) = (numbers[0], numbers[1]);
        }

        double newWidth = w ?? width, newHeight = h ?? height;
        if (landscape is { } isLandscape && isLandscape != newWidth > newHeight)
        {
            (newWidth, newHeight) = (newHeight, newWidth);
        }

        width = newWidth;
        height = newHeight;
    }
}
