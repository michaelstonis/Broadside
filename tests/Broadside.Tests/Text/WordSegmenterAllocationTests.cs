using Broadside.Tests.Document;
using Broadside.TestSupport;
using Broadside.Text;

namespace Broadside.Tests.Text;

/// <summary>
/// Word segmentation allocates nothing per token (CLAUDE.md, "Code conventions", issue #856): finding the boundaries reads the text
/// in place, and tokenizing allocates the tokens' strings and nothing more. <c>WordSegmentationBenchmarks</c> in
/// <c>bench/Broadside.Benchmarks</c> is the measuring half.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class WordSegmenterAllocationTests
{
    private static readonly string Text = string.Concat(Enumerable.Repeat(
        "the quick brown fox's 3,141.59 e.g. snake_case αβγ צה\"ל ภาษาไทยง่าย 漢字テキストとひらがな \U0001F469‍\U0001F4BB \U0001F1EB\U0001F1F7 ",
        200));

    [Fact]
    public void Finding_every_boundary_of_ten_thousand_characters_allocates_nothing()
    {
        int words = 0;

        long allocated = Allocations.Measure(() =>
        {
            words = 0;
            for (int start = 0; start < Text.Length;)
            {
                start = WordSegmenter.NextBoundary(Text, start, tailorSouthEastAsian: true, out bool isWord);
                words += isWord ? 1 : 0;
            }
        });

        Assert.True(words > 2_000, $"Only {words} words.");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Tokenizing_allocates_the_token_strings_and_nothing_more()
    {
        var tokens = new List<IndexToken>(4_096);
        WordSegmenter.Tokenize(Text, 0, tokens);
        long strings = tokens.Sum(static token => StringBytes(token.Length));

        long allocated = Allocations.Measure(() =>
        {
            tokens.Clear();
            WordSegmenter.Tokenize(Text, 0, tokens);
        });

        Assert.Equal(strings, allocated);
    }

    /// <summary>The heap size of a string of <paramref name="length"/> UTF-16 code units on a 64-bit runtime.</summary>
    private static long StringBytes(int length) => (22 + (2L * length) + 7) & ~7L;
}
