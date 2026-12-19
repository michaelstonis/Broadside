using Broadside.Html.Parsing;
using Broadside.TestSupport;

namespace Broadside.Html.Tests;

/// <summary>Tests that measure allocations, one at a time after the parallel tests (issue #48).</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeavyTestCollection
{
    public const string Name = "Heavy";
}

/// <summary>The HTML tokenizer allocates nothing per token: tokens are ranges into the source (HTML Standard §13.2.5).</summary>
[Collection(HeavyTestCollection.Name)]
public sealed class HtmlAllocationTests
{
    [Fact]
    public void Tokenizing_allocates_nothing_per_token()
    {
        string html = string.Concat(Enumerable.Repeat("<tr class=row><td align=right>Item &amp; more</td><!-- c --><td>2</td></tr>\n", 2000));
        int tokens = 0;
        Action tokenize = () =>
        {
            var tokenizer = new HtmlTokenizer(html, html.Length);
            int count = 0;
            while (tokenizer.Next().Kind != HtmlTokenKind.EndOfFile)
            {
                count++;
            }

            tokens = count;
        };

        long allocated = Allocations.Measure(tokenize);

        Assert.Equal(20_000, tokens);
        Assert.True(allocated < 512, $"Tokenizing {tokens} tokens allocated {allocated} bytes; only the tokenizer itself may allocate.");
    }
}
