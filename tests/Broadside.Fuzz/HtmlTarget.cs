using System.Text;
using Broadside.Html;
using Broadside.Html.Css;
using Broadside.Html.Dom;
using Broadside.Html.Parsing;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>html</c> and <c>css</c> targets (issue #635). <c>html</c>: the input as UTF-8 is parsed into a tree, which is checked to be
/// well formed, and an input of at most <see cref="MaxBuildLength"/> bytes is converted to a document. <c>css</c>: the input is parsed
/// as a style sheet and as a <c>style</c> attribute, and its rules are cascaded over a small document. HTML and CSS have no invalid
/// input, so any exception is a finding.
/// </summary>
/// <remarks>HTML Standard §13.2 (parsing), CSS Syntax Module Level 3 §5 and Selectors Level 3.</remarks>
internal static class HtmlTarget
{
    /// <summary>The longest input also converted to a document, which costs far more than parsing.</summary>
    private const int MaxBuildLength = 4096;

    private const string Document = "<html lang=en><body><div id=a class='x y'><p>One <b>two</b></p><ul><li>3</li><li>4</li></ul><table><tr><td>5</td></tr></table></div></body></html>";

    public static void Html(ReadOnlySpan<byte> data)
    {
        string html = Encoding.UTF8.GetString(data);
        HtmlDocument document = HtmlTreeBuilder.Parse(html, new HtmlParseLimits(1 << 20, 256, 20_000));
        Check(document.Root, 0);
        if (data.Length <= MaxBuildLength)
        {
            using PdfDocument pdf = HtmlConverter.Create(html);
        }
    }

    public static void Css(ReadOnlySpan<byte> data)
    {
        string css = Encoding.UTF8.GetString(data);
        _ = CssParser.ParseDeclarations(css);
        var sheet = new CssStyleSheet();
        CssParser.ParseStyleSheet(css, CssOrigin.Author, sheet, new CssParseContext { ResolveImport = static _ => "p { color: red }" });
        HtmlDocument document = HtmlTreeBuilder.Parse(Document, HtmlParseLimits.Default);
        var resolver = new StyleResolver([sheet], new CssMatchBudget(200_000), static _ => { }, static _ => { }, 500);
        var styles = new Dictionary<HtmlElement, ComputedStyle>();
        foreach (HtmlElement element in new[] { document.Root }.Concat(document.Descendants()))
        {
            ComputedStyle? parent = element.Parent is { } p ? styles[p] : null;
            styles[element] = resolver.Compute(element, parent, 12);
        }

        if (data.Length <= MaxBuildLength)
        {
            using PdfDocument pdf = HtmlConverter.Create("<style>" + css.Replace("</", "<\\/", StringComparison.Ordinal) + "</style>" + Document);
        }
    }

    /// <summary>Every child points back at its parent and its siblings.</summary>
    private static void Check(HtmlElement element, int depth)
    {
        if (depth > 300)
        {
            throw new InvalidOperationException("The tree is deeper than the nesting limit.");
        }

        HtmlNode? previous = null;
        for (HtmlNode? child = element.FirstChild; child is not null; child = child.NextSibling)
        {
            if (!ReferenceEquals(child.Parent, element) || !ReferenceEquals(child.PreviousSibling, previous))
            {
                throw new InvalidOperationException($"A child of <{element.Name}> is linked into the tree inconsistently.");
            }

            if (child is HtmlElement childElement)
            {
                Check(childElement, depth + 1);
            }

            previous = child;
        }

        if (!ReferenceEquals(element.LastChild, previous))
        {
            throw new InvalidOperationException($"The last child of <{element.Name}> is not its last in order.");
        }
    }
}
