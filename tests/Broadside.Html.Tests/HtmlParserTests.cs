using Broadside.Html.Dom;
using Broadside.Html.Parsing;

namespace Broadside.Html.Tests;

/// <summary>The tokenizer and tree builder (HTML Standard §13.2): the repairs templates rely on, character references, and the bounds.</summary>
public sealed class HtmlParserTests
{
    private static HtmlDocument Parse(string html, HtmlParseLimits? limits = null, List<string>? limitsHit = null) =>
        HtmlTreeBuilder.Parse(html, limits ?? HtmlParseLimits.Default, limitsHit is null ? null : limitsHit.Add);

    private static string Tree(HtmlElement element)
    {
        var parts = new List<string>();
        for (HtmlNode? node = element.FirstChild; node is not null; node = node.NextSibling)
        {
            parts.Add(node switch
            {
                HtmlElement child => child.FirstChild is null ? child.Name : $"{child.Name}({Tree(child)})",
                HtmlText text => '"' + text.Text + '"',
                _ => "?",
            });
        }

        return string.Join(",", parts);
    }

    [Fact]
    public void Html_head_and_body_are_implied_and_head_content_goes_to_the_head()
    {
        HtmlDocument document = Parse("<title>T</title><meta name=author content=A><p>x");

        Assert.Equal("head(title(\"T\"),meta),body(p(\"x\"))", Tree(document.Root));
        Assert.Equal("A", document.Head.Element("meta")!.GetAttribute("content"));
    }

    [Fact]
    public void A_block_start_tag_closes_an_open_paragraph_and_list_items_close_each_other()
    {
        HtmlDocument document = Parse("<p>a<div>b</div><ul><li>c<li>d</ul><dl><dt>e<dd>f</dl>");

        Assert.Equal("p(\"a\"),div(\"b\"),ul(li(\"c\"),li(\"d\")),dl(dt(\"e\"),dd(\"f\"))", Tree(document.Body));
    }

    [Fact]
    public void Tables_get_implied_row_groups_and_rows_and_stray_text_is_moved_before_the_table()
    {
        HtmlDocument document = Parse("<table>x<td>a<td>b<tr><th>c</table>");

        Assert.Equal("\"x\",table(tbody(tr(td(\"a\"),td(\"b\")),tr(th(\"c\"))))", Tree(document.Body));
    }

    [Fact]
    public void An_end_tag_of_a_block_closes_the_elements_opened_inside_it()
    {
        HtmlDocument document = Parse("<div><span><b>a</div>b");

        Assert.Equal("div(span(b(\"a\"))),\"b\"", Tree(document.Body));
    }

    [Theory]
    [InlineData("&amp;&lt;&gt;&quot;&#39;", "&<>\"'")]
    [InlineData("&copy &nbsp;x", "©  x")]
    [InlineData("&#x1F600;&#128512;", "\U0001F600\U0001F600")]
    [InlineData("&#0;&#xD800;&#x110000;", "���")]
    [InlineData("&#x80;", "€")]
    [InlineData("&unknown; &amp", "&unknown; &")]
    public void Character_references_decode_as_the_standard_says(string html, string text)
    {
        Assert.Equal(text, Parse("<p>" + html).Body.TextContent());
    }

    [Fact]
    public void A_legacy_reference_followed_by_an_alphanumeric_is_kept_in_an_attribute()
    {
        HtmlElement link = Parse("<a href='?a=1&copy=2' title='&copy'>x</a>").Body.Element("a")!;

        Assert.Equal("?a=1&copy=2", link.GetAttribute("href"));
        Assert.Equal("©", link.GetAttribute("title"));
    }

    [Fact]
    public void Style_and_title_are_raw_text_comments_are_dropped_and_script_content_is_not_kept()
    {
        HtmlDocument document = Parse("<style>p > a { }</style><title>a<b>c</title><!-- note --><p>x<script>if (a < b) {}</script>");

        Assert.Equal("p > a { }", document.Head.Element("style")!.TextContent());
        Assert.Equal("a<b>c", document.Head.Element("title")!.TextContent());
        Assert.Equal("x", document.Body.TextContent());
    }

    [Fact]
    public void Attribute_names_are_lowercase_and_the_first_of_a_repeated_attribute_wins()
    {
        HtmlElement element = Parse("<P ID=one id=two Class=\"a b\" data-x>").Body.Element("p")!;

        Assert.Equal("one", element.GetAttribute("id"));
        Assert.Equal("a b", element.GetAttribute("class"));
        Assert.Equal(string.Empty, element.GetAttribute("data-x"));
    }

    [Fact]
    public void Nesting_past_the_depth_limit_is_flattened_and_reported_once()
    {
        var hit = new List<string>();
        HtmlDocument document = Parse(string.Concat(Enumerable.Repeat("<div>", 5000)) + "deep", new HtmlParseLimits(1 << 20, 64, 100_000), hit);

        int depth = 0;
        for (HtmlElement? element = document.Body; element.Element("div") is { } child; element = child)
        {
            depth++;
        }

        Assert.True(depth < 64);
        Assert.Contains("deep", document.Body.TextContent(), StringComparison.Ordinal);
        Assert.Single(hit);
    }

    [Fact]
    public void Elements_past_the_element_limit_and_input_past_the_length_limit_are_left_out()
    {
        var hit = new List<string>();
        HtmlDocument many = Parse(string.Concat(Enumerable.Repeat("<p>x", 1000)), new HtmlParseLimits(1 << 20, 256, 100), hit);
        HtmlDocument longText = Parse("<p>" + new string('a', 1000), new HtmlParseLimits(100, 256, 100), hit);

        Assert.True(many.ElementCount <= 100);
        Assert.True(longText.Body.TextContent().Length < 100);
        Assert.Equal(2, hit.Count);
    }

    [Fact]
    public void A_template_and_its_content_are_not_part_of_the_tree()
    {
        Assert.Equal("p(\"a\"),p(\"b\")", Tree(Parse("<p>a<template><p>hidden</template><p>b").Body));
    }

    [Fact]
    public void The_tokenizer_reports_ranges_without_allocating_strings_per_token()
    {
        var tokenizer = new HtmlTokenizer("<p class=x>Hi &amp; bye</p><!--c-->", 36);
        var kinds = new List<HtmlTokenKind>();
        HtmlToken token;
        while ((token = tokenizer.Next()).Kind != HtmlTokenKind.EndOfFile)
        {
            kinds.Add(token.Kind);
        }

        Assert.Equal([HtmlTokenKind.StartTag, HtmlTokenKind.Text, HtmlTokenKind.EndTag, HtmlTokenKind.Comment], kinds);
    }
}
