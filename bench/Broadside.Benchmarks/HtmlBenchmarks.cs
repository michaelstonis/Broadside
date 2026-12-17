using System.Text;
using BenchmarkDotNet.Attributes;
using Broadside.Html;
using Broadside.Html.Css;
using Broadside.Html.Parsing;

namespace Broadside.Benchmarks;

/// <summary>
/// The HTML print-subset engine (issue #635) over an invoice template with 200 line items (about 2,500 tokens):
/// <see cref="Tokenize"/> walks every token, per token, and allocates nothing per token (tokens are ranges into the source; one call
/// allocates only the tokenizer); <see cref="Parse"/> builds the tree; <see cref="ParseStyleSheet"/> parses the template's style
/// sheet; <see cref="Convert"/> is the whole conversion to a laid-out document.
/// </summary>
[MemoryDiagnoser]
public class HtmlBenchmarks
{
    private const int Rows = 200;

    private string _html = "";
    private string _css = "";
    private int _tokens;

    [GlobalSetup]
    public void Setup()
    {
        (_html, _css) = Template(Rows);
        _tokens = CountTokens();
    }

    /// <summary>An invoice of <paramref name="rows"/> line items, and its style sheet.</summary>
    internal static (string Html, string Css) Template(int rows)
    {
        const string css = """
            @page { size: letter; margin: 0.75in; @bottom-center { content: "Page " counter(page) " of " counter(pages) } }
            :root { --accent: #1f4e79; }
            body { font: 10pt/1.4 Helvetica, Arial, sans-serif; color: #222; }
            h1 { color: var(--accent); font-size: 20pt; margin: 0 0 12pt; }
            table.items { width: 100%; border: 0.5pt solid #999; }
            table.items th { background-color: #e8eef4; text-align: left; }
            table.items td.amount, table.items th.amount { text-align: right; }
            tr:nth-child(even) td { background-color: #f7f7f7; }
            .totals p { text-align: right; margin: 2pt 0; }
            """;
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=en><head><title>Invoice 1042</title><style>").Append(css).Append("</style></head><body>");
        html.Append("<h1>Invoice 1042</h1><p>Billed to <strong>Example Co.</strong>, 1 Main Street &amp; Co.</p>");
        html.Append("<table class=items><thead><tr><th>Item</th><th class=amount>Qty</th><th class=amount>Price</th></tr></thead><tbody>");
        for (int i = 1; i <= rows; i++)
        {
            html.Append("<tr><td>Service item ").Append(i).Append(" <em>monthly</em></td><td class=amount>").Append(i % 7 + 1)
                .Append("</td><td class=amount>$").Append(i * 3).Append(".00</td></tr>");
        }

        html.Append("</tbody></table><div class=totals><p>Total: <b>$1,234.00</b></p></div></body></html>");
        return (html.ToString(), css);
    }

    /// <summary>Every token of the template, per token.</summary>
    [Benchmark]
    public int Tokenize()
    {
        var tokenizer = new HtmlTokenizer(_html, _html.Length);
        int length = 0;
        for (HtmlToken token = tokenizer.Next(); token.Kind != HtmlTokenKind.EndOfFile; token = tokenizer.Next())
        {
            length += token.Length + token.AttributeCount;
        }

        return length + _tokens;
    }

    /// <summary>The tree of the template.</summary>
    [Benchmark]
    public int Parse() => HtmlTreeBuilder.Parse(_html, HtmlParseLimits.Default).Root.Name.Length;

    /// <summary>The template's style sheet.</summary>
    [Benchmark]
    public int ParseStyleSheet()
    {
        var sheet = new CssStyleSheet();
        CssParser.ParseStyleSheet(_css, CssOrigin.Author, sheet, new CssParseContext());
        return sheet.StyleRules.Count;
    }

    /// <summary>The whole conversion: parse, cascade and lay out.</summary>
    [Benchmark]
    public int Convert()
    {
        using PdfDocument document = HtmlConverter.Create(_html);
        return document.Pages.Count;
    }

    private int CountTokens()
    {
        var tokenizer = new HtmlTokenizer(_html, _html.Length);
        int count = 0;
        while (tokenizer.Next().Kind != HtmlTokenKind.EndOfFile)
        {
            count++;
        }

        return count;
    }
}
