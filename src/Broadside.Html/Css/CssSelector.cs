using Broadside.Html.Dom;

namespace Broadside.Html.Css;

/// <summary>Counts the steps of selector matching, so that a hostile style sheet cannot make matching run without bound.</summary>
internal sealed class CssMatchBudget(long steps)
{
    /// <summary>Gets the steps left.</summary>
    public long Remaining { get; private set; } = steps;

    /// <summary>Gets a value indicating whether the budget ran out.</summary>
    public bool Exhausted => Remaining <= 0;

    /// <summary>Spends one step; false once none is left.</summary>
    public bool Spend()
    {
        Remaining--;
        return Remaining >= 0;
    }
}

/// <summary>
/// A selector of Selectors Level 3: compound selectors joined by combinators, matched right to left against the document tree.
/// </summary>
/// <remarks>
/// Selectors Level 3 §6.1 to §6.5 (type, universal, attribute, class and ID selectors), §6.6.5 (structural pseudo-classes: <c>:root</c>,
/// <c>:nth-child()</c>, <c>:nth-last-child()</c>, <c>:nth-of-type()</c>, <c>:nth-last-of-type()</c>, <c>:first-child</c>,
/// <c>:last-child</c>, <c>:first-of-type</c>, <c>:last-of-type</c>, <c>:only-child</c>, <c>:only-of-type</c>, <c>:empty</c>), §6.6.7
/// (<c>:not()</c> of a simple selector), §6.6.1 (<c>:link</c> matches an <c>a</c> or <c>area</c> with <c>href</c>; the user action
/// pseudo-classes never match on paper), §6.6.3 (<c>:lang()</c>), §8 (the descendant, child, next-sibling and subsequent-sibling
/// combinators) and §9 (specificity). Of the pseudo-elements (§7), <c>::before</c> and <c>::after</c> (§7.4) end a selector; the others,
/// and pseudo-classes Level 3 does not define, make the selector unsupported. CSS 2.1 §5.12.3 names the same two pseudo-elements.
/// </remarks>
internal sealed class CssSelector
{
    private readonly Compound[] _compounds;
    private readonly char[] _combinators;

    private CssSelector(Compound[] compounds, char[] combinators, int specificity, string text, string? pseudoElement)
    {
        _compounds = compounds;
        _combinators = combinators;
        Specificity = specificity;
        Text = text;
        PseudoElement = pseudoElement;
    }

    /// <summary>
    /// Gets the pseudo-element the selector ends with, <c>before</c> or <c>after</c>, or null when it selects elements (Selectors Level 3
    /// §7.4: <c>::before</c>, <c>::after</c> and their one-colon forms). The rest of the selector matches the element they belong to.
    /// </summary>
    public string? PseudoElement { get; }

    /// <summary>Gets the specificity, as <c>a * 65536 + b * 256 + c</c> with each count capped at 255 (Selectors Level 3 §9).</summary>
    public int Specificity { get; }

    /// <summary>Gets the selector as written, for messages.</summary>
    public string Text { get; }

    /// <summary>Gets the key rules are indexed by: the rightmost compound's first ID ('#'), else its first class ('.'), else its type ('t'), else '*'.</summary>
    public (char Kind, string? Value) Key => _compounds[0].Key;

    /// <summary>
    /// Parses a selector list; null when any selector in it is invalid or unsupported, which drops the whole rule (Selectors Level 3 §5).
    /// </summary>
    /// <param name="prelude">The rule's prelude.</param>
    /// <param name="unsupported">The feature that made the list unsupported (for the diagnostic), or null when it is simply invalid.</param>
    public static List<CssSelector>? ParseList(IReadOnlyList<CssComponent> prelude, out string? unsupported)
    {
        unsupported = null;
        var result = new List<CssSelector>();
        foreach (List<CssComponent> part in CssParser.SplitOnCommas(prelude))
        {
            List<CssComponent> trimmed = CssParser.Trim(part);
            if (trimmed.Count == 0 || !TryParse(trimmed, out CssSelector? selector, out unsupported))
            {
                return null;
            }

            result.Add(selector!);
        }

        return result;
    }

    private static bool TryParse(List<CssComponent> components, out CssSelector? selector, out string? unsupported)
    {
        selector = null;
        unsupported = null;
        var compounds = new List<Compound>();
        var combinators = new List<char>();
        int index = 0;
        char pending = '\0';
        while (index < components.Count)
        {
            CssComponent component = components[index];
            if (component.Token.Kind == CssTokenKind.WhiteSpace && component.Block == '\0')
            {
                if (compounds.Count > 0 && pending == '\0')
                {
                    pending = ' ';
                }

                index++;
                continue;
            }

            if (component.Token.Kind == CssTokenKind.Delim && component.Token.Value is ">" or "+" or "~")
            {
                if (compounds.Count == 0 || (pending != '\0' && pending != ' '))
                {
                    return false;
                }

                pending = component.Token.Value[0];
                index++;
                continue;
            }

            if (compounds.Count > 0)
            {
                if (pending == '\0')
                {
                    return false;
                }

                combinators.Add(pending);
                pending = '\0';
            }

            if (!Compound.TryParse(components, ref index, out Compound? compound, out unsupported))
            {
                return false;
            }

            if (compound!.PseudoElement is not null && components.Skip(index).Any(static c => !(c.Token.Kind == CssTokenKind.WhiteSpace && c.Block == '\0')))
            {
                // A pseudo-element ends the selector (Selectors Level 3 §7).
                return false;
            }

            compounds.Add(compound);
            if (compounds.Count > 32)
            {
                unsupported = "selectors of more than 32 compound selectors";
                return false;
            }
        }

        if (compounds.Count == 0 || (pending != '\0' && pending != ' '))
        {
            return false;
        }

        int a = 0, b = 0, c = 0;
        foreach (Compound compound in compounds)
        {
            compound.AddSpecificity(ref a, ref b, ref c);
        }

        string? pseudoElement = compounds[^1].PseudoElement;
        if (pseudoElement is not null)
        {
            // A pseudo-element counts as a type selector (Selectors Level 3 §9).
            c++;
        }

        int specificity = (Math.Min(a, 255) << 16) | (Math.Min(b, 255) << 8) | Math.Min(c, 255);
        compounds.Reverse();
        combinators.Reverse();
        selector = new CssSelector([.. compounds], [.. combinators], specificity, CssComponent.Serialize(components), pseudoElement);
        return true;
    }

    /// <summary>Whether the selector matches <paramref name="element"/>; false once <paramref name="budget"/> runs out.</summary>
    public bool Matches(HtmlElement element, CssMatchBudget budget) => Matches(element, 0, budget);

    private bool Matches(HtmlElement element, int part, CssMatchBudget budget)
    {
        if (!budget.Spend() || !_compounds[part].Matches(element, budget))
        {
            return false;
        }

        if (part == _compounds.Length - 1)
        {
            return true;
        }

        switch (_combinators[part])
        {
            case '>':
                return element.Parent is { } parent && Matches(parent, part + 1, budget);
            case ' ':
                for (HtmlElement? ancestor = element.Parent; ancestor is not null; ancestor = ancestor.Parent)
                {
                    if (Matches(ancestor, part + 1, budget))
                    {
                        return true;
                    }

                    if (budget.Exhausted)
                    {
                        return false;
                    }
                }

                return false;
            case '+':
                return PreviousElement(element) is { } previous && Matches(previous, part + 1, budget);
            default:
                for (HtmlElement? sibling = PreviousElement(element); sibling is not null; sibling = PreviousElement(sibling))
                {
                    if (Matches(sibling, part + 1, budget))
                    {
                        return true;
                    }

                    if (budget.Exhausted)
                    {
                        return false;
                    }
                }

                return false;
        }
    }

    private static HtmlElement? PreviousElement(HtmlElement element)
    {
        for (HtmlNode? node = element.PreviousSibling; node is not null; node = node.PreviousSibling)
        {
            if (node is HtmlElement sibling)
            {
                return sibling;
            }
        }

        return null;
    }

    private static HtmlElement? NextElement(HtmlElement element)
    {
        for (HtmlNode? node = element.NextSibling; node is not null; node = node.NextSibling)
        {
            if (node is HtmlElement sibling)
            {
                return sibling;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public override string ToString() => Text;

    private enum PseudoKind
    {
        Root,
        NthChild,
        NthLastChild,
        NthOfType,
        NthLastOfType,
        OnlyChild,
        OnlyOfType,
        Empty,
        Link,
        Never,
        Not,
        Lang,
    }

    private sealed record AttributeTest(string Name, string? Operator, string Value, bool IgnoreCase);

    private sealed record Pseudo(PseudoKind Kind, int A = 0, int B = 0, Compound? Negated = null, string? Argument = null);

    private sealed class Compound
    {
        private string? _type;
        private readonly List<string> _ids = [];
        private readonly List<string> _classes = [];
        private readonly List<AttributeTest> _attributes = [];
        private readonly List<Pseudo> _pseudos = [];

        /// <summary>Gets the pseudo-element that ends the compound (<c>before</c> or <c>after</c>), or null.</summary>
        public string? PseudoElement { get; private set; }

        public static bool TryParse(List<CssComponent> components, ref int index, out Compound? compound, out string? unsupported)
        {
            compound = new Compound();
            unsupported = null;
            int start = index;
            if (index < components.Count && components[index].Token.Kind == CssTokenKind.Ident && components[index].Block == '\0' && !components[index].IsFunction)
            {
                compound._type = components[index].Token.Value.ToLowerInvariant();
                index++;
            }
            else if (index < components.Count && components[index].Token.IsDelim('*'))
            {
                index++;
            }

            // A namespace prefix (ns|E, *|E) is not supported.
            if (index < components.Count && components[index].Token.IsDelim('|'))
            {
                unsupported = "namespace prefixes";
                return false;
            }

            while (index < components.Count)
            {
                CssComponent component = components[index];
                if (component.Block == '[')
                {
                    if (!TryParseAttribute(component.Children!, out AttributeTest? test))
                    {
                        return false;
                    }

                    compound._attributes.Add(test!);
                    index++;
                    continue;
                }

                if (component.Block != '\0')
                {
                    return false;
                }

                CssToken token = component.Token;
                if (token.Kind == CssTokenKind.Hash && !component.IsFunction)
                {
                    if (!token.IsIdHash)
                    {
                        return false;
                    }

                    compound._ids.Add(token.Value);
                    index++;
                    continue;
                }

                if (token.IsDelim('.'))
                {
                    if (index + 1 >= components.Count || components[index + 1].Token.Kind != CssTokenKind.Ident || components[index + 1].IsFunction)
                    {
                        return false;
                    }

                    compound._classes.Add(components[index + 1].Token.Value);
                    index += 2;
                    continue;
                }

                if (token.Kind == CssTokenKind.Colon)
                {
                    // ::before and ::after, and the one-colon forms CSS 2.1 wrote them in (Selectors Level 3 §7.4).
                    bool doubled = index + 1 < components.Count && components[index + 1].Token.Kind == CssTokenKind.Colon;
                    int nameAt = doubled ? index + 2 : index + 1;
                    if (nameAt < components.Count && components[nameAt] is { IsFunction: false, Block: '\0' } named && named.Token.Kind == CssTokenKind.Ident
                        && named.Token.Value.ToLowerInvariant() is "before" or "after")
                    {
                        compound.PseudoElement = named.Token.Value.ToLowerInvariant();
                        index = nameAt + 1;
                        break;
                    }

                    if (doubled)
                    {
                        unsupported = "pseudo-elements other than ::before and ::after";
                        return false;
                    }

                    if (index + 1 >= components.Count)
                    {
                        return false;
                    }

                    if (!TryParsePseudo(components[index + 1], out Pseudo? pseudo, out unsupported))
                    {
                        return false;
                    }

                    compound._pseudos.Add(pseudo!);
                    index += 2;
                    continue;
                }

                break;
            }

            return index > start;
        }

        private static bool TryParseAttribute(IReadOnlyList<CssComponent> contents, out AttributeTest? test)
        {
            test = null;
            List<CssComponent> parts = [.. contents.Where(static c => !(c.Token.Kind == CssTokenKind.WhiteSpace && c.Block == '\0'))];
            if (parts.Count == 0 || parts[0].Token.Kind != CssTokenKind.Ident || parts[0].IsFunction)
            {
                return false;
            }

            string name = parts[0].Token.Value.ToLowerInvariant();
            if (parts.Count == 1)
            {
                test = new AttributeTest(name, null, string.Empty, false);
                return true;
            }

            CssToken opToken = parts[1].Token;
            string op;
            int value;
            if (opToken.Kind != CssTokenKind.Delim)
            {
                return false;
            }

            if (opToken.Value == "=")
            {
                op = "=";
                value = 2;
            }
            else if (opToken.Value is "~" or "|" or "^" or "$" or "*" && parts.Count > 2 && parts[2].Token.IsDelim('='))
            {
                op = opToken.Value + "=";
                value = 3;
            }
            else
            {
                return false;
            }

            if (value >= parts.Count || parts[value].Token.Kind is not (CssTokenKind.Ident or CssTokenKind.String) || parts[value].IsFunction)
            {
                return false;
            }

            bool ignoreCase = false;
            if (parts.Count == value + 2 && parts[value + 1].Token.IsIdent("i"))
            {
                ignoreCase = true;
            }
            else if (parts.Count != value + 1)
            {
                return false;
            }

            test = new AttributeTest(name, op, parts[value].Token.Value, ignoreCase);
            return true;
        }

        private static bool TryParsePseudo(CssComponent component, out Pseudo? pseudo, out string? unsupported)
        {
            pseudo = null;
            unsupported = null;
            if (component.IsFunction)
            {
                string function = component.Token.Value.ToLowerInvariant();
                IReadOnlyList<CssComponent> arguments = component.Children!;
                switch (function)
                {
                    case "nth-child" or "nth-last-child" or "nth-of-type" or "nth-last-of-type":
                        if (!TryParseNth(arguments, out int a, out int b))
                        {
                            return false;
                        }

                        PseudoKind kind = function switch
                        {
                            "nth-child" => PseudoKind.NthChild,
                            "nth-last-child" => PseudoKind.NthLastChild,
                            "nth-of-type" => PseudoKind.NthOfType,
                            _ => PseudoKind.NthLastOfType,
                        };
                        pseudo = new Pseudo(kind, a, b);
                        return true;
                    case "not":
                        {
                            List<CssComponent> inner = CssParser.Trim([.. arguments]);
                            int at = 0;
                            if (!TryParse(inner, ref at, out Compound? negated, out unsupported) || at != inner.Count || !negated!.IsSimple || negated.PseudoElement is not null)
                            {
                                unsupported ??= ":not() of more than a simple selector";
                                return false;
                            }

                            pseudo = new Pseudo(PseudoKind.Not, Negated: negated);
                            return true;
                        }

                    case "lang":
                        {
                            List<CssComponent> inner = CssParser.Trim([.. arguments]);
                            if (inner.Count != 1 || inner[0].Token.Kind != CssTokenKind.Ident)
                            {
                                return false;
                            }

                            pseudo = new Pseudo(PseudoKind.Lang, Argument: inner[0].Token.Value);
                            return true;
                        }

                    default:
                        unsupported = ":" + function + "()";
                        return false;
                }
            }

            if (component.Token.Kind != CssTokenKind.Ident || component.Block != '\0')
            {
                return false;
            }

            string name = component.Token.Value.ToLowerInvariant();
            pseudo = name switch
            {
                "root" => new Pseudo(PseudoKind.Root),
                "first-child" => new Pseudo(PseudoKind.NthChild, 0, 1),
                "last-child" => new Pseudo(PseudoKind.NthLastChild, 0, 1),
                "first-of-type" => new Pseudo(PseudoKind.NthOfType, 0, 1),
                "last-of-type" => new Pseudo(PseudoKind.NthLastOfType, 0, 1),
                "only-child" => new Pseudo(PseudoKind.OnlyChild),
                "only-of-type" => new Pseudo(PseudoKind.OnlyOfType),
                "empty" => new Pseudo(PseudoKind.Empty),
                "link" or "any-link" => new Pseudo(PseudoKind.Link),
                "visited" or "hover" or "active" or "focus" or "focus-within" or "focus-visible" or "target" or "enabled" or "disabled" or "checked" or "indeterminate" => new Pseudo(PseudoKind.Never),
                _ => null,
            };
            if (pseudo is null)
            {
                unsupported = name is "first-line" or "first-letter" ? "pseudo-elements other than ::before and ::after" : ":" + name;
                return false;
            }

            return true;
        }

        /// <summary>Parses <c>An+B</c>, <c>odd</c> or <c>even</c> (CSS Syntax Module Level 3 §6) from the component values of a function.</summary>
        private static bool TryParseNth(IReadOnlyList<CssComponent> arguments, out int a, out int b)
        {
            a = 0;
            b = 0;
            string text = string.Concat(arguments.Select(static c => c.ToString())).Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
            if (text == "odd")
            {
                a = 2;
                b = 1;
                return true;
            }

            if (text == "even")
            {
                a = 2;
                return true;
            }

            int n = text.IndexOf('n', StringComparison.Ordinal);
            if (n < 0)
            {
                return int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out b);
            }

            string aText = text[..n];
            a = aText switch
            {
                "" or "+" => 1,
                "-" => -1,
                _ => int.TryParse(aText, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int parsed) ? parsed : int.MinValue,
            };
            if (a == int.MinValue)
            {
                return false;
            }

            string bText = text[(n + 1)..];
            return bText.Length == 0 || int.TryParse(bText, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out b);
        }

        public (char Kind, string? Value) Key =>
            _ids.Count > 0 ? ('#', _ids[0]) : _classes.Count > 0 ? ('.', _classes[0]) : _type is not null ? ('t', _type) : ('*', null);

        public bool IsSimple => (_type is null ? 0 : 1) + _ids.Count + _classes.Count + _attributes.Count + _pseudos.Count <= 1;

        public void AddSpecificity(ref int a, ref int b, ref int c)
        {
            a += _ids.Count;
            b += _classes.Count + _attributes.Count;
            c += _type is null ? 0 : 1;
            foreach (Pseudo pseudo in _pseudos)
            {
                if (pseudo.Kind == PseudoKind.Not)
                {
                    pseudo.Negated!.AddSpecificity(ref a, ref b, ref c);
                }
                else
                {
                    b++;
                }
            }
        }

        public bool Matches(HtmlElement element, CssMatchBudget budget)
        {
            if (_type is not null && !string.Equals(element.Name, _type, StringComparison.Ordinal))
            {
                return false;
            }

            foreach (string id in _ids)
            {
                if (!string.Equals(element.GetAttribute("id"), id, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (_classes.Count > 0)
            {
                string? classes = element.GetAttribute("class");
                if (classes is null)
                {
                    return false;
                }

                foreach (string name in _classes)
                {
                    if (!ContainsWord(classes, name, ignoreCase: false))
                    {
                        return false;
                    }
                }
            }

            foreach (AttributeTest test in _attributes)
            {
                if (!MatchesAttribute(element, test))
                {
                    return false;
                }
            }

            foreach (Pseudo pseudo in _pseudos)
            {
                if (!budget.Spend() || !MatchesPseudo(element, pseudo, budget))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool MatchesAttribute(HtmlElement element, AttributeTest test)
        {
            string? value = element.GetAttribute(test.Name);
            if (value is null)
            {
                return false;
            }

            StringComparison comparison = test.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return test.Operator switch
            {
                null => true,
                "=" => string.Equals(value, test.Value, comparison),
                "~=" => ContainsWord(value, test.Value, test.IgnoreCase),
                "|=" => string.Equals(value, test.Value, comparison) || value.StartsWith(test.Value + "-", comparison),
                "^=" => test.Value.Length > 0 && value.StartsWith(test.Value, comparison),
                "$=" => test.Value.Length > 0 && value.EndsWith(test.Value, comparison),
                _ => test.Value.Length > 0 && value.Contains(test.Value, comparison),
            };
        }

        private static bool MatchesPseudo(HtmlElement element, Pseudo pseudo, CssMatchBudget budget)
        {
            switch (pseudo.Kind)
            {
                case PseudoKind.Root:
                    return element.Parent is null;
                case PseudoKind.Never:
                    return false;
                case PseudoKind.Link:
                    return element.Name is "a" or "area" && element.GetAttribute("href") is not null;
                case PseudoKind.Empty:
                    for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
                    {
                        if (node is HtmlElement || (node is HtmlText text && text.Text.Length > 0))
                        {
                            return false;
                        }
                    }

                    return true;
                case PseudoKind.Not:
                    return !pseudo.Negated!.Matches(element, budget);
                case PseudoKind.Lang:
                    for (HtmlElement? node = element; node is not null; node = node.Parent)
                    {
                        string? lang = node.GetAttribute("lang");
                        if (lang is not null)
                        {
                            return string.Equals(lang, pseudo.Argument, StringComparison.OrdinalIgnoreCase)
                                || lang.StartsWith(pseudo.Argument + "-", StringComparison.OrdinalIgnoreCase);
                        }
                    }

                    return false;
                case PseudoKind.OnlyChild:
                    return element.Parent is not null && PreviousElement(element) is null && NextElement(element) is null;
                case PseudoKind.OnlyOfType:
                    return element.Parent is not null && Position(element, fromEnd: false, ofType: true, budget) == 1 && Position(element, fromEnd: true, ofType: true, budget) == 1;
                default:
                    if (element.Parent is null)
                    {
                        return false;
                    }

                    int position = pseudo.Kind switch
                    {
                        PseudoKind.NthChild => element.ElementIndex,
                        PseudoKind.NthLastChild => Position(element, fromEnd: true, ofType: false, budget),
                        PseudoKind.NthOfType => Position(element, fromEnd: false, ofType: true, budget),
                        _ => Position(element, fromEnd: true, ofType: true, budget),
                    };
                    return MatchesNth(pseudo.A, pseudo.B, position);
            }
        }

        private static int Position(HtmlElement element, bool fromEnd, bool ofType, CssMatchBudget budget)
        {
            int position = 1;
            HtmlNode? node = fromEnd ? element.NextSibling : element.PreviousSibling;
            while (node is not null)
            {
                if (!budget.Spend())
                {
                    return 0;
                }

                if (node is HtmlElement sibling && (!ofType || string.Equals(sibling.Name, element.Name, StringComparison.Ordinal)))
                {
                    position++;
                }

                node = fromEnd ? node.NextSibling : node.PreviousSibling;
            }

            return position;
        }

        /// <summary>Whether <paramref name="position"/> is <c>a*n + b</c> for some n ≥ 0.</summary>
        private static bool MatchesNth(int a, int b, int position)
        {
            if (position <= 0)
            {
                return false;
            }

            long difference = (long)position - b;
            if (a == 0)
            {
                return difference == 0;
            }

            return difference % a == 0 && difference / a >= 0;
        }
    }

    /// <summary>Whether the white-space-separated list <paramref name="list"/> contains <paramref name="word"/>.</summary>
    internal static bool ContainsWord(string list, string word, bool ignoreCase)
    {
        if (word.Length == 0 || word.AsSpan().ContainsAny(" \t\n\f\r"))
        {
            return false;
        }

        StringComparison comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int index = 0;
        while (index <= list.Length - word.Length)
        {
            int found = list.IndexOf(word, index, comparison);
            if (found < 0)
            {
                return false;
            }

            int end = found + word.Length;
            bool startOk = found == 0 || char.IsWhiteSpace(list[found - 1]);
            bool endOk = end == list.Length || char.IsWhiteSpace(list[end]);
            if (startOk && endOk)
            {
                return true;
            }

            index = found + 1;
        }

        return false;
    }
}
