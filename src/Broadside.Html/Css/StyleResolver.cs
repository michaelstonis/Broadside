using System.Collections.Frozen;
using Broadside.Html.Dom;

namespace Broadside.Html.Css;

/// <summary>
/// The cascade: finds the declarations that apply to an element, orders them by origin, importance, specificity and order, resolves
/// custom properties and <c>var()</c>, expands shorthands and computes the supported properties from the parent's style.
/// </summary>
/// <remarks>
/// CSS 2.1 §6.4 (the cascade: user-agent, user and author origins, §6.4.2 <c>!important</c>, §6.4.3 specificity, §6.4.4 presentational
/// hints as author rules of specificity zero before all others), §6.2 (inheritance and <c>inherit</c>); CSS Values and Units Level 3
/// §3.1.1 (<c>initial</c>, <c>unset</c>); CSS Custom Properties Level 1 §2 and §3. Rules are indexed by the ID, class or type of their
/// rightmost compound, and matching spends a <see cref="CssMatchBudget"/>; when it runs out, the remaining rules are no longer matched.
/// </remarks>
internal sealed class StyleResolver
{
    /// <summary>The properties whose values the resolver computes.</summary>
    public static readonly FrozenSet<string> Longhands = FrozenSet.Create(StringComparer.Ordinal,
        "display", "margin-top", "margin-right", "margin-bottom", "margin-left", "padding-top", "padding-right", "padding-bottom",
        "padding-left", "border-top-width", "border-right-width", "border-bottom-width", "border-left-width", "border-top-style",
        "border-right-style", "border-bottom-style", "border-left-style", "border-top-color", "border-right-color", "border-bottom-color",
        "border-left-color", "width", "height", "background-color", "color", "font-family", "font-size", "font-style", "font-weight",
        "line-height", "text-align", "text-indent", "text-decoration-line", "text-transform", "white-space", "list-style-type",
        "page-break-before", "page-break-after", "page-break-inside", "break-before", "break-after", "break-inside", "content", "min-width",
        "max-width", "min-height", "max-height", "box-sizing", "vertical-align", "border-top-left-radius", "border-top-right-radius",
        "border-bottom-right-radius", "border-bottom-left-radius", "counter-reset", "counter-increment", "quotes", "background-image",
        "background-repeat", "border-collapse", "orphans", "widows", "page");

    /// <summary>The shorthands the resolver expands.</summary>
    public static readonly FrozenSet<string> Shorthands = FrozenSet.Create(StringComparer.Ordinal,
        "margin", "padding", "border", "border-top", "border-right", "border-bottom", "border-left", "border-width", "border-style",
        "border-color", "font", "list-style", "text-decoration", "background", "border-radius");

    /// <summary>Properties that are valid but change nothing on paper here, and are not reported.</summary>
    private static readonly FrozenSet<string> Ignored = FrozenSet.Create(StringComparer.Ordinal,
        "print-color-adjust", "-webkit-print-color-adjust", "color-adjust", "size", "marks", "bleed", "font-variant", "font-kerning",
        "text-rendering", "-webkit-font-smoothing", "-moz-osx-font-smoothing");

    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    private readonly Dictionary<string, List<CssStyleRule>> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CssStyleRule>> _byClass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CssStyleRule>> _byType = new(StringComparer.Ordinal);
    private readonly List<CssStyleRule> _universal = [];
    private readonly CssMatchBudget _budget;
    private readonly Action<string> _onUnsupported;
    private readonly Action<string> _onLimit;
    private readonly double _percentBase;
    private bool _budgetReported;

    /// <summary>Creates a resolver over the rules of <paramref name="sheets"/>.</summary>
    /// <param name="sheets">The style sheets, every origin.</param>
    /// <param name="budget">The selector-matching budget.</param>
    /// <param name="onUnsupported">Receives the name of each property outside the subset.</param>
    /// <param name="onLimit">Receives the description of each bound passed.</param>
    /// <param name="percentBase">What percentages of widths and margins resolve against, in points (the page's content width).</param>
    public StyleResolver(IEnumerable<CssStyleSheet> sheets, CssMatchBudget budget, Action<string> onUnsupported, Action<string> onLimit, double percentBase)
    {
        _budget = budget;
        _onUnsupported = onUnsupported;
        _onLimit = onLimit;
        _percentBase = percentBase;
        foreach (CssStyleSheet sheet in sheets)
        {
            foreach (CssStyleRule rule in sheet.StyleRules)
            {
                Index(rule);
                HasPseudoElementRules |= rule.Selector.PseudoElement is not null;
                foreach (CssDeclaration declaration in rule.Declarations)
                {
                    Check(declaration.Property);
                }
            }
        }
    }

    /// <summary>Gets a value indicating whether a rule selects a <c>::before</c> or <c>::after</c> pseudo-element.</summary>
    public bool HasPseudoElementRules { get; }

    /// <summary>Reports <paramref name="property"/> when it is outside the subset.</summary>
    public void Check(string property)
    {
        if (!property.StartsWith("--", StringComparison.Ordinal) && !Longhands.Contains(property) && !Shorthands.Contains(property) && !Ignored.Contains(property))
        {
            _onUnsupported(property);
        }
    }

    private void Index(CssStyleRule rule)
    {
        (char kind, string? value) = rule.Selector.Key;
        Dictionary<string, List<CssStyleRule>>? map = kind switch { '#' => _byId, '.' => _byClass, 't' => _byType, _ => null };
        if (map is null)
        {
            _universal.Add(rule);
            return;
        }

        if (!map.TryGetValue(value!, out List<CssStyleRule>? list))
        {
            map[value!] = list = [];
        }

        list.Add(rule);
    }

    /// <summary>Computes the style of <paramref name="element"/>.</summary>
    /// <param name="element">The element.</param>
    /// <param name="parent">The parent's computed style, or null for the root.</param>
    /// <param name="rootFontSize">The root element's font size in points, for <c>rem</c>.</param>
    public ComputedStyle Compute(HtmlElement element, ComputedStyle? parent, double rootFontSize)
    {
        var declarations = new List<(CssDeclaration Declaration, int Rank, int Specificity, int Order)>();
        List<(CssDeclaration Declaration, int Rank, int Specificity, int Order)>? before = null, after = null;
        AddPresentationalHints(element, declarations);
        foreach (CssStyleRule rule in Candidates(element))
        {
            if (_budget.Exhausted)
            {
                if (!_budgetReported)
                {
                    _budgetReported = true;
                    _onLimit("selector matching work");
                }

                break;
            }

            if (!rule.Selector.Matches(element, _budget))
            {
                continue;
            }

            List<(CssDeclaration, int, int, int)> target = rule.Selector.PseudoElement switch
            {
                null => declarations,
                "before" => before ??= [],
                _ => after ??= [],
            };
            foreach (CssDeclaration declaration in rule.Declarations)
            {
                target.Add((declaration, Rank(rule.Origin, declaration.Important), rule.Selector.Specificity, rule.Order));
            }
        }

        if (element.GetAttribute("style") is { Length: > 0 } inline)
        {
            foreach (CssDeclaration declaration in CssParser.ParseDeclarations(inline))
            {
                Check(declaration.Property);
                declarations.Add((declaration, Rank(CssOrigin.Author, declaration.Important), 1 << 24, int.MaxValue));
            }
        }

        declarations.Sort(Cascade);
        ComputedStyle style = Apply(declarations.Select(static d => d.Declaration), parent, rootFontSize);
        string? language = element.GetAttribute("lang") ?? element.GetAttribute("xml:lang");
        if (language is not null)
        {
            style.Language = language.Length > 0 ? language : null;
        }

        // The pseudo-elements inherit from their element; their other properties start from their initial values (CSS 2.1 §12.1).
        style.Before = Pseudo(before, style, rootFontSize);
        style.After = Pseudo(after, style, rootFontSize);
        return style;
    }

    private static int Cascade((CssDeclaration, int Rank, int Specificity, int Order) x, (CssDeclaration, int Rank, int Specificity, int Order) y) =>
        x.Rank != y.Rank ? x.Rank.CompareTo(y.Rank) : x.Specificity != y.Specificity ? x.Specificity.CompareTo(y.Specificity) : x.Order.CompareTo(y.Order);

    /// <summary>The style of a pseudo-element given the declarations of the rules that matched it, or null when it is not generated.</summary>
    private ComputedStyle? Pseudo(List<(CssDeclaration Declaration, int Rank, int Specificity, int Order)>? declarations, ComputedStyle element, double rootFontSize)
    {
        if (declarations is null)
        {
            return null;
        }

        declarations.Sort(Cascade);
        ComputedStyle style = Apply(declarations.Select(static d => d.Declaration), element, rootFontSize);
        return style.Generates ? style : null;
    }

    /// <summary>Computes the style of a box described by <paramref name="declarations"/> alone (a page-margin box), from <paramref name="parent"/>.</summary>
    public ComputedStyle ComputeDeclarations(IEnumerable<CssDeclaration> declarations, ComputedStyle parent, double rootFontSize) =>
        Apply(declarations, parent, rootFontSize);

    private List<CssStyleRule> Candidates(HtmlElement element)
    {
        var candidates = new List<CssStyleRule>(_universal);
        if (element.GetAttribute("id") is { } id && _byId.TryGetValue(id, out List<CssStyleRule>? byId))
        {
            candidates.AddRange(byId);
        }

        if (element.GetAttribute("class") is { } classes)
        {
            foreach (string name in classes.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal))
            {
                if (_byClass.TryGetValue(name, out List<CssStyleRule>? byClass))
                {
                    candidates.AddRange(byClass);
                }
            }
        }

        if (_byType.TryGetValue(element.Name, out List<CssStyleRule>? byType))
        {
            candidates.AddRange(byType);
        }

        // A rule is in one bucket only; a class rule can be reached twice only through a repeated class, removed above.
        candidates.Sort(static (x, y) => x.Order.CompareTo(y.Order));
        return candidates;
    }

    private static int Rank(CssOrigin origin, bool important) => (origin, important) switch
    {
        (CssOrigin.UserAgent, false) => 0,
        (CssOrigin.User, false) => 1,
        (CssOrigin.Author, false) => 2,
        (CssOrigin.Author, true) => 3,
        (CssOrigin.User, true) => 4,
        _ => 5,
    };

    /// <summary>The presentational attributes templates written for e-mail still use (HTML Standard §15, "Rendering").</summary>
    private static void AddPresentationalHints(HtmlElement element, List<(CssDeclaration, int, int, int)> declarations)
    {
        int order = int.MinValue;
        void Add(string property, string value)
        {
            declarations.Add((new CssDeclaration(property, CssParser.ParseValue(value), false), 2, 0, order++));
        }

        if (element.GetAttribute("align") is { } align && element.Name is "p" or "div" or "td" or "th" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "caption" or "tr")
        {
            string keyword = align.Trim().ToLowerInvariant();
            if (keyword is "left" or "right" or "center" or "justify")
            {
                Add("text-align", keyword);
            }
        }

        if (element.GetAttribute("bgcolor") is { } background && element.Name is "body" or "table" or "tr" or "td" or "th")
        {
            Add("background-color", background.Trim());
        }

        if (element.Name is "table" or "td" or "th" or "img" or "col")
        {
            if (element.GetAttribute("width") is { } width)
            {
                Add("width", Dimension(width));
            }

            if (element.Name is "img" && element.GetAttribute("height") is { } height)
            {
                Add("height", Dimension(height));
            }
        }

        if (element.Name == "table" && element.GetAttribute("border") is { } border)
        {
            string pixels = int.TryParse(border.Trim(), out int value) ? Math.Max(0, value).ToString(System.Globalization.CultureInfo.InvariantCulture) : "1";
            if (pixels != "0")
            {
                Add("border", pixels + "px outset gray");
            }
        }

        if (element.Name is "td" or "th" && element.Parent?.Parent is { } table)
        {
            HtmlElement? owner = table.Name == "table" ? table : table.Parent?.Name == "table" ? table.Parent : null;
            if (owner?.GetAttribute("border") is { } cellBorder && cellBorder.Trim() != "0")
            {
                Add("border", "1px inset gray");
            }

            if (owner?.GetAttribute("cellpadding") is { } padding && int.TryParse(padding.Trim(), out int cellPadding))
            {
                Add("padding", Math.Max(0, cellPadding).ToString(System.Globalization.CultureInfo.InvariantCulture) + "px");
            }
        }

        if (element.Name == "font")
        {
            if (element.GetAttribute("color") is { } color)
            {
                Add("color", color.Trim());
            }

            if (element.GetAttribute("face") is { } face)
            {
                Add("font-family", face);
            }
        }

        static string Dimension(string value)
        {
            value = value.Trim();
            return value.EndsWith('%') ? value : (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number) ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "px" : "auto");
        }
    }

    private ComputedStyle Apply(IEnumerable<CssDeclaration> sorted, ComputedStyle? parent, double rootFontSize)
    {
        ComputedStyle inherited = parent ?? new ComputedStyle();
        ComputedStyle style = parent?.Inherit() ?? new ComputedStyle();
        List<CssDeclaration> ordered = [.. sorted];

        // Custom properties first: they are inherited, and var() in other properties reads them.
        Dictionary<string, IReadOnlyList<CssComponent>>? custom = null;
        foreach (CssDeclaration declaration in ordered)
        {
            if (declaration.Property.StartsWith("--", StringComparison.Ordinal))
            {
                custom ??= parent?.Custom is { } inheritedCustom ? new Dictionary<string, IReadOnlyList<CssComponent>>(inheritedCustom, StringComparer.Ordinal) : new(StringComparer.Ordinal);
                custom[declaration.Property] = declaration.Value;
            }
        }

        if (custom is not null)
        {
            style.Custom = custom;
        }

        IReadOnlyDictionary<string, IReadOnlyList<CssComponent>>? lookupMap = style.Custom;
        IReadOnlyList<CssComponent>? Lookup(string name) => lookupMap is not null && lookupMap.TryGetValue(name, out IReadOnlyList<CssComponent>? value) && value.Count > 0 ? value : null;

        var specified = new Dictionary<string, IReadOnlyList<CssComponent>>(StringComparer.Ordinal);
        foreach (CssDeclaration declaration in ordered)
        {
            if (declaration.Property.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            IReadOnlyList<CssComponent>? value = declaration.Value;
            if (CssValues.ContainsVar(value))
            {
                // Invalid at computed-value time: the property behaves as 'unset' (CSS Custom Properties Level 1 §3.1).
                value = CssValues.Substitute(value, Lookup) ?? [CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "unset"))];
            }

            if (Longhands.Contains(declaration.Property))
            {
                specified[declaration.Property] = value;
            }
            else if (Shorthands.Contains(declaration.Property))
            {
                Expand(declaration.Property, value, specified);
            }
        }

        // font-size first: em lengths of the other properties are relative to it.
        double parentSize = inherited.FontSize;
        if (TryGet(specified, "font-size", out IReadOnlyList<CssComponent>? fontSize, out Keyword global))
        {
            style.FontSize = global switch
            {
                Keyword.Initial => 12,
                Keyword.Inherit or Keyword.Unset => parentSize,
                _ => FontSize(fontSize!, parentSize, rootFontSize) ?? parentSize,
            };
        }

        var lengths = new CssLengthContext(style.FontSize, parent is null ? style.FontSize : rootFontSize, _percentBase);
        var noPercent = lengths with { PercentBase = double.NaN };
        foreach ((string property, IReadOnlyList<CssComponent> value) in specified)
        {
            if (property == "font-size")
            {
                continue;
            }

            Keyword keyword = GlobalKeyword(value);
            if (keyword != Keyword.None)
            {
                ApplyGlobal(property, keyword, style, inherited);
                continue;
            }

            ApplyProperty(property, value, style, inherited, lengths, noPercent);
        }

        // A decoration is drawn in the color of the element that declares it, and propagates to descendants: a descendant's own 'none'
        // does not remove it, and its own color does not recolor it (CSS 2.1 §16.3.1).
        bool declares = specified.ContainsKey("text-decoration-line");
        style.UnderlineColor = declares && style.Underline ? style.Color : parent?.Underline == true ? parent.UnderlineColor : null;
        style.LineThroughColor = declares && style.LineThrough ? style.Color : parent?.LineThrough == true ? parent.LineThroughColor : null;
        if (parent is not null)
        {
            style.Underline |= parent.Underline;
            style.LineThrough |= parent.LineThrough;
        }

        return style;
    }

    private enum Keyword
    {
        None,
        Inherit,
        Initial,
        Unset,
    }

    private static Keyword GlobalKeyword(IReadOnlyList<CssComponent> value) =>
        value.Count != 1 ? Keyword.None
        : value[0].Token.IsIdent("inherit") ? Keyword.Inherit
        : value[0].Token.IsIdent("initial") ? Keyword.Initial
        : value[0].Token.IsIdent("unset") ? Keyword.Unset
        : Keyword.None;

    private static bool TryGet(Dictionary<string, IReadOnlyList<CssComponent>> specified, string property, out IReadOnlyList<CssComponent>? value, out Keyword keyword)
    {
        keyword = Keyword.None;
        if (!specified.TryGetValue(property, out value))
        {
            return false;
        }

        keyword = GlobalKeyword(value);
        return true;
    }

    private static bool IsInherited(string property) => property is "font-family" or "font-style" or "font-weight" or "color" or "line-height"
        or "text-align" or "text-indent" or "text-transform" or "white-space" or "list-style-type" or "quotes" or "border-collapse" or "orphans" or "widows";

    private static void ApplyGlobal(string property, Keyword keyword, ComputedStyle style, ComputedStyle parent)
    {
        bool inherit = keyword == Keyword.Inherit || (keyword == Keyword.Unset && IsInherited(property));
        ComputedStyle source = inherit ? parent : new ComputedStyle();
        int side = SideOf(property);
        switch (property)
        {
            case "display":
                style.Display = source.Display;
                break;
            case "font-family":
                style.FontFamilies = source.FontFamilies;
                break;
            case "font-style":
                style.Italic = source.Italic;
                break;
            case "font-weight":
                style.FontWeight = source.FontWeight;
                break;
            case "color":
                style.Color = source.Color;
                break;
            case "line-height":
                style.LineHeight = source.LineHeight;
                break;
            case "text-align":
                style.TextAlign = source.TextAlign;
                break;
            case "text-indent":
                style.TextIndent = source.TextIndent;
                break;
            case "text-transform":
                style.TextTransform = source.TextTransform;
                break;
            case "white-space":
                style.WhiteSpace = source.WhiteSpace;
                break;
            case "list-style-type":
                style.ListStyleType = source.ListStyleType;
                break;
            case "background-color":
                style.Background = source.Background;
                break;
            case "background-image":
                style.BackgroundImage = source.BackgroundImage;
                break;
            case "background-repeat":
                style.BackgroundRepeat = source.BackgroundRepeat;
                break;
            case "border-collapse":
                style.BorderCollapse = source.BorderCollapse;
                break;
            case "orphans":
                style.Orphans = source.Orphans;
                break;
            case "page":
                style.Page = source.Page;
                break;
            case "widows":
                style.Widows = source.Widows;
                break;
            case "width":
                style.Width = source.Width;
                style.WidthPercent = source.WidthPercent;
                break;
            case "height":
                style.Height = source.Height;
                break;
            case "min-width":
                style.MinWidth = source.MinWidth;
                break;
            case "max-width":
                style.MaxWidth = source.MaxWidth;
                break;
            case "min-height":
                style.MinHeight = source.MinHeight;
                break;
            case "max-height":
                style.MaxHeight = source.MaxHeight;
                break;
            case "box-sizing":
                style.BorderBox = source.BorderBox;
                break;
            case "vertical-align":
                style.VerticalAlign = source.VerticalAlign;
                style.VerticalAlignLength = source.VerticalAlignLength;
                style.VerticalAlignPercent = source.VerticalAlignPercent;
                break;
            case "border-top-left-radius" or "border-top-right-radius" or "border-bottom-right-radius" or "border-bottom-left-radius":
                style.BorderRadius[CornerOf(property)] = source.BorderRadius[CornerOf(property)];
                break;
            case "text-decoration-line":
                style.Underline = source.Underline;
                style.LineThrough = source.LineThrough;
                break;
            case "quotes":
                style.Quotes = source.Quotes;
                break;
            case "counter-reset":
                style.CounterReset = source.CounterReset;
                break;
            case "counter-increment":
                style.CounterIncrement = source.CounterIncrement;
                break;
            case "content":
                style.Content = source.Content;
                break;
            default:
                if (property.StartsWith("margin-", StringComparison.Ordinal))
                {
                    style.Margin[side] = source.Margin[side];
                }
                else if (property.StartsWith("padding-", StringComparison.Ordinal))
                {
                    style.Padding[side] = source.Padding[side];
                }
                else if (property.EndsWith("-width", StringComparison.Ordinal))
                {
                    style.BorderWidth[side] = source.BorderWidth[side];
                }
                else if (property.EndsWith("-style", StringComparison.Ordinal))
                {
                    style.BorderStyle[side] = source.BorderStyle[side];
                }
                else if (property.EndsWith("-color", StringComparison.Ordinal))
                {
                    style.BorderColor[side] = source.BorderColor[side];
                }

                break;
        }
    }

    private static int CornerOf(string property) => property switch
    {
        "border-top-left-radius" => 0,
        "border-top-right-radius" => 1,
        "border-bottom-right-radius" => 2,
        _ => 3,
    };

    private static int SideOf(string property) =>
        property.Contains("-top", StringComparison.Ordinal) ? 0 : property.Contains("-right", StringComparison.Ordinal) ? 1 : property.Contains("-bottom", StringComparison.Ordinal) ? 2 : 3;

    private static void ApplyProperty(string property, IReadOnlyList<CssComponent> value, ComputedStyle style, ComputedStyle parent, CssLengthContext lengths, CssLengthContext noPercent)
    {
        CssComponent first = value.Count > 0 ? value[0] : CssComponent.FromToken(default);
        string? ident = value.Count == 1 && first.Token.Kind == CssTokenKind.Ident && !first.IsFunction ? first.Token.Value.ToLowerInvariant() : null;
        switch (property)
        {
            case "display":
                ApplyDisplay(ident, style);
                return;
            case "font-family":
                if (FontFamilies(value) is { Length: > 0 } families)
                {
                    style.FontFamilies = families;
                }

                return;
            case "font-style":
                if (ident is "normal" or "italic" or "oblique")
                {
                    style.Italic = ident != "normal";
                }

                return;
            case "font-weight":
                if (FontWeight(first, parent.FontWeight) is { } weight)
                {
                    style.FontWeight = weight;
                }

                return;
            case "color":
                if (value.Count == 1 && CssValues.TryColor(first, parent.Color, out CssColor color))
                {
                    style.Color = color;
                }

                return;
            case "line-height":
                if (ident == "normal")
                {
                    style.LineHeight = 0;
                }
                else if (value.Count == 1 && first.Token.Kind == CssTokenKind.Number && first.Token.Number >= 0)
                {
                    style.LineHeight = first.Token.Number;
                }
                else if (value.Count == 1 && CssValues.TryLength(first, lengths with { PercentBase = style.FontSize }, out double lineHeight) && lineHeight >= 0 && style.FontSize > 0)
                {
                    style.LineHeight = lineHeight / style.FontSize;
                }

                return;
            case "text-align":
                style.TextAlign = ident switch
                {
                    "left" => CssTextAlign.Left,
                    "right" or "end" => CssTextAlign.Right,
                    "center" or "-webkit-center" => CssTextAlign.Center,
                    "justify" => CssTextAlign.Justify,
                    "start" => CssTextAlign.Start,
                    _ => style.TextAlign,
                };
                return;
            case "text-indent":
                if (value.Count == 1 && CssValues.TryLength(first, lengths, out double indent))
                {
                    style.TextIndent = indent;
                }

                return;
            case "text-decoration-line":
                bool underline = false, lineThrough = false, valid = true;
                foreach (CssComponent component in value)
                {
                    if (component.Token.Kind == CssTokenKind.WhiteSpace)
                    {
                        continue;
                    }

                    string word = component.Token.Kind == CssTokenKind.Ident ? component.Token.Value.ToLowerInvariant() : string.Empty;
                    underline |= word == "underline";
                    lineThrough |= word == "line-through";
                    valid &= word is "underline" or "line-through" or "overline" or "none" or "blink";
                }

                if (valid)
                {
                    style.Underline = underline;
                    style.LineThrough = lineThrough;
                }

                return;
            case "text-transform":
                style.TextTransform = ident switch
                {
                    "uppercase" => CssTextTransform.Uppercase,
                    "lowercase" => CssTextTransform.Lowercase,
                    "capitalize" => CssTextTransform.Capitalize,
                    "none" => CssTextTransform.None,
                    _ => style.TextTransform,
                };
                return;
            case "white-space":
                style.WhiteSpace = ident switch
                {
                    "normal" => CssWhiteSpace.Normal,
                    "nowrap" => CssWhiteSpace.NoWrap,
                    "pre" => CssWhiteSpace.Pre,
                    "pre-wrap" or "break-spaces" => CssWhiteSpace.PreWrap,
                    "pre-line" => CssWhiteSpace.PreLine,
                    _ => style.WhiteSpace,
                };
                return;
            case "list-style-type":
                if (ident is not null)
                {
                    style.ListStyleType = ident;
                }

                return;
            case "background-color":
                if (value.Count == 1 && CssValues.TryColor(first, style.Color, out CssColor background))
                {
                    style.Background = background;
                }

                return;
            case "background-image":
                if (value.Count == 1 && (ident == "none" || UrlOf(first) is not null))
                {
                    style.BackgroundImage = ident == "none" ? null : UrlOf(first);
                }

                return;
            case "background-repeat":
                if (value.Count == 1 && ident is "repeat" or "repeat-x" or "repeat-y" or "no-repeat")
                {
                    style.BackgroundRepeat = ident;
                }

                return;
            case "border-collapse":
                if (value.Count == 1 && ident is "collapse" or "separate")
                {
                    style.BorderCollapse = ident == "collapse";
                }

                return;
            case "page":
                // auto, or a page type name: a case-sensitive identifier (CSS Paged Media Module Level 3 §8.1).
                if (value.Count == 1 && first.Token.Kind == CssTokenKind.Ident && !first.IsFunction && first.Block == '\0'
                    && ident is not ("inherit" or "initial" or "unset" or "default"))
                {
                    style.Page = ident == "auto" ? null : first.Token.Value;
                }

                return;
            case "orphans" or "widows":
                // A positive integer (CSS 2.1 §13.3.2), at most 1000 lines here.
                if (value.Count == 1 && first.Token.Kind == CssTokenKind.Number && !first.IsFunction && first.Token.IsInteger && first.Token.Number >= 1)
                {
                    int lines = (int)Math.Min(first.Token.Number, 1000);
                    if (property == "orphans")
                    {
                        style.Orphans = lines;
                    }
                    else
                    {
                        style.Widows = lines;
                    }
                }

                return;
            case "width":
            case "height":
                double size = double.NaN, percent = double.NaN;
                if (ident == "auto")
                {
                    size = double.NaN;
                }
                else if (value.Count == 1 && first.Token.Kind == CssTokenKind.Percentage && !first.IsFunction)
                {
                    percent = first.Token.Number;
                }
                else if (value.Count == 1 && CssValues.TryLength(first, noPercent, out double length) && length >= 0)
                {
                    size = length;
                }
                else
                {
                    return;
                }

                if (property == "width")
                {
                    style.Width = size;
                    style.WidthPercent = percent;
                }
                else
                {
                    style.Height = size;
                }

                return;
            case "min-width" or "max-width":
                {
                    CssSize limit = CssSize.None;
                    if (value.Count == 1 && first.Token.Kind == CssTokenKind.Percentage && !first.IsFunction && first.Token.Number >= 0)
                    {
                        limit = new CssSize(double.NaN, first.Token.Number);
                    }
                    else if (value.Count == 1 && CssValues.TryLength(first, noPercent, out double length) && length >= 0)
                    {
                        limit = new CssSize(length, double.NaN);
                    }
                    else if (!(ident is "none" or "auto"))
                    {
                        return;
                    }

                    if (property == "min-width")
                    {
                        style.MinWidth = limit;
                    }
                    else
                    {
                        style.MaxWidth = limit;
                    }

                    return;
                }

            case "min-height" or "max-height":
                {
                    // A percentage height refers to the containing block's height, which is auto here: it computes to 0 and none (CSS 2.1 §10.7).
                    double length = double.NaN;
                    if (value.Count == 1 && CssValues.TryLength(first, noPercent, out double points) && points >= 0)
                    {
                        length = points;
                    }
                    else if (!(ident is "none" or "auto") && !(value.Count == 1 && first.Token.Kind == CssTokenKind.Percentage))
                    {
                        return;
                    }

                    if (property == "min-height")
                    {
                        style.MinHeight = length;
                    }
                    else
                    {
                        style.MaxHeight = length;
                    }

                    return;
                }

            case "box-sizing":
                if (ident is "border-box" or "content-box")
                {
                    style.BorderBox = ident == "border-box";
                }

                return;
            case "vertical-align":
                ApplyVerticalAlign(ident, value, first, style, noPercent);
                return;
            case "border-top-left-radius" or "border-top-right-radius" or "border-bottom-right-radius" or "border-bottom-left-radius":
                // The horizontal radius; an elliptical corner's vertical radius is not kept.
                if (value.Count >= 1 && CssValues.TryLength(first, lengths, out double radius) && radius >= 0)
                {
                    style.BorderRadius[CornerOf(property)] = radius;
                }

                return;
            case "page-break-before" or "break-before":
                style.BreakBefore = Break(ident);
                return;
            case "page-break-after" or "break-after":
                style.BreakAfter = Break(ident);
                return;
            case "page-break-inside" or "break-inside":
                style.AvoidBreakInside = ident is "avoid" or "avoid-page";
                return;
            case "content":
                style.Content = value;
                return;
            case "counter-reset" or "counter-increment":
                if (CounterList(value, property == "counter-reset" ? 0 : 1, ident) is { } counters)
                {
                    if (property == "counter-reset")
                    {
                        style.CounterReset = counters.Count > 0 ? counters : null;
                    }
                    else
                    {
                        style.CounterIncrement = counters.Count > 0 ? counters : null;
                    }
                }

                return;
            case "quotes":
                if (QuoteList(value, ident) is { } quotes)
                {
                    style.Quotes = quotes;
                }

                return;
        }

        int side = SideOf(property);
        if (property.StartsWith("margin-", StringComparison.Ordinal))
        {
            if (ident == "auto")
            {
                style.Margin[side] = 0;
            }
            else if (value.Count == 1 && CssValues.TryLength(first, lengths, out double margin))
            {
                style.Margin[side] = margin;
            }
        }
        else if (property.StartsWith("padding-", StringComparison.Ordinal))
        {
            if (value.Count == 1 && CssValues.TryLength(first, lengths, out double padding) && padding >= 0)
            {
                style.Padding[side] = padding;
            }
        }
        else if (property.EndsWith("-width", StringComparison.Ordinal))
        {
            if (BorderWidth(first, noPercent) is { } width && value.Count == 1)
            {
                style.BorderWidth[side] = width;
            }
        }
        else if (property.EndsWith("-style", StringComparison.Ordinal))
        {
            if (ident is "none" or "hidden" or "dotted" or "dashed" or "solid" or "double" or "groove" or "ridge" or "inset" or "outset")
            {
                style.BorderStyle[side] = ident;
            }
        }
        else if (property.EndsWith("-color", StringComparison.Ordinal))
        {
            if (value.Count == 1 && CssValues.TryColor(first, style.Color, out CssColor borderColor))
            {
                style.BorderColor[side] = borderColor;
            }
        }
    }

    /// <summary>The most counters one <c>counter-reset</c> or <c>counter-increment</c> names; the rest are dropped.</summary>
    private const int MaxCountersPerDeclaration = 32;

    /// <summary>
    /// Parses <c>[ &lt;identifier&gt; &lt;integer&gt;? ]+ | none</c> (CSS 2.1 §12.4): an empty list for <c>none</c>, null for an invalid value,
    /// which is ignored. A counter named <c>none</c>, <c>inherit</c> or <c>initial</c> makes the value invalid.
    /// </summary>
    private static List<(string Name, int Value)>? CounterList(IReadOnlyList<CssComponent> value, int fallback, string? ident)
    {
        if (ident == "none")
        {
            return [];
        }

        var counters = new List<(string, int)>();
        string? name = null;
        foreach (CssComponent component in value)
        {
            if (component.Token.Kind == CssTokenKind.WhiteSpace && component.Block == '\0')
            {
                continue;
            }

            if (component.Token.Kind == CssTokenKind.Ident && !component.IsFunction && component.Block == '\0')
            {
                if (name is not null)
                {
                    counters.Add((name, fallback));
                }

                name = component.Token.Value;
                if (name.ToLowerInvariant() is "none" or "inherit" or "initial" or "unset")
                {
                    return null;
                }
            }
            else if (component.Token.Kind == CssTokenKind.Number && component.Token.IsInteger && !component.IsFunction && name is not null)
            {
                counters.Add((name, (int)Math.Clamp(component.Token.Number, int.MinValue, int.MaxValue)));
                name = null;
            }
            else
            {
                return null;
            }
        }

        if (name is not null)
        {
            counters.Add((name, fallback));
        }

        if (counters.Count == 0)
        {
            return null;
        }

        return counters.Count > MaxCountersPerDeclaration ? counters.GetRange(0, MaxCountersPerDeclaration) : counters;
    }

    /// <summary>Parses <c>[&lt;string&gt; &lt;string&gt;]+ | none</c> (CSS 2.1 §12.3.1); null for an invalid value.</summary>
    private static string[]? QuoteList(IReadOnlyList<CssComponent> value, string? ident)
    {
        if (ident == "none")
        {
            return [];
        }

        var quotes = new List<string>();
        foreach (CssComponent component in value)
        {
            if (component.Token.Kind == CssTokenKind.WhiteSpace && component.Block == '\0')
            {
                continue;
            }

            if (component.Token.Kind != CssTokenKind.String || component.IsFunction || component.Block != '\0')
            {
                return null;
            }

            quotes.Add(component.Token.Value);
        }

        return quotes.Count > 0 && quotes.Count % 2 == 0 ? [.. quotes.Take(64)] : null;
    }

    private static void ApplyDisplay(string? ident, ComputedStyle style)
    {
        style.DisplayFallback = null;
        switch (ident)
        {
            case "inline" or "contents":
                style.Display = CssDisplay.Inline;
                break;
            case "block" or "flow-root":
                style.Display = CssDisplay.Block;
                break;
            case "list-item":
                style.Display = CssDisplay.ListItem;
                break;
            case "inline-block":
                style.Display = CssDisplay.InlineBlock;
                break;
            case "none":
                style.Display = CssDisplay.None;
                break;
            case "table" or "inline-table":
                style.Display = CssDisplay.Table;
                break;
            case "table-row-group":
                style.Display = CssDisplay.TableRowGroup;
                break;
            case "table-header-group":
                style.Display = CssDisplay.TableHeaderGroup;
                break;
            case "table-footer-group":
                style.Display = CssDisplay.TableFooterGroup;
                break;
            case "table-row":
                style.Display = CssDisplay.TableRow;
                break;
            case "table-cell":
                style.Display = CssDisplay.TableCell;
                break;
            case "table-caption":
                style.Display = CssDisplay.TableCaption;
                break;
            case "table-column" or "table-column-group":
                style.Display = CssDisplay.TableColumn;
                break;
            case "flex" or "grid" or "inline-flex" or "inline-grid" or "run-in" or "ruby":
                style.Display = CssDisplay.Block;
                style.DisplayFallback = ident;
                break;
        }
    }

    private static void ApplyVerticalAlign(string? ident, IReadOnlyList<CssComponent> value, CssComponent first, ComputedStyle style, CssLengthContext noPercent)
    {
        CssVerticalAlign? keyword = ident switch
        {
            "baseline" => CssVerticalAlign.Baseline,
            "sub" => CssVerticalAlign.Sub,
            "super" => CssVerticalAlign.Super,
            "text-top" => CssVerticalAlign.TextTop,
            "text-bottom" => CssVerticalAlign.TextBottom,
            "middle" => CssVerticalAlign.Middle,
            "top" => CssVerticalAlign.Top,
            "bottom" => CssVerticalAlign.Bottom,
            _ => null,
        };
        if (keyword is { } align)
        {
            style.VerticalAlign = align;
            style.VerticalAlignLength = 0;
            style.VerticalAlignPercent = double.NaN;
        }
        else if (value.Count == 1 && first.Token.Kind == CssTokenKind.Percentage && !first.IsFunction)
        {
            style.VerticalAlign = CssVerticalAlign.Length;
            style.VerticalAlignLength = 0;
            style.VerticalAlignPercent = first.Token.Number;
        }
        else if (value.Count == 1 && CssValues.TryLength(first, noPercent, out double length))
        {
            style.VerticalAlign = CssVerticalAlign.Length;
            style.VerticalAlignLength = length;
            style.VerticalAlignPercent = double.NaN;
        }
    }

    private static CssBreak Break(string? ident) => ident switch
    {
        "always" or "page" or "left" or "right" or "recto" or "verso" => CssBreak.Page,
        "avoid" or "avoid-page" => CssBreak.Avoid,
        _ => CssBreak.Auto,
    };

    private static double? BorderWidth(CssComponent component, CssLengthContext lengths)
    {
        if (component.Token.Kind == CssTokenKind.Ident && !component.IsFunction)
        {
            return component.Token.Value.ToLowerInvariant() switch
            {
                "thin" => 0.75,
                "medium" => 2.25,
                "thick" => 3.75,
                _ => null,
            };
        }

        return CssValues.TryLength(component, lengths, out double width) && width >= 0 ? width : null;
    }

    private static double? FontSize(IReadOnlyList<CssComponent> value, double parentSize, double rootFontSize)
    {
        if (value.Count != 1)
        {
            return null;
        }

        CssComponent component = value[0];
        if (component.Token.Kind == CssTokenKind.Ident && !component.IsFunction)
        {
            return component.Token.Value.ToLowerInvariant() switch
            {
                "xx-small" => 12 * 3 / 5.0,
                "x-small" => 12 * 3 / 4.0,
                "small" => 12 * 8 / 9.0,
                "medium" => 12,
                "large" => 12 * 6 / 5.0,
                "x-large" => 12 * 3 / 2.0,
                "xx-large" => 24,
                "xxx-large" => 36,
                "larger" => parentSize * 1.2,
                "smaller" => parentSize / 1.2,
                _ => null,
            };
        }

        return CssValues.TryLength(component, new CssLengthContext(parentSize, rootFontSize, parentSize), out double size) && size >= 0 ? Math.Min(size, 10_000) : null;
    }

    private static int? FontWeight(CssComponent component, int parent)
    {
        if (component.Token.Kind == CssTokenKind.Number && !component.IsFunction)
        {
            return component.Token.Number is >= 1 and <= 1000 ? (int)component.Token.Number : null;
        }

        return component.Token.Kind != CssTokenKind.Ident ? null : component.Token.Value.ToLowerInvariant() switch
        {
            "normal" => 400,
            "bold" => 700,
            "bolder" => parent < 350 ? 400 : parent < 550 ? 700 : 900,
            "lighter" => parent < 550 ? 100 : parent < 750 ? 400 : 700,
            _ => null,
        };
    }

    private static string[] FontFamilies(IReadOnlyList<CssComponent> value)
    {
        var families = new List<string>();
        foreach (List<CssComponent> part in CssParser.SplitOnCommas(value))
        {
            List<CssComponent> trimmed = CssParser.Trim(part);
            if (trimmed.Count == 1 && trimmed[0].Token.Kind == CssTokenKind.String)
            {
                families.Add(trimmed[0].Token.Value);
            }
            else if (trimmed.Count > 0 && trimmed.All(static c => c.Token.Kind is CssTokenKind.Ident or CssTokenKind.WhiteSpace && !c.IsFunction && c.Block == '\0'))
            {
                string name = string.Join(' ', trimmed.Where(static c => c.Token.Kind == CssTokenKind.Ident).Select(static c => c.Token.Value));
                families.Add(trimmed.Count == 1 && name.ToLowerInvariant() is "serif" or "sans-serif" or "monospace" or "cursive" or "fantasy" or "system-ui" ? name.ToLowerInvariant() : name);
            }
            else
            {
                return [];
            }
        }

        return [.. families];
    }

    /// <summary>Expands a shorthand into its longhands (CSS 2.1 §8.3, §8.4, §8.5, §12.5.1, §14.2.1, §15.8, §16.3.1).</summary>
    private static void Expand(string shorthand, IReadOnlyList<CssComponent> value, Dictionary<string, IReadOnlyList<CssComponent>> specified)
    {
        List<CssComponent> words = [.. value.Where(static c => !(c.Token.Kind == CssTokenKind.WhiteSpace && c.Block == '\0' && !c.IsFunction))];
        Keyword global = GlobalKeyword(words);
        switch (shorthand)
        {
            case "margin" or "padding":
                if (global != Keyword.None)
                {
                    foreach (string side in Sides)
                    {
                        specified[shorthand + "-" + side] = words;
                    }

                    return;
                }

                SetBox(shorthand + "-{0}", words, specified);
                return;
            case "border-width" or "border-style" or "border-color":
                SetBox("border-{0}-" + shorthand[7..], words, specified);
                return;
            case "border" or "border-top" or "border-right" or "border-bottom" or "border-left":
                {
                    string[] sides = shorthand == "border" ? Sides : [shorthand[7..]];
                    CssComponent? width = null, style = null, color = null;
                    foreach (CssComponent word in words)
                    {
                        if (word.Token.Kind == CssTokenKind.Ident && !word.IsFunction && word.Token.Value.ToLowerInvariant() is "none" or "hidden" or "dotted" or "dashed" or "solid" or "double" or "groove" or "ridge" or "inset" or "outset")
                        {
                            style = word;
                        }
                        else if (BorderWidth(word, new CssLengthContext(12, 12, double.NaN)) is not null)
                        {
                            width = word;
                        }
                        else
                        {
                            color = word;
                        }
                    }

                    foreach (string side in sides)
                    {
                        specified[$"border-{side}-width"] = global != Keyword.None ? words : [width ?? CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "medium"))];
                        specified[$"border-{side}-style"] = global != Keyword.None ? words : [style ?? CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "none"))];
                        specified[$"border-{side}-color"] = global != Keyword.None ? words : [color ?? CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "currentColor"))];
                    }

                    return;
                }

            case "border-radius":
                {
                    // The horizontal radii (before any '/'), one to four of them, in the order of the corners.
                    List<CssComponent> radii = [.. words.TakeWhile(static w => !w.Token.IsDelim('/'))];
                    if (global != Keyword.None || radii.Count is 0 or > 4)
                    {
                        if (global != Keyword.None)
                        {
                            foreach (string corner in (string[])["top-left", "top-right", "bottom-right", "bottom-left"])
                            {
                                specified[$"border-{corner}-radius"] = words;
                            }
                        }

                        return;
                    }

                    CssComponent[] corners = radii.Count switch
                    {
                        1 => [radii[0], radii[0], radii[0], radii[0]],
                        2 => [radii[0], radii[1], radii[0], radii[1]],
                        3 => [radii[0], radii[1], radii[2], radii[1]],
                        _ => [radii[0], radii[1], radii[2], radii[3]],
                    };
                    specified["border-top-left-radius"] = [corners[0]];
                    specified["border-top-right-radius"] = [corners[1]];
                    specified["border-bottom-right-radius"] = [corners[2]];
                    specified["border-bottom-left-radius"] = [corners[3]];
                    return;
                }

            case "text-decoration":
                specified["text-decoration-line"] = [.. words.Where(static w => w.Token.Kind == CssTokenKind.Ident && w.Token.Value.ToLowerInvariant() is "underline" or "line-through" or "overline" or "none" or "blink" or "inherit" or "initial" or "unset")];
                if (specified["text-decoration-line"].Count == 0)
                {
                    specified["text-decoration-line"] = [CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "none"))];
                }

                return;
            case "list-style":
                foreach (CssComponent word in words)
                {
                    if (word.Token.Kind == CssTokenKind.Ident && !word.IsFunction && word.Token.Value.ToLowerInvariant() is not ("inside" or "outside"))
                    {
                        specified["list-style-type"] = [word];
                    }
                }

                return;
            case "background":
                // Every part not given is reset (CSS 2.1 §14.2.1): the color to transparent, the image to none, the repeat to repeat.
                specified["background-color"] = [CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "transparent"))];
                specified["background-image"] = [CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "none"))];
                specified["background-repeat"] = [CssComponent.FromToken(new CssToken(CssTokenKind.Ident, "repeat"))];
                foreach (CssComponent word in words)
                {
                    if (word.Token.Kind == CssTokenKind.Ident && word.Token.Value is "inherit" or "initial" or "unset")
                    {
                        specified["background-color"] = [word];
                        specified["background-image"] = [word];
                        specified["background-repeat"] = [word];
                    }
                    else if (UrlOf(word) is not null)
                    {
                        specified["background-image"] = [word];
                    }
                    else if (word.Token.Kind == CssTokenKind.Ident && word.Token.Value is "repeat" or "repeat-x" or "repeat-y" or "no-repeat")
                    {
                        specified["background-repeat"] = [word];
                    }
                    else if (CssValues.TryColor(word, CssColor.Black, out _))
                    {
                        specified["background-color"] = [word];
                    }
                }

                return;
            case "font":
                ExpandFont(value, specified);
                return;
        }
    }

    /// <summary>The URI of a <c>url()</c> value, or null.</summary>
    internal static string? UrlOf(CssComponent component)
    {
        if (component.Token.Kind == CssTokenKind.Url && !component.IsFunction)
        {
            return component.Token.Value;
        }

        return component.IsFunctionNamed("url") && CssParser.Trim([.. component.Children!]) is [{ Token.Kind: CssTokenKind.String } argument] ? argument.Token.Value : null;
    }

    private static void SetBox(string pattern, List<CssComponent> words, Dictionary<string, IReadOnlyList<CssComponent>> specified)
    {
        if (words.Count is < 1 or > 4)
        {
            return;
        }

        CssComponent top = words[0];
        CssComponent right = words.Count > 1 ? words[1] : top;
        CssComponent bottom = words.Count > 2 ? words[2] : top;
        CssComponent left = words.Count > 3 ? words[3] : right;
        specified[string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, "top")] = [top];
        specified[string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, "right")] = [right];
        specified[string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, "bottom")] = [bottom];
        specified[string.Format(System.Globalization.CultureInfo.InvariantCulture, pattern, "left")] = [left];
    }

    /// <summary>Expands <c>font</c>: [style || weight || variant] size [/ line-height] family (CSS 2.1 §15.8); every part not given is reset.</summary>
    private static void ExpandFont(IReadOnlyList<CssComponent> value, Dictionary<string, IReadOnlyList<CssComponent>> specified)
    {
        List<CssComponent> items = [.. value];
        static CssComponent Ident(string name) => CssComponent.FromToken(new CssToken(CssTokenKind.Ident, name));
        CssComponent style = Ident("normal"), weight = Ident("normal"), lineHeight = Ident("normal");
        int index = 0;
        CssComponent? size = null;
        while (index < items.Count)
        {
            CssComponent item = items[index++];
            if (item.Token.Kind == CssTokenKind.WhiteSpace && item.Block == '\0' && !item.IsFunction)
            {
                continue;
            }

            string word = item.Token.Kind == CssTokenKind.Ident && !item.IsFunction ? item.Token.Value.ToLowerInvariant() : string.Empty;
            if (word is "italic" or "oblique")
            {
                style = item;
            }
            else if (word is "bold" or "bolder" or "lighter" || (item.Token.Kind == CssTokenKind.Number && !item.IsFunction && item.Token.Number is >= 1 and <= 1000 && item.Token.IsInteger))
            {
                weight = item;
            }
            else if (word is "normal" or "small-caps")
            {
                continue;
            }
            else
            {
                size = item;
                break;
            }
        }

        if (size is null)
        {
            return;
        }

        while (index < items.Count && items[index].Token.Kind == CssTokenKind.WhiteSpace)
        {
            index++;
        }

        if (index < items.Count && items[index].Token.IsDelim('/'))
        {
            index++;
            while (index < items.Count && items[index].Token.Kind == CssTokenKind.WhiteSpace)
            {
                index++;
            }

            if (index < items.Count)
            {
                lineHeight = items[index++];
            }
        }

        List<CssComponent> family = CssParser.Trim(items.GetRange(index, items.Count - index));
        if (family.Count == 0)
        {
            return;
        }

        specified["font-style"] = [style];
        specified["font-weight"] = [weight];
        specified["font-size"] = [size];
        specified["line-height"] = [lineHeight];
        specified["font-family"] = family;
    }
}
