using System.Globalization;
using System.Text;
using Broadside.Diagnostics;
using Broadside.Html.Css;
using Broadside.Html.Dom;

namespace Broadside.Html.Layout;

/// <summary>
/// Generates the content of the <c>::before</c> and <c>::after</c> pseudo-elements of a document: walks it in document order, keeps the
/// counters <c>counter-reset</c> and <c>counter-increment</c> define and the depth of nested quotes, renders each pseudo-element's
/// <c>content</c> into text and images, and inserts the result into the tree as an element of its own just inside its element, so the
/// layout treats it as the child it behaves as.
/// </summary>
/// <remarks>
/// CSS 2.1 §12.1 (the pseudo-elements, inheriting from their element and inserted just inside it), §12.2 (<c>content</c>: strings,
/// <c>url()</c>, <c>counter()</c>, <c>counters()</c>, <c>attr()</c> and the quote keywords), §12.3 (quotation marks and their nesting
/// depth), §12.4 (counters: reset before increment, self-nesting scopes over an element's descendants and following siblings, a counter
/// used outside any scope reset to 0 on the element that uses it), §12.4.2 (counter styles, those of <c>list-style-type</c>) and §12.4.3
/// (elements that are not displayed, and pseudo-elements that are not generated, touch no counter). Runs after every style is computed,
/// so the inserted elements never take part in selector matching.
/// </remarks>
internal sealed class GeneratedContent
{
    /// <summary>The name of the element that stands for a <c>::before</c> pseudo-element in the tree.</summary>
    public const string BeforeName = "::before";

    /// <summary>The name of the element that stands for an <c>::after</c> pseudo-element in the tree.</summary>
    public const string AfterName = "::after";

    /// <summary>The longest text one pseudo-element generates; the rest is dropped.</summary>
    private const int MaxTextLength = 10_000;

    /// <summary>The most counters with distinct names a document keeps.</summary>
    private const int MaxCounterNames = 256;

    /// <summary>The quotation marks used when <c>quotes</c> is not set: the English double, then single, marks.</summary>
    private static readonly string[] DefaultQuotes = ["“", "”", "‘", "’"];

    private readonly Func<HtmlElement, ComputedStyle> _styleOf;
    private readonly Action<HtmlElement, ComputedStyle> _register;
    private readonly ConversionReport _report;
    private readonly Dictionary<string, List<Counter>> _counters = new(StringComparer.Ordinal);
    private readonly List<(HtmlElement Host, HtmlElement Generated, bool Before)> _insertions = [];
    private int _quoteDepth;

    /// <summary>A counter instance: its value and the element whose children are its scope.</summary>
    private sealed class Counter(int value, HtmlElement? scope)
    {
        public int Value { get; set; } = value;

        public HtmlElement? Scope { get; } = scope;
    }

    /// <summary>Creates a generator.</summary>
    /// <param name="styleOf">The computed style of an element.</param>
    /// <param name="register">Records the style of an element the generator inserts.</param>
    /// <param name="report">Receives what is left out.</param>
    public GeneratedContent(Func<HtmlElement, ComputedStyle> styleOf, Action<HtmlElement, ComputedStyle> register, ConversionReport report)
    {
        _styleOf = styleOf;
        _register = register;
        _report = report;
    }

    /// <summary>Generates the pseudo-elements of <paramref name="root"/> and its descendants and inserts them into the tree.</summary>
    public void Generate(HtmlElement root)
    {
        var stack = new Stack<(HtmlElement Element, bool Exit)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            (HtmlElement element, bool exit) = stack.Pop();
            ComputedStyle style = _styleOf(element);
            if (exit)
            {
                if (style.After is { } after)
                {
                    Pseudo(element, after, before: false);
                }

                EndScopes(element);
                continue;
            }

            // An element that is not displayed resets and increments nothing (CSS 2.1 §12.4.3), nor do its descendants.
            if (style.Display == CssDisplay.None)
            {
                continue;
            }

            Count(style, element.Parent);
            if (style.Before is { } before)
            {
                Pseudo(element, before, before: true);
            }

            stack.Push((element, true));
            HtmlNode? child = element.LastChild;
            for (; child is not null; child = child.PreviousSibling)
            {
                if (child is HtmlElement childElement)
                {
                    stack.Push((childElement, false));
                }
            }
        }

        // The tree changes only now, after every element's style is computed: inserted elements never shift a sibling or a child
        // index a selector reads.
        foreach ((HtmlElement host, HtmlElement generated, bool isBefore) in _insertions)
        {
            if (isBefore && host.FirstChild is { } first)
            {
                host.InsertBefore(generated, first);
            }
            else
            {
                host.Append(generated);
            }
        }
    }

    /// <summary>Whether generated content inside <paramref name="element"/> has a place in the layout: not in replaced or void elements, table parts or lists.</summary>
    private static bool Hosts(HtmlElement element, ComputedStyle style) =>
        element.Name is not ("img" or "br" or "hr" or "wbr" or "html" or "table" or "thead" or "tbody" or "tfoot" or "tr" or "col" or "colgroup"
            or "ul" or "ol" or "menu" or "dir" or "iframe" or "object" or "embed" or "video" or "audio" or "canvas" or "svg" or "math"
            or "input" or "select" or "textarea" or "button")
        && style.Display is not (CssDisplay.Table or CssDisplay.TableRowGroup or CssDisplay.TableHeaderGroup or CssDisplay.TableFooterGroup
            or CssDisplay.TableRow or CssDisplay.TableColumn);

    private void Pseudo(HtmlElement host, ComputedStyle style, bool before)
    {
        if (!Hosts(host, _styleOf(host)))
        {
            _report.Add(LayoutDiagnostics.HtmlLayoutFallback, "::before and ::after on images, rules, tables, rows and lists (left out)");
            return;
        }

        // The pseudo-element is a child of its element: what it resets is in scope for the element's other children.
        Count(style, host);
        var generated = new HtmlElement(before ? BeforeName : AfterName);
        _register(generated, style);
        var text = new StringBuilder();
        foreach (CssComponent component in style.Content!)
        {
            if (component.Token.Kind == CssTokenKind.WhiteSpace && component.Block == '\0')
            {
                continue;
            }

            if (Url(component) is { } url)
            {
                Flush(generated, text);
                var image = new HtmlElement("img");
                image.AddAttribute("src", url);
                image.AddAttribute("alt", string.Empty);
                generated.Append(image);
                _register(image, style.Inherit());
                continue;
            }

            if (text.Length < MaxTextLength)
            {
                Append(text, component, host, style);
            }
        }

        Flush(generated, text);
        if (generated.FirstChild is not null)
        {
            _insertions.Add((host, generated, before));
        }
    }

    private static void Flush(HtmlElement generated, StringBuilder text)
    {
        if (text.Length > 0)
        {
            generated.Append(new HtmlText(text.Length > MaxTextLength ? text.ToString(0, MaxTextLength) : text.ToString()));
            _ = text.Clear();
        }
    }

    /// <summary>The URI of a <c>url()</c> in <c>content</c>, or null.</summary>
    private static string? Url(CssComponent component)
    {
        if (component.Token.Kind == CssTokenKind.Url && !component.IsFunction)
        {
            return component.Token.Value;
        }

        return component.IsFunctionNamed("url") && CssParser.Trim([.. component.Children!]) is [{ Token.Kind: CssTokenKind.String } argument] ? argument.Token.Value : null;
    }

    private void Append(StringBuilder text, CssComponent component, HtmlElement host, ComputedStyle style)
    {
        if (component.Token.Kind == CssTokenKind.String && !component.IsFunction && component.Block == '\0')
        {
            _ = text.Append(component.Token.Value);
            return;
        }

        if (component.Token.Kind == CssTokenKind.Ident && !component.IsFunction && component.Block == '\0')
        {
            string[] quotes = style.Quotes ?? DefaultQuotes;
            switch (component.Token.Value.ToLowerInvariant())
            {
                case "open-quote":
                    if (quotes.Length >= 2)
                    {
                        int pair = Math.Min(_quoteDepth, (quotes.Length / 2) - 1);
                        _ = text.Append(quotes[pair * 2]);
                    }

                    _quoteDepth = Math.Min(_quoteDepth + 1, 1_000_000);
                    return;
                case "close-quote":
                    // A close quote that would make the depth negative draws nothing (CSS 2.1 §12.3.2).
                    if (_quoteDepth > 0)
                    {
                        _quoteDepth--;
                        if (quotes.Length >= 2)
                        {
                            int pair = Math.Min(_quoteDepth, (quotes.Length / 2) - 1);
                            _ = text.Append(quotes[(pair * 2) + 1]);
                        }
                    }

                    return;
                case "no-open-quote":
                    _quoteDepth = Math.Min(_quoteDepth + 1, 1_000_000);
                    return;
                case "no-close-quote":
                    _quoteDepth = Math.Max(0, _quoteDepth - 1);
                    return;
            }
        }

        if (component.IsFunction)
        {
            List<List<CssComponent>> arguments = [.. CssParser.SplitOnCommas(component.Children!).Select(CssParser.Trim)];
            switch (component.Token.Value.ToLowerInvariant())
            {
                case "counter" when arguments.Count is 1 or 2 && Name(arguments[0]) is { } name:
                    {
                        string? counterStyle = arguments.Count == 2 ? Name(arguments[1]) : "decimal";
                        if (counterStyle is not null)
                        {
                            List<Counter> instances = Instances(name, host);
                            _ = text.Append(Format(instances[^1].Value, counterStyle));
                        }

                        return;
                    }

                case "counters" when arguments.Count is 2 or 3 && Name(arguments[0]) is { } name && arguments[1] is [{ Token.Kind: CssTokenKind.String } separator]:
                    {
                        string? counterStyle = arguments.Count == 3 ? Name(arguments[2]) : "decimal";
                        if (counterStyle is not null)
                        {
                            List<Counter> instances = Instances(name, host);
                            for (int i = 0; i < instances.Count && text.Length < MaxTextLength; i++)
                            {
                                _ = text.Append(i > 0 ? separator.Token.Value : string.Empty).Append(Format(instances[i].Value, counterStyle));
                            }
                        }

                        return;
                    }

                case "attr" when arguments.Count == 1 && Name(arguments[0]) is { } attribute:
                    _ = text.Append(host.GetAttribute(attribute.ToLowerInvariant()) ?? string.Empty);
                    return;
            }
        }

        _report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "content: " + Shorten(component.ToString()));
    }

    private static string Shorten(string text) => text.Length > 40 ? text[..40] + "..." : text;

    /// <summary>The identifier that is the whole of <paramref name="argument"/>, or null.</summary>
    private static string? Name(List<CssComponent> argument) =>
        argument is [{ IsFunction: false, Block: '\0' } only] && only.Token.Kind == CssTokenKind.Ident ? only.Token.Value : null;

    /// <summary>
    /// The instances of counter <paramref name="name"/> in scope, outermost first; when none is, the counter is reset to 0 on the
    /// pseudo-element that uses it, a child of <paramref name="host"/>, first (CSS 2.1 §12.4.1).
    /// </summary>
    private List<Counter> Instances(string name, HtmlElement host)
    {
        if (!_counters.TryGetValue(name, out List<Counter>? instances))
        {
            if (_counters.Count >= MaxCounterNames)
            {
                _report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"counters (limit {MaxCounterNames} names)");
                return [new Counter(0, null)];
            }

            _counters[name] = instances = [];
        }

        if (instances.Count == 0)
        {
            instances.Add(new Counter(0, host));
        }

        return instances;
    }

    /// <summary>Applies the resets of <paramref name="style"/>, then its increments, for a box whose siblings are the children of <paramref name="scope"/>.</summary>
    private void Count(ComputedStyle style, HtmlElement? scope)
    {
        if (style.CounterReset is { } resets)
        {
            foreach ((string name, int value) in resets)
            {
                if (!_counters.TryGetValue(name, out List<Counter>? instances))
                {
                    if (_counters.Count >= MaxCounterNames)
                    {
                        _report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"counters (limit {MaxCounterNames} names)");
                        continue;
                    }

                    _counters[name] = instances = [];
                }

                // A reset on a later sibling, or a later reset on the same element, ends the earlier one's scope (CSS 2.1 §12.4.1).
                if (instances.Count > 0 && ReferenceEquals(instances[^1].Scope, scope))
                {
                    instances[^1].Value = value;
                }
                else if (instances.Count < 1_024)
                {
                    instances.Add(new Counter(value, scope));
                }
            }
        }

        if (style.CounterIncrement is { } increments)
        {
            foreach ((string name, int value) in increments)
            {
                List<Counter> instances;
                if (_counters.TryGetValue(name, out List<Counter>? found) && found.Count > 0)
                {
                    instances = found;
                }
                else if (_counters.Count < MaxCounterNames || found is not null)
                {
                    // Outside every scope: reset to 0 on this element first (CSS 2.1 §12.4.1).
                    _counters[name] = instances = found ?? [];
                    instances.Add(new Counter(0, scope));
                }
                else
                {
                    _report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"counters (limit {MaxCounterNames} names)");
                    continue;
                }

                instances[^1].Value = (int)Math.Clamp((long)instances[^1].Value + value, int.MinValue, int.MaxValue);
            }
        }
    }

    /// <summary>Ends the scopes of the counters the children of <paramref name="element"/> reset.</summary>
    private void EndScopes(HtmlElement element)
    {
        if (_counters.Count == 0)
        {
            return;
        }

        foreach (List<Counter> instances in _counters.Values)
        {
            while (instances.Count > 0 && ReferenceEquals(instances[^1].Scope, element))
            {
                instances.RemoveAt(instances.Count - 1);
            }
        }
    }

    /// <summary>
    /// Formats a counter value in a <c>list-style-type</c> style (CSS 2.1 §12.4.2 and §12.5.1); a value the alphabetic and roman styles
    /// cannot show, and a style outside the subset, fall back to decimal.
    /// </summary>
    internal string Format(int value, string style)
    {
        switch (style.ToLowerInvariant())
        {
            case "none":
                return string.Empty;
            case "disc":
                return "•";
            case "circle":
                return "◦";
            case "square":
                return "▪";
            case "decimal":
                return value.ToString(CultureInfo.InvariantCulture);
            case "decimal-leading-zero":
                return value is >= 0 and < 10 ? "0" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
            case "lower-roman" when value is >= 1 and <= 3999:
                return Roman(value).ToLowerInvariant();
            case "upper-roman" when value is >= 1 and <= 3999:
                return Roman(value);
            case "lower-alpha" or "lower-latin" when value >= 1:
                return Alphabetic(value, 'a', 26);
            case "upper-alpha" or "upper-latin" when value >= 1:
                return Alphabetic(value, 'A', 26);
            case "lower-greek" when value >= 1:
                return Alphabetic(value, 'α', 24);
            case "lower-roman" or "upper-roman" or "lower-alpha" or "lower-latin" or "upper-alpha" or "upper-latin" or "lower-greek":
                return value.ToString(CultureInfo.InvariantCulture);
            default:
                _report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, "counter style " + style + " (decimal used)");
                return value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static string Roman(int value)
    {
        ReadOnlySpan<int> values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var builder = new StringBuilder();
        for (int i = 0; i < values.Length; i++)
        {
            while (value >= values[i])
            {
                _ = builder.Append(symbols[i]);
                value -= values[i];
            }
        }

        return builder.ToString();
    }

    /// <summary>The alphabetic numeral of <paramref name="value"/> (1 is the first letter, 27 the first two), over <paramref name="count"/> letters.</summary>
    private static string Alphabetic(int value, char first, int count)
    {
        var builder = new StringBuilder();
        long n = value;
        while (n > 0)
        {
            n--;
            char letter = (char)(first + (n % count));

            // Greek skips final sigma (U+03C2) after rho.
            if (first == 'α' && letter >= 'ς')
            {
                letter++;
            }

            _ = builder.Insert(0, letter);
            n /= count;
        }

        return builder.ToString();
    }
}
