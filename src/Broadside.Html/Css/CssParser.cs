namespace Broadside.Html.Css;

/// <summary>What a style sheet parse reports and asks for: dropped rules, imports, and the bounds it stays within.</summary>
internal sealed class CssParseContext
{
    /// <summary>The most style rules kept over a whole conversion.</summary>
    public const int MaxRules = 10_000;

    /// <summary>The deepest nesting of <c>@import</c>.</summary>
    public const int MaxImportDepth = 4;

    /// <summary>The deepest nesting of blocks and functions read; deeper content is skipped.</summary>
    public const int MaxBlockDepth = 64;

    /// <summary>Gets or sets the position the next rule gets (<see cref="CssStyleRule.Order"/>); shared by every sheet of a conversion.</summary>
    public int NextOrder { get; set; }

    /// <summary>Gets or sets the number of style rules kept so far.</summary>
    public int RuleCount { get; set; }

    /// <summary>Gets or sets the function that returns the text of an imported sheet for its URL, or null; null to skip imports.</summary>
    public Func<string, string?>? ResolveImport { get; init; }

    /// <summary>Gets or sets what receives the name of each unsupported at-rule or selector feature.</summary>
    public Action<string>? OnUnsupportedRule { get; init; }

    /// <summary>Gets or sets what receives the description of each bound passed.</summary>
    public Action<string>? OnLimit { get; init; }

    /// <summary>Gets or sets the current <c>@import</c> depth.</summary>
    public int ImportDepth { get; set; }
}

/// <summary>
/// Parses CSS: a style sheet into rules, a <c>style</c> attribute into declarations, and the component values both are made of.
/// Lenient the way CSS is: a rule whose selector cannot be read is dropped, a declaration that is not one is dropped, and parsing goes
/// on at the next rule or declaration.
/// </summary>
/// <remarks>
/// CSS Syntax Module Level 3 §5.5 (parser algorithms: consume a style sheet's contents, an at-rule, a qualified rule, a block's
/// contents, a declaration, a component value, a simple block, a function). At-rules: <c>@media</c> (the media types <c>all</c> and
/// <c>print</c> apply; a query with media features does not), <c>@page</c> with its margin boxes, <c>@font-face</c>, <c>@import</c>
/// through the context and <c>@charset</c> (ignored); any other at-rule is dropped and reported.
/// </remarks>
internal static class CssParser
{
    private static readonly HashSet<string> MarginBoxNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "top-left-corner", "top-left", "top-center", "top-right", "top-right-corner", "bottom-left-corner", "bottom-left", "bottom-center",
        "bottom-right", "bottom-right-corner", "left-top", "left-middle", "left-bottom", "right-top", "right-middle", "right-bottom",
    };

    /// <summary>Parses <paramref name="text"/> as a style sheet of <paramref name="origin"/> into <paramref name="sheet"/>.</summary>
    public static void ParseStyleSheet(string text, CssOrigin origin, CssStyleSheet sheet, CssParseContext context)
    {
        List<CssComponent> components = ReadComponents(CssTokenizer.Tokenize(text));
        ParseRules(components, origin, sheet, context, topLevel: true);
    }

    /// <summary>Parses the value of a <c>style</c> attribute into declarations.</summary>
    public static List<CssDeclaration> ParseDeclarations(string text)
    {
        List<CssComponent> components = ReadComponents(CssTokenizer.Tokenize(text));
        return ReadDeclarations(components, out _);
    }

    /// <summary>Parses <paramref name="text"/> as a list of component values (a property value given as text).</summary>
    public static List<CssComponent> ParseValue(string text) => Trim(ReadComponents(CssTokenizer.Tokenize(text)));

    /// <summary>Turns a token list into component values: functions and simple blocks nest (§5.5.8).</summary>
    public static List<CssComponent> ReadComponents(List<CssToken> tokens)
    {
        int index = 0;
        return ReadUntil(tokens, ref index, CssTokenKind.EndOfFile, 0);
    }

    private static List<CssComponent> ReadUntil(List<CssToken> tokens, ref int index, CssTokenKind close, int depth)
    {
        var result = new List<CssComponent>();
        while (index < tokens.Count)
        {
            CssToken token = tokens[index++];
            if (token.Kind == close)
            {
                return result;
            }

            switch (token.Kind)
            {
                case CssTokenKind.Function:
                    {
                        List<CssComponent> arguments = ReadNested(tokens, ref index, CssTokenKind.CloseParen, depth);
                        result.Add(CssComponent.Function(token.Value, arguments));
                        break;
                    }

                case CssTokenKind.OpenParen:
                    result.Add(CssComponent.SimpleBlock('(', ReadNested(tokens, ref index, CssTokenKind.CloseParen, depth)));
                    break;
                case CssTokenKind.OpenSquare:
                    result.Add(CssComponent.SimpleBlock('[', ReadNested(tokens, ref index, CssTokenKind.CloseSquare, depth)));
                    break;
                case CssTokenKind.OpenCurly:
                    result.Add(CssComponent.SimpleBlock('{', ReadNested(tokens, ref index, CssTokenKind.CloseCurly, depth)));
                    break;
                default:
                    result.Add(CssComponent.FromToken(token));
                    break;
            }
        }

        return result;
    }

    private static List<CssComponent> ReadNested(List<CssToken> tokens, ref int index, CssTokenKind close, int depth)
    {
        if (depth + 1 < CssParseContext.MaxBlockDepth)
        {
            return ReadUntil(tokens, ref index, close, depth + 1);
        }

        // Too deep: skip to the matching close without building anything (bounded by the input).
        int level = 1;
        while (index < tokens.Count && level > 0)
        {
            CssTokenKind kind = tokens[index++].Kind;
            if (kind is CssTokenKind.Function or CssTokenKind.OpenParen or CssTokenKind.OpenSquare or CssTokenKind.OpenCurly)
            {
                level++;
            }
            else if (kind is CssTokenKind.CloseParen or CssTokenKind.CloseSquare or CssTokenKind.CloseCurly)
            {
                level--;
            }
        }

        return [];
    }

    private static void ParseRules(IReadOnlyList<CssComponent> components, CssOrigin origin, CssStyleSheet sheet, CssParseContext context, bool topLevel)
    {
        int index = 0;
        while (index < components.Count)
        {
            CssComponent component = components[index];
            CssTokenKind kind = component.Token.Kind;
            if (component.Block == '\0' && !component.IsFunction && (kind == CssTokenKind.WhiteSpace || (topLevel && kind is CssTokenKind.Cdo or CssTokenKind.Cdc) || kind == CssTokenKind.Semicolon))
            {
                index++;
                continue;
            }

            if (component.Block == '\0' && !component.IsFunction && kind == CssTokenKind.AtKeyword)
            {
                // §5.5.2: the prelude runs to a ';' or a '{}' block.
                int start = ++index;
                while (index < components.Count && components[index].Block != '{' && components[index].Token.Kind != CssTokenKind.Semicolon)
                {
                    index++;
                }

                List<CssComponent> prelude = Trim([.. Slice(components, start, index)]);
                CssComponent? block = index < components.Count && components[index].Block == '{' ? components[index] : null;
                index++;
                ParseAtRule(component.Token.Value, prelude, block, origin, sheet, context);
                continue;
            }

            // §5.5.3: a qualified rule's prelude runs to its '{}' block; without one it is dropped.
            int preludeStart = index;
            while (index < components.Count && components[index].Block != '{')
            {
                index++;
            }

            if (index >= components.Count)
            {
                return;
            }

            List<CssComponent> selectorText = Trim([.. Slice(components, preludeStart, index)]);
            CssComponent rule = components[index++];
            AddStyleRule(selectorText, rule.Children!, origin, sheet, context);
        }
    }

    private static IEnumerable<CssComponent> Slice(IReadOnlyList<CssComponent> components, int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            yield return components[i];
        }
    }

    private static void AddStyleRule(List<CssComponent> prelude, IReadOnlyList<CssComponent> block, CssOrigin origin, CssStyleSheet sheet, CssParseContext context)
    {
        List<CssSelector>? selectors = CssSelector.ParseList(prelude, out string? unsupported);
        if (selectors is null)
        {
            if (unsupported is not null)
            {
                context.OnUnsupportedRule?.Invoke(unsupported);
            }

            return;
        }

        List<CssDeclaration> declarations = ReadDeclarations(block, out _);
        foreach (CssSelector selector in selectors)
        {
            if (context.RuleCount >= CssParseContext.MaxRules)
            {
                if (context.RuleCount == CssParseContext.MaxRules)
                {
                    context.RuleCount++;
                    context.OnLimit?.Invoke($"style rules (limit {CssParseContext.MaxRules})");
                }

                return;
            }

            context.RuleCount++;
            sheet.StyleRules.Add(new CssStyleRule(selector, declarations, origin, context.NextOrder++));
        }
    }

    private static void ParseAtRule(string name, List<CssComponent> prelude, CssComponent? block, CssOrigin origin, CssStyleSheet sheet, CssParseContext context)
    {
        switch (name.ToLowerInvariant())
        {
            case "charset":
            case "namespace":
                return;
            case "media":
                if (block is not null && MediaMatches(prelude, context))
                {
                    ParseRules(block.Children!, origin, sheet, context, topLevel: false);
                }

                return;
            case "page":
                if (block is not null)
                {
                    ParsePageRule(prelude, block, sheet, context);
                }

                return;
            case "font-face":
                if (block is not null)
                {
                    sheet.FontFaces.Add(ReadDeclarations(block.Children!, out _));
                }

                return;
            case "import":
                ParseImport(prelude, origin, sheet, context);
                return;
            default:
                context.OnUnsupportedRule?.Invoke("@" + name.ToLowerInvariant());
                return;
        }
    }

    private static void ParseImport(List<CssComponent> prelude, CssOrigin origin, CssStyleSheet sheet, CssParseContext context)
    {
        if (prelude.Count == 0)
        {
            return;
        }

        CssComponent first = prelude[0];
        string? url = first.Token.Kind is CssTokenKind.String or CssTokenKind.Url && first.Block == '\0' && !first.IsFunction ? first.Token.Value
            : first.IsFunctionNamed("url") && first.Children!.FirstOrDefault(static c => c.Token.Kind == CssTokenKind.String) is { } argument ? argument.Token.Value
            : null;
        if (url is null)
        {
            return;
        }

        // A media list after the URL limits the import like @media.
        List<CssComponent> media = Trim([.. prelude.Skip(1)]);
        if (media.Count > 0 && !MediaMatches(media, context))
        {
            return;
        }

        sheet.Imports.Add(url);
        if (context.ResolveImport is null)
        {
            return;
        }

        if (context.ImportDepth >= CssParseContext.MaxImportDepth)
        {
            context.OnLimit?.Invoke($"@import nesting (limit {CssParseContext.MaxImportDepth})");
            return;
        }

        string? text = context.ResolveImport(url);
        if (text is null)
        {
            return;
        }

        context.ImportDepth++;
        try
        {
            ParseStyleSheet(text, origin, sheet, context);
        }
        finally
        {
            context.ImportDepth--;
        }
    }

    /// <summary>Whether a media query list applies to print (Media Queries: any query of type <c>print</c> or <c>all</c> without features).</summary>
    private static bool MediaMatches(List<CssComponent> prelude, CssParseContext context)
    {
        if (prelude.Count == 0)
        {
            return true;
        }

        bool any = false;
        foreach (List<CssComponent> query in SplitOnCommas(prelude))
        {
            List<CssComponent> words = [.. query.Where(static c => c.Token.Kind != CssTokenKind.WhiteSpace || c.Block != '\0')];
            if (words.Count == 0)
            {
                continue;
            }

            if (words.Any(static c => c.Block == '('))
            {
                context.OnUnsupportedRule?.Invoke("media features");
                continue;
            }

            int at = 0;
            if (words[at].Token.IsIdent("only"))
            {
                at++;
            }

            if (at < words.Count && (words[at].Token.IsIdent("print") || words[at].Token.IsIdent("all")) && at + 1 == words.Count)
            {
                any = true;
            }
        }

        return any;
    }

    private static void ParsePageRule(List<CssComponent> prelude, CssComponent block, CssStyleSheet sheet, CssParseContext context)
    {
        // @page <page-selector-list>? where a selector is a page type name and pseudo-classes, :first, :left, :right or :blank
        // (CSS Paged Media Module Level 3 §4.2, §4.3). A selector list that does not parse drops the rule.
        var selectors = new List<(string? Name, List<string> PseudoClasses)>();
        var current = (Name: (string?)null, PseudoClasses: new List<string>());
        bool started = false;
        for (int i = 0; i < prelude.Count; i++)
        {
            CssComponent component = prelude[i];
            if (component.Block != '\0' || component.IsFunction)
            {
                return;
            }

            switch (component.Token.Kind)
            {
                case CssTokenKind.WhiteSpace:
                    continue;
                case CssTokenKind.Comma when started:
                    selectors.Add(current);
                    current = (null, []);
                    started = false;
                    continue;
                case CssTokenKind.Ident when !started:
                    current.Name = component.Token.Value;
                    started = true;
                    continue;
                case CssTokenKind.Colon when i + 1 < prelude.Count && prelude[i + 1].Token.Kind is CssTokenKind.Ident or CssTokenKind.Function && prelude[i + 1].Block == '\0':
                    string pseudoClass = prelude[i + 1].Token.Value.ToLowerInvariant();
                    if (prelude[i + 1].IsFunction || pseudoClass is not ("first" or "left" or "right" or "blank"))
                    {
                        context.OnUnsupportedRule?.Invoke("@page :" + pseudoClass);
                        return;
                    }

                    current.PseudoClasses.Add(pseudoClass);
                    started = true;
                    i++;
                    continue;
                default:
                    return;
            }
        }

        if (started || selectors.Count == 0)
        {
            selectors.Add(current);
        }

        var declarations = new List<CssComponent>();
        var boxes = new Dictionary<string, IReadOnlyList<CssDeclaration>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<CssComponent> contents = block.Children!;
        for (int i = 0; i < contents.Count; i++)
        {
            CssComponent component = contents[i];
            if (component.Token.Kind == CssTokenKind.AtKeyword && component.Block == '\0' && !component.IsFunction)
            {
                int j = i + 1;
                while (j < contents.Count && contents[j].Block != '{' && contents[j].Token.Kind != CssTokenKind.Semicolon)
                {
                    j++;
                }

                if (j < contents.Count && contents[j].Block == '{')
                {
                    string box = component.Token.Value.ToLowerInvariant();
                    if (MarginBoxNames.Contains(box))
                    {
                        boxes[box] = ReadDeclarations(contents[j].Children!, out _);
                    }
                    else
                    {
                        context.OnUnsupportedRule?.Invoke("@" + box);
                    }
                }

                i = j;
                continue;
            }

            declarations.Add(component);
        }

        List<CssDeclaration> read = ReadDeclarations(declarations, out _);
        int order = context.NextOrder++;
        foreach ((string? name, List<string> pseudoClasses) in selectors)
        {
            sheet.PageRules.Add(new CssPageRule(name, pseudoClasses, read, boxes, order));
        }
    }

    /// <summary>Reads the declarations of a block's contents (§5.5.5), dropping what is not a declaration.</summary>
    public static List<CssDeclaration> ReadDeclarations(IReadOnlyList<CssComponent> contents, out int dropped)
    {
        var result = new List<CssDeclaration>();
        dropped = 0;
        int index = 0;
        while (index < contents.Count)
        {
            int start = index;
            while (index < contents.Count && !(contents[index].Token.Kind == CssTokenKind.Semicolon && contents[index].Block == '\0' && !contents[index].IsFunction))
            {
                index++;
            }

            List<CssComponent> part = Trim([.. Slice(contents, start, index)]);
            index++;
            if (part.Count == 0)
            {
                continue;
            }

            if (TryReadDeclaration(part, out CssDeclaration? declaration))
            {
                result.Add(declaration);
            }
            else
            {
                dropped++;
            }
        }

        return result;
    }

    private static bool TryReadDeclaration(List<CssComponent> part, out CssDeclaration declaration)
    {
        declaration = null!;
        if (part[0].Token.Kind != CssTokenKind.Ident || part[0].Block != '\0' || part[0].IsFunction)
        {
            return false;
        }

        int colon = 1;
        while (colon < part.Count && part[colon].Token.Kind == CssTokenKind.WhiteSpace)
        {
            colon++;
        }

        if (colon >= part.Count || part[colon].Token.Kind != CssTokenKind.Colon)
        {
            return false;
        }

        List<CssComponent> value = Trim([.. part.Skip(colon + 1)]);
        bool important = false;

        // "!important" at the end (§5.5.6, step 5).
        int last = value.Count - 1;
        if (last >= 1 && value[last].Token.IsIdent("important"))
        {
            int bang = last - 1;
            while (bang >= 0 && value[bang].Token.Kind == CssTokenKind.WhiteSpace)
            {
                bang--;
            }

            if (bang >= 0 && value[bang].Token.IsDelim('!'))
            {
                important = true;
                value = Trim(value.GetRange(0, bang));
            }
        }

        string name = part[0].Token.Value;
        string property = name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant();
        declaration = new CssDeclaration(property, value, important);
        return true;
    }

    /// <summary>Splits component values at top-level commas.</summary>
    public static List<List<CssComponent>> SplitOnCommas(IReadOnlyList<CssComponent> components)
    {
        var result = new List<List<CssComponent>> { new() };
        foreach (CssComponent component in components)
        {
            if (component.Token.Kind == CssTokenKind.Comma && component.Block == '\0' && !component.IsFunction)
            {
                result.Add([]);
            }
            else
            {
                result[^1].Add(component);
            }
        }

        return result;
    }

    /// <summary>Removes leading and trailing white space.</summary>
    public static List<CssComponent> Trim(List<CssComponent> components)
    {
        int start = 0;
        int end = components.Count;
        while (start < end && IsWhiteSpace(components[start]))
        {
            start++;
        }

        while (end > start && IsWhiteSpace(components[end - 1]))
        {
            end--;
        }

        return start == 0 && end == components.Count ? components : components.GetRange(start, end - start);
    }

    private static bool IsWhiteSpace(CssComponent component) => component.Token.Kind == CssTokenKind.WhiteSpace && component.Block == '\0';
}
