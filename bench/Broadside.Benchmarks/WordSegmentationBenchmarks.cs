using BenchmarkDotNet.Attributes;
using Broadside.Text;

namespace Broadside.Benchmarks;

/// <summary>
/// Word boundaries of UAX #29 for index text (issues #694, #856): about 5,000 UTF-16 code units of normalized page text in Latin,
/// Greek, Hebrew, Thai, Japanese and Chinese, with numbers, contractions, an emoji ZWJ sequence and flags. <see cref="Segment"/>
/// finds every boundary and must allocate nothing (<c>Allocated</c> = <c>-</c>); <see cref="Tokenize"/> adds the tokens to a
/// reused list, allocating their strings and nothing more.
/// </summary>
[MemoryDiagnoser]
public class WordSegmentationBenchmarks
{
    private const string Sample =
        "the quick brown fox's 3,141.59 e.g. snake_case x-ray αβγ δέλτα צה\"ל ג'ירפה ภาษาไทยง่าย "
        + "漢字テキストとひらがな pdf 2.0 \U0001F469‍\U0001F4BB \U0001F1EB\U0001F1F7 can't won't (note) ";

    private readonly List<IndexToken> _tokens = [];
    private string _text = "";

    [GlobalSetup]
    public void Setup()
    {
        _text = string.Concat(Enumerable.Repeat(Sample, 40));
        _ = Segment();
        _ = Tokenize();
    }

    /// <summary>Every boundary of the text, with the index tailoring; returns the number of word segments.</summary>
    [Benchmark]
    public int Segment()
    {
        int words = 0;
        for (int start = 0; start < _text.Length;)
        {
            start = WordSegmenter.NextBoundary(_text, start, tailorSouthEastAsian: true, out bool isWord);
            words += isWord ? 1 : 0;
        }

        return words;
    }

    /// <summary>The index tokens of the text, into a reused list.</summary>
    [Benchmark]
    public int Tokenize()
    {
        _tokens.Clear();
        WordSegmenter.Tokenize(_text, 0, _tokens);
        return _tokens.Count;
    }
}
