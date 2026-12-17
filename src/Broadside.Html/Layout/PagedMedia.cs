using Broadside.Diagnostics;
using Broadside.Html.Css;
using Broadside.Layout.Flow;

namespace Broadside.Html.Layout;

/// <summary>
/// The page a document asks for through <c>@page</c>: its size and margins, and the text of its top and bottom page-margin boxes with
/// the page counters, on every page and on the first.
/// </summary>
/// <remarks>
/// CSS 2.1 §13.2 (page boxes) and CSS Paged Media Module Level 3 §4.1 (the @page rule), §4.2.2 (<c>:first</c>), §5 (page-margin boxes: <c>top-left</c>,
/// <c>top-center</c>, <c>top-right</c>, <c>bottom-left</c>, <c>bottom-center</c>, <c>bottom-right</c>), §6.1 (the <c>page</c> and
/// <c>pages</c> counters) and §7.1 (<c>size</c>). Margin boxes on the sides and corners, and the <c>:left</c>, <c>:right</c> and
/// <c>:blank</c> selectors, are reported as unsupported.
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

    private readonly Dictionary<string, IReadOnlyList<CssDeclaration>> _boxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<CssDeclaration>> _firstBoxes = new(StringComparer.Ordinal);
    private readonly ConversionReport _report;

    /// <summary>Reads the page rules of <paramref name="sheets"/> over <paramref name="fallback"/>.</summary>
    public PagedMedia(IEnumerable<CssStyleSheet> sheets, PageSetup fallback, ConversionReport report)
    {
        _report = report;
        double width = fallback.Width, height = fallback.Height;
        double[] margins = [fallback.Margins.Top, fallback.Margins.Right, fallback.Margins.Bottom, fallback.Margins.Left];
        bool firstHasBoxes = false;
        foreach (CssPageRule rule in sheets.SelectMany(static s => s.PageRules).OrderBy(static r => r.Order))
        {
            switch (rule.PseudoClass)
            {
                case null:
                    ApplyPageDeclarations(rule.Declarations, ref width, ref height, margins);
                    foreach ((string name, IReadOnlyList<CssDeclaration> declarations) in rule.MarginBoxes)
                    {
                        _boxes[name] = declarations;
                    }

                    break;
                case "first":
                    if (rule.Declarations.Count > 0)
                    {
                        report.Add(LayoutDiagnostics.HtmlCssRuleUnsupported, "@page :first size and margins");
                    }

                    foreach ((string name, IReadOnlyList<CssDeclaration> declarations) in rule.MarginBoxes)
                    {
                        _firstBoxes[name] = declarations;
                        firstHasBoxes = true;
                    }

                    break;
                default:
                    report.Add(LayoutDiagnostics.HtmlCssRuleUnsupported, "@page :" + rule.PseudoClass);
                    break;
            }
        }

        HasFirstPageBoxes = firstHasBoxes;
        width = Math.Clamp(width, 72, 14_400);
        height = Math.Clamp(height, 72, 14_400);
        double horizontal = Math.Min(margins[1] + margins[3], width - 36);
        double vertical = Math.Min(margins[0] + margins[2], height - 36);
        double scaleX = margins[1] + margins[3] > 0 ? horizontal / (margins[1] + margins[3]) : 1;
        double scaleY = margins[0] + margins[2] > 0 ? vertical / (margins[0] + margins[2]) : 1;
        Page = new PageSetup(width, height, new PageMargins(margins[3] * scaleX, margins[0] * scaleY, margins[1] * scaleX, margins[2] * scaleY));
    }

    /// <summary>Gets the page.</summary>
    public PageSetup Page { get; }

    /// <summary>Gets a value indicating whether <c>@page :first</c> names margin boxes.</summary>
    public bool HasFirstPageBoxes { get; }

    /// <summary>Adds the headers and footers the margin boxes describe to <paramref name="section"/>.</summary>
    public void ApplyMarginBoxes(SectionBuilder section, HtmlFlowBuilder flow)
    {
        foreach (string name in _boxes.Keys.Concat(_firstBoxes.Keys))
        {
            if (name is not ("top-left" or "top-center" or "top-right" or "bottom-left" or "bottom-center" or "bottom-right"))
            {
                _report.Add(LayoutDiagnostics.HtmlCssRuleUnsupported, "@" + name);
            }
        }

        if (_boxes.Count > 0)
        {
            if (Build(_boxes, "top", flow, _report) is { } header)
            {
                _ = section.Header(header);
            }

            if (Build(_boxes, "bottom", flow, _report) is { } footer)
            {
                _ = section.Footer(footer);
            }
        }

        if (HasFirstPageBoxes)
        {
            // The first page's boxes cascade over every page's (CSS Paged Media Module Level 3 §4.2.2).
            var merged = new Dictionary<string, IReadOnlyList<CssDeclaration>>(_boxes, StringComparer.Ordinal);
            foreach ((string name, IReadOnlyList<CssDeclaration> declarations) in _firstBoxes)
            {
                merged[name] = merged.TryGetValue(name, out IReadOnlyList<CssDeclaration>? inherited) ? [.. inherited, .. declarations] : declarations;
            }

            if (Build(merged, "top", flow, _report) is { } header)
            {
                _ = section.FirstPageHeader(header);
            }

            if (Build(merged, "bottom", flow, _report) is { } footer)
            {
                _ = section.FirstPageFooter(footer);
            }
        }
    }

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
