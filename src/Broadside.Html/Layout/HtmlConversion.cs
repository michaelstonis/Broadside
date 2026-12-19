using System.Text;
using Broadside.Diagnostics;
using Broadside.Html.Css;
using Broadside.Html.Dom;
using Broadside.Html.Parsing;
using Broadside.Layout.Flow;

namespace Broadside.Html.Layout;

/// <summary>
/// One conversion: parses the document, gathers its style sheets (the converter's, the caller's, then the document's own in order),
/// reads its metadata and <c>@page</c> rules, and lays the body out through <see cref="HtmlFlowBuilder"/>.
/// </summary>
internal sealed class HtmlConversion
{
    /// <summary>The most characters of CSS read from one sheet.</summary>
    private const int MaxSheetLength = 4 * 1024 * 1024;

    /// <summary>The selector-matching steps allowed per element on average, times the element count.</summary>
    private const long MatchStepsPerElement = 20_000;

    private readonly HtmlOptions _options;
    private readonly List<CssStyleSheet> _sheets = [];

    /// <summary>Parses <paramref name="html"/> with <paramref name="options"/>.</summary>
    /// <param name="html">The HTML.</param>
    /// <param name="options">The options.</param>
    /// <param name="report">The report shared with other conversions into the same document, or null for a new one.</param>
    /// <param name="scope">How ids and links map to the anchors of a document of several conversions, or null for one conversion.</param>
    public HtmlConversion(string html, HtmlOptions options, ConversionReport? report = null, HtmlDocumentScope? scope = null)
    {
        _options = options;
        Scope = scope;
        Report = report ?? new ConversionReport();
        Resources = new ResourceLoader(options, Report);
        void OnLimit(string what) => Report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, what);
        Document = HtmlTreeBuilder.Parse(html, new HtmlParseLimits(options.MaxInputLength, options.MaxNestingDepth, options.MaxElements), OnLimit);

        var context = new CssParseContext
        {
            ResolveImport = Resources.LoadText,
            OnUnsupportedRule = rule => Report.Add(LayoutDiagnostics.HtmlCssRuleUnsupported, rule),
            OnLimit = OnLimit,
        };
        AddSheet(UserAgentStyleSheet.Text, CssOrigin.UserAgent, context);
        if (options.UserStyleSheet is { } user)
        {
            AddSheet(user, CssOrigin.User, context);
        }

        foreach (HtmlElement element in Document.Descendants())
        {
            if (element.Name == "style" && MediaApplies(element.GetAttribute("media")))
            {
                AddSheet(element.TextContent(), CssOrigin.Author, context);
            }
            else if (element.Name == "link" && element.GetAttribute("href") is { } href && IsStyleSheetLink(element) && MediaApplies(element.GetAttribute("media")))
            {
                if (Resources.LoadText(href) is { } text)
                {
                    AddSheet(text, CssOrigin.Author, context);
                }
            }
            else if (element.Name == "script")
            {
                Report.Add(LayoutDiagnostics.HtmlElementIgnored, "script");
            }
        }

        Title = Document.Head.Element("title") is { } title ? Collapse(title.TextContent()) : null;
        Language = Document.Root.GetAttribute("lang") is { Length: > 0 } lang ? lang.Trim() : null;
        foreach (HtmlElement meta in Document.Head.Elements())
        {
            if (meta.Name != "meta" || meta.GetAttribute("content") is not { Length: > 0 } content)
            {
                continue;
            }

            switch (meta.GetAttribute("name")?.Trim().ToLowerInvariant())
            {
                case "author":
                    Author = content.Trim();
                    break;
                case "description":
                    Subject = content.Trim();
                    break;
                case "keywords":
                    Keywords = content.Trim();
                    break;
            }
        }
    }

    /// <summary>Gets the parsed document.</summary>
    public HtmlDocument Document { get; }

    /// <summary>Gets what the conversion could not do.</summary>
    public ConversionReport Report { get; }

    /// <summary>Gets how ids and links map to anchors when the document holds several conversions, or null.</summary>
    public HtmlDocumentScope? Scope { get; }

    /// <summary>Gets the resource loader.</summary>
    public ResourceLoader Resources { get; }

    /// <summary>Gets the style sheets, every origin, in cascade order.</summary>
    public IReadOnlyList<CssStyleSheet> Sheets => _sheets;

    /// <summary>Gets the document's title (<c>title</c>), or null.</summary>
    public string? Title { get; }

    /// <summary>Gets the document's language (<c>html lang</c>), or null.</summary>
    public string? Language { get; }

    /// <summary>Gets the author (<c>meta name=author</c>), or null.</summary>
    public string? Author { get; }

    /// <summary>Gets the subject (<c>meta name=description</c>), or null.</summary>
    public string? Subject { get; }

    /// <summary>Gets the keywords (<c>meta name=keywords</c>), or null.</summary>
    public string? Keywords { get; }

    /// <summary>Applies the metadata to <paramref name="builder"/>.</summary>
    public void Describe(DocumentBuilder builder)
    {
        _ = builder.WithTagging(_options.Tagged);
        if (Title is { Length: > 0 })
        {
            _ = builder.WithTitle(Title);
        }

        if (Language is { Length: > 0 })
        {
            _ = builder.WithLanguage(Language);
        }

        if (Author is not null)
        {
            _ = builder.WithAuthor(Author);
        }

        if (Subject is not null)
        {
            _ = builder.WithSubject(Subject);
        }

        if (Keywords is not null)
        {
            _ = builder.WithKeywords(Keywords);
        }
    }

    /// <summary>
    /// Lays the document out as one section per run of the body's content on one page type (CSS Paged Media Module Level 3 §8.1): each
    /// with its page and page-margin boxes from <c>@page</c>, starting a new page where the page type changes.
    /// </summary>
    public void BuildSections(DocumentBuilder builder, PageSetup themePage)
    {
        var paged = new PagedMedia(_sheets, _options.DefaultPage ?? themePage, Report);
        HtmlFlowBuilder flow = CreateFlow(paged.Page.ContentWidth);
        flow.Prepare();
        IReadOnlyList<HtmlFlowBuilder.PageRun> runs = flow.PageRuns();
        for (int index = 0; index < runs.Count; index++)
        {
            HtmlFlowBuilder.PageRun run = runs[index];
            PageSetup page = paged.PageFor(run.Name);
            bool documentStart = index == 0;
            _ = builder.Section(section =>
            {
                _ = section.Size(page.Width, page.Height).Margins(page.Margins.Top, page.Margins.Right, page.Margins.Bottom, page.Margins.Left);
                paged.ApplyMarginBoxes(section, flow, run.Name, documentStart);
                _ = section.Content(c => flow.BuildRun(c, run, page.ContentWidth, documentStart));
            });
        }
    }

    /// <summary>Lays the body out into <paramref name="container"/>, a fragment of a larger document: no page setup, no metadata.</summary>
    public void BuildFragment(ContainerBuilder container)
    {
        HtmlFlowBuilder flow = CreateFlow(container.Theme.Page.ContentWidth);
        flow.Build(container);
    }

    private HtmlFlowBuilder CreateFlow(double contentWidth)
    {
        var budget = new CssMatchBudget(Math.Max(1_000_000, Document.ElementCount * MatchStepsPerElement));
        var resolver = new StyleResolver(
            _sheets,
            budget,
            property => Report.Add(LayoutDiagnostics.HtmlCssPropertyUnsupported, property),
            what => Report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, what),
            contentWidth);
        return new HtmlFlowBuilder(this, resolver, contentWidth);
    }

    private void AddSheet(string text, CssOrigin origin, CssParseContext context)
    {
        if (text.Length > MaxSheetLength)
        {
            Report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"style sheet length (limit {MaxSheetLength} characters)");
            text = text[..MaxSheetLength];
        }

        var sheet = new CssStyleSheet();
        CssParser.ParseStyleSheet(text, origin, sheet, context);
        _sheets.Add(sheet);
    }

    private static bool IsStyleSheetLink(HtmlElement link) =>
        link.GetAttribute("rel") is { } rel && CssSelector.ContainsWord(rel.ToLowerInvariant(), "stylesheet", ignoreCase: false)
        && !CssSelector.ContainsWord(rel.ToLowerInvariant(), "alternate", ignoreCase: false);

    /// <summary>Whether a <c>media</c> attribute applies to print: absent, empty, or listing <c>print</c> or <c>all</c>.</summary>
    private static bool MediaApplies(string? media)
    {
        if (string.IsNullOrWhiteSpace(media))
        {
            return true;
        }

        foreach (string part in media.Split(','))
        {
            string query = part.Trim().ToLowerInvariant();
            if (query.StartsWith("only ", StringComparison.Ordinal))
            {
                query = query[5..].TrimStart();
            }

            if (query is "print" or "all")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Collapses runs of white space to one space and trims.</summary>
    internal static string Collapse(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text)
        {
            if (c is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                space = builder.Length > 0;
                continue;
            }

            if (space)
            {
                _ = builder.Append(' ');
                space = false;
            }

            _ = builder.Append(c);
        }

        return builder.ToString();
    }
}
