namespace Broadside.Office.Tests;

/// <summary>Number detection for worksheet cells (issue #674): whole-text numbers in the document's conventions or the invariant culture's.</summary>
public sealed class NumberDetectorTests
{
    [Theory]
    [InlineData(null, "42", 42, "Number")]
    [InlineData(null, "-0.5", -0.5, "Number")]
    [InlineData(null, "1,234,567.25", 1234567.25, "Number")]
    [InlineData(null, "50 %", 0.5, "Percent")]
    [InlineData(null, "-$5", -5, "Currency")]
    [InlineData(null, "10 €", 10, "Currency")]
    [InlineData(null, "(1,000)", -1000, "Number")]
    [InlineData("de", "1.234,5", 1234.5, "Number")]
    [InlineData("fr-FR", "1 234,5", 1234.5, "Number")]
    [InlineData("fr", "1 234,5", 1234.5, "Number")]
    [InlineData("de-CH", "1'234.5", 1234.5, "Number")]
    [InlineData("de", "3.5", 3.5, "Number")]
    public void Reads_whole_text_numbers(string? language, string text, double value, string kind)
    {
        Assert.True(new NumberDetector(language).TryRead(text, out CellNumber number));
        Assert.Equal(value, number.Value, 9);
        Assert.Equal(kind, number.Kind.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("12 apples")]
    [InlineData("007")]
    [InlineData("1,2")]
    [InlineData("1,23,456")]
    [InlineData("1234567890123456")]
    [InlineData("2026-12-16")]
    [InlineData("=1+2")]
    [InlineData("1.")]
    [InlineData("-")]
    [InlineData("((1))")]
    [InlineData("(-1)")]
    public void Leaves_other_text_alone(string text) => Assert.False(new NumberDetector(null).TryRead(text, out _));
}
