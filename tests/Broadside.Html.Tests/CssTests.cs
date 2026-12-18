using Broadside.Html.Css;
using Broadside.Html.Dom;
using Broadside.Html.Parsing;

namespace Broadside.Html.Tests;

/// <summary>The style engine: tokenizing and parsing (CSS Syntax 3), selectors and specificity (Selectors 3), the cascade, values.</summary>
public sealed class CssTests
{
    private static (CssStyleSheet Sheet, List<string> Unsupported) ParseSheet(string css)
    {
        var unsupported = new List<string>();
        var sheet = new CssStyleSheet();
        CssParser.ParseStyleSheet(css, CssOrigin.Author, sheet, new CssParseContext { OnUnsupportedRule = unsupported.Add });
        return (sheet, unsupported);
    }

    private static (HtmlDocument Document, StyleResolver Resolver, List<string> Unsupported) Setup(string html, string css, string? user = null)
    {
        var unsupported = new List<string>();
        var context = new CssParseContext { OnUnsupportedRule = unsupported.Add };
        var sheets = new List<CssStyleSheet>();
        foreach ((string text, CssOrigin origin) in new[] { (UserAgentStyleSheet.Text, CssOrigin.UserAgent), (user ?? string.Empty, CssOrigin.User), (css, CssOrigin.Author) })
        {
            var sheet = new CssStyleSheet();
            CssParser.ParseStyleSheet(text, origin, sheet, context);
            sheets.Add(sheet);
        }

        HtmlDocument document = HtmlTreeBuilder.Parse(html, HtmlParseLimits.Default);
        return (document, new StyleResolver(sheets, new CssMatchBudget(1_000_000), unsupported.Add, unsupported.Add, 500), unsupported);
    }

    private static ComputedStyle StyleOf(StyleResolver resolver, HtmlElement element)
    {
        var chain = new Stack<HtmlElement>();
        for (HtmlElement? e = element; e is not null; e = e.Parent)
        {
            chain.Push(e);
        }

        ComputedStyle? style = null;
        double root = 12;
        while (chain.TryPop(out HtmlElement? e))
        {
            style = resolver.Compute(e, style, root);
            if (e.Parent is null)
            {
                root = style.FontSize;
            }
        }

        return style!;
    }

    private static HtmlElement ById(HtmlDocument document, string id) => document.Descendants().First(e => e.GetAttribute("id") == id);

    [Fact]
    public void The_tokenizer_reads_every_token_kind_of_syntax_3()
    {
        List<CssToken> tokens = CssTokenizer.Tokenize("a#b.c{width:-1.5e1px;x:50%;u:url( x.png );s:\"q\\\"\"}/*c*/@m <!-- -->");

        Assert.Contains(tokens, t => t.Kind == CssTokenKind.Hash && t.Value == "b" && t.IsIdHash);
        Assert.Contains(tokens, t => t.Kind == CssTokenKind.Dimension && t.Number == -15 && t.Value == "px");
        Assert.Contains(tokens, t => t.Kind == CssTokenKind.Percentage && t.Number == 50);
        Assert.Contains(tokens, t => t.Kind == CssTokenKind.Url && t.Value == "x.png");
        Assert.Contains(tokens, t => t.Kind == CssTokenKind.String && t.Value == "q\"");
        Assert.Contains(tokens, t => t.Kind == CssTokenKind.AtKeyword && t.Value == "m");
        Assert.Contains(tokens, t => t.Kind == CssTokenKind.Cdo);
        Assert.DoesNotContain(tokens, t => t.Kind == CssTokenKind.Delim && t.Value == "/");
    }

    [Fact]
    public void A_rule_list_splits_per_selector_keeps_important_and_drops_an_invalid_rule_only()
    {
        (CssStyleSheet sheet, _) = ParseSheet("h1, h2 { color: red !important; margin: 0 } p) { x: y } p { color: blue; bad; also: }");

        Assert.Equal(["h1", "h2", "p"], sheet.StyleRules.Select(r => r.Selector.Text));
        Assert.True(sheet.StyleRules[0].Declarations[0].Important);
        Assert.Equal(["color", "also"], sheet.StyleRules[2].Declarations.Select(d => d.Property));
    }

    [Fact]
    public void Media_print_and_all_apply_screen_does_not_and_other_at_rules_are_reported()
    {
        (CssStyleSheet sheet, List<string> unsupported) = ParseSheet("@media print { a { color: red } } @media screen { b { color: red } } @media (min-width: 1px) { i { } } @keyframes k { } @supports (x: y) { u { } }");

        Assert.Equal(["a"], sheet.StyleRules.Select(r => r.Selector.Text));
        Assert.Contains("@keyframes", unsupported);
        Assert.Contains("@supports", unsupported);
        Assert.Contains("media features", unsupported);
    }

    [Fact]
    public void Page_rules_keep_their_pseudo_class_declarations_and_margin_boxes()
    {
        (CssStyleSheet sheet, _) = ParseSheet("@page { size: A4; margin: 1in; @bottom-center { content: counter(page) } } @page :first { @top-right { content: 'x' } }");

        Assert.Equal(2, sheet.PageRules.Count);
        Assert.Null(sheet.PageRules[0].PseudoClass);
        Assert.Equal(["size", "margin"], sheet.PageRules[0].Declarations.Select(d => d.Property));
        Assert.Contains("bottom-center", sheet.PageRules[0].MarginBoxes.Keys);
        Assert.Equal("first", sheet.PageRules[1].PseudoClass);
    }

    [Fact]
    public void Page_selector_lists_split_into_rules_with_names_pseudo_classes_and_specificity()
    {
        (CssStyleSheet sheet, List<string> unsupported) = ParseSheet("@page Wide, :left:first { margin: 1in } @page a b { margin: 0 } @page :nth(1) { margin: 0 }");

        Assert.Equal(2, sheet.PageRules.Count);
        Assert.Equal(("Wide", 0x10000), (sheet.PageRules[0].Name, sheet.PageRules[0].Specificity));
        Assert.Equal(["left", "first"], sheet.PageRules[1].PseudoClasses);
        Assert.Equal(0x101, sheet.PageRules[1].Specificity);
        Assert.Null(sheet.PageRules[1].PseudoClass);
        Assert.Equal(sheet.PageRules[0].Order, sheet.PageRules[1].Order);
        Assert.Contains("@page :nth", unsupported);
    }

    [Fact]
    public void Orphans_widows_and_page_compute()
    {
        (HtmlDocument document, StyleResolver resolver, List<string> unsupported) = Setup(
            "<div id=d><p id=p>x</p></div><p id=q>y</p>",
            "#d { orphans: 3; widows: 4; page: Cover } #q { orphans: 0; widows: 2.5; page: auto }");

        ComputedStyle parent = StyleOf(resolver, ById(document, "d"));
        Assert.Equal((3, 4, "Cover"), (parent.Orphans, parent.Widows, parent.Page));
        ComputedStyle child = StyleOf(resolver, ById(document, "p"));
        Assert.Equal((3, 4, (string?)null), (child.Orphans, child.Widows, child.Page));
        ComputedStyle initial = StyleOf(resolver, ById(document, "q"));
        Assert.Equal((2, 2, (string?)null), (initial.Orphans, initial.Widows, initial.Page));
        Assert.Empty(unsupported);
    }

    [Fact]
    public void Imports_load_through_the_context_and_stop_at_the_nesting_limit()
    {
        int loads = 0;
        var limits = new List<string>();
        var sheet = new CssStyleSheet();
        var context = new CssParseContext { ResolveImport = _ => { loads++; return "@import 'again'; p { color: red }"; }, OnLimit = limits.Add };

        CssParser.ParseStyleSheet("@import url(first.css);", CssOrigin.Author, sheet, context);

        Assert.Equal(CssParseContext.MaxImportDepth, loads);
        Assert.Single(limits);
    }

    [Theory]
    [InlineData("p", 0, 0, 1)]
    [InlineData("div p.note", 0, 1, 2)]
    [InlineData("#main > ul li:first-child", 1, 1, 2)]
    [InlineData("a[href^='https']:not(.x)", 0, 2, 1)]
    [InlineData("*", 0, 0, 0)]
    [InlineData("p.note::before", 0, 1, 2)]
    [InlineData("li:after", 0, 0, 2)]
    public void Specificity_counts_ids_classes_and_types(string selector, int a, int b, int c)
    {
        (CssStyleSheet sheet, _) = ParseSheet(selector + " { }");

        Assert.Equal((a << 16) | (b << 8) | c, sheet.StyleRules.Single().Selector.Specificity);
    }

    [Theory]
    [InlineData("p::first-letter { }", "pseudo-elements other than ::before and ::after")]
    [InlineData("p::before span { }", null)]
    [InlineData("p:hover:has(a) { }", ":has()")]
    [InlineData("p:nth-child(2 of .x) { }", null)]
    [InlineData("svg|rect { }", "namespace prefixes")]
    public void An_unsupported_selector_drops_its_rule(string css, string? reported)
    {
        (CssStyleSheet sheet, List<string> unsupported) = ParseSheet(css);

        Assert.Empty(sheet.StyleRules);
        if (reported is not null)
        {
            Assert.Contains(reported, unsupported);
        }
    }

    [Theory]
    [InlineData("li:nth-child(2n+1)", "1,3,5")]
    [InlineData("li:nth-child(odd)", "1,3,5")]
    [InlineData("li:nth-last-child(-n+2)", "4,5")]
    [InlineData("li:first-child, li:last-child", "1,5")]
    [InlineData("li.x + li", "3")]
    [InlineData("li.x ~ li", "3,4,5")]
    [InlineData("ul > li[data-k|='en']", "4")]
    [InlineData("li:not(.x):nth-of-type(even)", "4")]
    [InlineData("li:empty", "5")]
    [InlineData("li:lang(fr)", "2")]
    [InlineData("li:hover", "")]
    public void Selectors_match_as_level_3_says(string selector, string expected)
    {
        (HtmlDocument document, _, _) = Setup("<ul><li>1<li class=x lang=fr-CA>2<li>3<li data-k=en-US>4<li></ul>", string.Empty);
        (CssStyleSheet sheet, _) = ParseSheet(selector + " { }");
        HtmlElement[] items = [.. document.Descendants().Where(e => e.Name == "li")];

        IEnumerable<int> matched = Enumerable.Range(1, items.Length).Where(n => sheet.StyleRules.Any(r => r.Selector.Matches(items[n - 1], new CssMatchBudget(10_000))));

        Assert.Equal(expected, string.Join(",", matched));
    }

    [Fact]
    public void The_cascade_orders_origin_importance_specificity_inline_style_and_order()
    {
        (HtmlDocument document, StyleResolver resolver, _) = Setup(
            "<p id=a class=c style='color: green'>x</p><p id=b class=c>y</p><p id=d>z</p>",
            "#a { color: red } .c { color: blue } p.c { color: purple } #d { color: red; color: yellow } p { font-size: 20px !important }",
            user: "p { font-size: 30px !important; font-weight: bold }");

        Assert.Equal(new CssColor(0, 128 / 255.0, 0, 1), StyleOf(resolver, ById(document, "a")).Color);
        Assert.Equal(new CssColor(128 / 255.0, 0, 128 / 255.0, 1), StyleOf(resolver, ById(document, "b")).Color);
        Assert.Equal(new CssColor(1, 1, 0, 1), StyleOf(resolver, ById(document, "d")).Color);
        Assert.Equal(22.5, StyleOf(resolver, ById(document, "d")).FontSize);
        Assert.True(StyleOf(resolver, ById(document, "d")).Bold);
    }

    [Fact]
    public void Inheritance_keywords_and_font_relative_lengths_compute_from_the_parent()
    {
        (HtmlDocument document, StyleResolver resolver, _) = Setup(
            "<div id=p><span id=c>x</span><span id=i>y</span><span id=u>z</span></div>",
            "html { font-size: 10pt } #p { font-size: 2em; color: red; margin-left: 1in; text-transform: uppercase } #c { margin-left: inherit; padding-left: 1rem } #i { color: initial } #u { color: unset; font-size: 50% }");

        ComputedStyle child = StyleOf(resolver, ById(document, "c"));
        Assert.Equal(20, child.FontSize);
        Assert.Equal(72, child.Margin[3]);
        Assert.Equal(10, child.Padding[3]);
        Assert.Equal(CssTextTransform.Uppercase, child.TextTransform);
        Assert.Equal(CssColor.Black, StyleOf(resolver, ById(document, "i")).Color);
        Assert.Equal(new CssColor(1, 0, 0, 1), StyleOf(resolver, ById(document, "u")).Color);
        Assert.Equal(10, StyleOf(resolver, ById(document, "u")).FontSize);
    }

    [Fact]
    public void Custom_properties_substitute_with_fallbacks_and_a_cycle_invalidates_the_declaration()
    {
        (HtmlDocument document, StyleResolver resolver, _) = Setup(
            "<div id=a><p id=b>x</p><p id=c>y</p></div>",
            ":root { --brand: #336699; --gap: 6pt } #a { --cycle: var(--cycle) } #b { color: var(--brand); margin-top: calc(var(--gap) * 2) } #c { color: var(--missing, rgb(255 0 0)); padding-top: var(--cycle, 3pt); margin-top: var(--cycle) }");

        ComputedStyle b = StyleOf(resolver, ById(document, "b"));
        Assert.Equal(new CssColor(0x33 / 255.0, 0x66 / 255.0, 0x99 / 255.0, 1), b.Color);
        Assert.Equal(12, b.Margin[0]);
        ComputedStyle c = StyleOf(resolver, ById(document, "c"));
        Assert.Equal(new CssColor(1, 0, 0, 1), c.Color);
        Assert.Equal(0, c.Margin[0]);
    }

    [Theory]
    [InlineData("12pt", 12)]
    [InlineData("16px", 12)]
    [InlineData("1in", 72)]
    [InlineData("2.54cm", 72)]
    [InlineData("25.4mm", 72)]
    [InlineData("1pc", 12)]
    [InlineData("2em", 20)]
    [InlineData("50%", 250)]
    [InlineData("calc(100% - 2 * 25pt)", 450)]
    [InlineData("calc((1in + 1cm) / 2)", 50.173228346456696)]
    public void Lengths_resolve_to_points(string css, double points)
    {
        CssComponent value = CssParser.ParseValue(css).Single();

        Assert.True(CssValues.TryLength(value, new CssLengthContext(10, 12, 500), out double actual));
        Assert.Equal(points, actual, 6);
    }

    [Theory]
    [InlineData("#f00", 1, 0, 0, 1)]
    [InlineData("#00ff0080", 0, 1, 0, 128 / 255.0)]
    [InlineData("rgb(0, 0, 255)", 0, 0, 1, 1)]
    [InlineData("rgba(255 0 0 / 50%)", 1, 0, 0, 0.5)]
    [InlineData("hsl(120, 100%, 50%)", 0, 1, 0, 1)]
    [InlineData("rebeccapurple", 0x66 / 255.0, 0x33 / 255.0, 0x99 / 255.0, 1)]
    [InlineData("transparent", 0, 0, 0, 0)]
    public void Colors_parse_to_rgb_with_alpha(string css, double r, double g, double b, double a)
    {
        Assert.True(CssValues.TryColor(CssParser.ParseValue(css).Single(), CssColor.Black, out CssColor color));
        Assert.Equal(r, color.Red, 6);
        Assert.Equal(g, color.Green, 6);
        Assert.Equal(b, color.Blue, 6);
        Assert.Equal(a, color.Alpha, 6);
    }

    [Fact]
    public void Shorthands_expand_into_their_longhands()
    {
        (HtmlDocument document, StyleResolver resolver, _) = Setup(
            "<p id=a>x</p>",
            "#a { margin: 1pt 2pt 3pt; padding: 4pt 5pt; border: 2pt solid #00f; font: italic bold 15pt/1.5 Arial, sans-serif; text-decoration: underline; list-style: square inside }");

        ComputedStyle a = StyleOf(resolver, ById(document, "a"));
        Assert.Equal([1.0, 2, 3, 2], a.Margin);
        Assert.Equal([4.0, 5, 4, 5], a.Padding);
        Assert.Equal(2, a.UsedBorder(0));
        Assert.Equal(new CssColor(0, 0, 1, 1), a.BorderColor[3]);
        Assert.True(a.Italic && a.Bold);
        Assert.Equal(15, a.FontSize);
        Assert.Equal(1.5, a.LineHeight);
        Assert.Equal(["Arial", "sans-serif"], a.FontFamilies);
        Assert.True(a.Underline);
        Assert.Equal("square", a.ListStyleType);
    }

    [Fact]
    public void Size_limits_box_sizing_radii_and_vertical_align_compute()
    {
        (HtmlDocument document, StyleResolver resolver, List<string> unsupported) = Setup(
            "<div id=a>x</div><div id=b>y</div><sup id=c>2</sup><span id=d>z</span>",
            "#a { min-width: 50%; max-width: 3in; min-height: 20pt; max-height: 50%; box-sizing: border-box; border-radius: 4pt 8pt }"
            + " #b { max-width: none; min-height: auto; border-radius: 2pt; border-top-right-radius: 6pt; vertical-align: -3pt }"
            + " #d { vertical-align: 50%; max-width: -1pt }");

        ComputedStyle a = StyleOf(resolver, ById(document, "a"));
        Assert.Equal(50, a.MinWidth.Percent);
        Assert.Equal(216, a.MaxWidth.Points, 6);
        Assert.Equal(100, a.MinWidth.Resolve(200));
        Assert.Equal(20, a.MinHeight);
        Assert.True(double.IsNaN(a.MaxHeight), "a percentage height of an auto-height containing block is none");
        Assert.True(a.BorderBox);
        Assert.Equal([4.0, 8, 4, 8], a.BorderRadius);
        ComputedStyle b = StyleOf(resolver, ById(document, "b"));
        Assert.False(b.MaxWidth.IsSet);
        Assert.True(double.IsNaN(b.MinHeight));
        Assert.Equal([2.0, 6, 2, 2], b.BorderRadius);
        Assert.Equal(CssVerticalAlign.Length, b.VerticalAlign);
        Assert.Equal(-3, b.VerticalAlignLength);
        Assert.Equal(CssVerticalAlign.Super, StyleOf(resolver, ById(document, "c")).VerticalAlign);
        ComputedStyle d = StyleOf(resolver, ById(document, "d"));
        Assert.Equal(50, d.VerticalAlignPercent);
        Assert.False(d.MaxWidth.IsSet, "a negative max-width is invalid and ignored");
        Assert.Empty(unsupported);
    }

    [Fact]
    public void Counters_quotes_pseudo_elements_and_decoration_colors_compute()
    {
        (HtmlDocument document, StyleResolver resolver, List<string> unsupported) = Setup(
            "<div id=a>x</div><div id=b><span id=c>y</span></div><p id=d>z</p>",
            "#a { counter-reset: x y 5 x; counter-increment: z -2; quotes: '<' '>' } #a::before { content: 'A'; color: red }"
            + " #a::after { content: none } #b { counter-reset: none; quotes: 'odd'; color: blue; text-decoration: underline }"
            + " #c { color: green } #d { counter-increment: none 2 }");

        ComputedStyle a = StyleOf(resolver, ById(document, "a"));
        Assert.Equal([("x", 0), ("y", 5), ("x", 0)], a.CounterReset);
        Assert.Equal([("z", -2)], a.CounterIncrement);
        Assert.Equal(["<", ">"], a.Quotes!);
        Assert.NotNull(a.Before);
        Assert.Equal(1, a.Before.Color.Red);
        Assert.Equal(["<", ">"], a.Before.Quotes!);
        Assert.Null(a.Before.CounterReset);
        Assert.Null(a.After);
        ComputedStyle b = StyleOf(resolver, ById(document, "b"));
        Assert.Null(b.CounterReset);
        Assert.Null(b.Quotes);
        ComputedStyle c = StyleOf(resolver, ById(document, "c"));
        Assert.True(c.Underline);
        Assert.Equal(1, c.UnderlineColor!.Value.Blue);
        Assert.Equal(0, c.UnderlineColor!.Value.Green);
        Assert.Null(StyleOf(resolver, ById(document, "d")).CounterIncrement);
        Assert.Empty(unsupported);
    }

    [Fact]
    public void Background_images_repeats_and_border_collapse_compute_and_the_shorthand_resets_them()
    {
        (HtmlDocument document, StyleResolver resolver, List<string> unsupported) = Setup(
            "<table id=t><tr><td id=c>x</td></tr></table><div id=a>a</div><div id=b>b</div><div id=d>d</div>",
            "#t { border-collapse: collapse } #a { background: url(a.png) red no-repeat } #b { background-image: url('b.png');"
            + " background-repeat: repeat-y; background: blue } #d { background-image: none; background-repeat: round; border-collapse: x }");

        Assert.True(StyleOf(resolver, ById(document, "t")).BorderCollapse);
        Assert.True(StyleOf(resolver, ById(document, "c")).BorderCollapse);
        ComputedStyle a = StyleOf(resolver, ById(document, "a"));
        Assert.Equal("a.png", a.BackgroundImage);
        Assert.Equal("no-repeat", a.BackgroundRepeat);
        Assert.Equal(1, a.Background.Red);
        ComputedStyle b = StyleOf(resolver, ById(document, "b"));
        Assert.Null(b.BackgroundImage);
        Assert.Equal("repeat", b.BackgroundRepeat);
        ComputedStyle d = StyleOf(resolver, ById(document, "d"));
        Assert.Null(d.BackgroundImage);
        Assert.Equal("repeat", d.BackgroundRepeat);
        Assert.False(d.BorderCollapse);
        Assert.Empty(unsupported);
    }

    [Fact]
    public void Unsupported_properties_are_reported_and_known_print_properties_are_not()
    {
        (_, _, List<string> unsupported) = Setup("<p>x</p>", "p { float: left; transform: none; orphans: 2; -webkit-print-color-adjust: exact; color: red }");

        Assert.Equal(["float", "transform"], unsupported.Order());
    }

    [Fact]
    public void Matching_stops_when_the_budget_runs_out_and_says_so()
    {
        var limits = new List<string>();
        var sheet = new CssStyleSheet();
        CssParser.ParseStyleSheet(string.Concat(Enumerable.Repeat("span div div div div div div p { color: red } ", 200)), CssOrigin.Author, sheet, new CssParseContext());
        HtmlDocument document = HtmlTreeBuilder.Parse(string.Concat(Enumerable.Repeat("<div>", 100)) + "<p>x", HtmlParseLimits.Default);
        var resolver = new StyleResolver([sheet], new CssMatchBudget(10_000), _ => { }, limits.Add, 500);

        _ = StyleOf(resolver, document.Descendants().First(e => e.Name == "p"));

        Assert.Single(limits);
    }
}
