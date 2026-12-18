using System.Text;
using Broadside.Forms;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>rich-text</c> target (issue #532): the rich text string parser the appearance of a rich text field is laid out from. The
/// input is decoded as UTF-8; what precedes its first <c>&lt;</c> is the default style string (<c>DS</c>), the rest the rich text
/// string (<c>RV</c>). Invariants: no exception; a result exactly when no error is reported; parsing is deterministic; no run is
/// empty; every size is positive and every size, shift and color component finite and in range; the flat text is no longer than the
/// markup and matches itself under the comparison a field's value is checked with.
/// </summary>
/// <remarks>ISO 32000-2 §12.7.4.3 (Table 228, <c>DS</c> and <c>RV</c>); PDF Reference 1.7 §8.6.2, Tables 8.72 to 8.74.</remarks>
internal static class RichTextTarget
{
    public static void Target(ReadOnlySpan<byte> data)
    {
        string text = Encoding.UTF8.GetString(data);
        int start = text.IndexOf('<', StringComparison.Ordinal);
        string defaultStyle = start < 0 ? text : text[..start];
        string markup = start < 0 ? string.Empty : text[start..];

        RichTextStyle style = RichTextStyle.Parse(defaultStyle);
        Check(style);
        if (!style.Equals(RichTextStyle.Parse(defaultStyle)) && !SameFamilies(style, RichTextStyle.Parse(defaultStyle)))
        {
            throw new InvalidOperationException("Parsing the same style twice gave different results.");
        }

        RichTextString? rich = RichTextString.Parse(markup, defaultStyle, out string? error);
        if ((rich is null) != (error is not null))
        {
            throw new InvalidOperationException("A rich text string must be null exactly when an error is reported.");
        }

        RichTextString? again = RichTextString.Parse(markup, defaultStyle, out string? errorAgain);
        if (error != errorAgain || rich?.PlainText != again?.PlainText || rich?.Paragraphs.Count != again?.Paragraphs.Count)
        {
            throw new InvalidOperationException("Parsing the same rich text string twice gave different results.");
        }

        if (rich is null)
        {
            return;
        }

        Check(rich.DefaultStyle);
        foreach (RichTextParagraph paragraph in rich.Paragraphs)
        {
            Check(paragraph.Style);
            foreach (RichTextRun run in paragraph.Runs)
            {
                if (run.Text.Length == 0)
                {
                    throw new InvalidOperationException("A run has no text.");
                }

                Check(run.Style);
            }
        }

        string plain = rich.PlainText;
        if (plain.Length > markup.Length)
        {
            throw new InvalidOperationException($"The flat text ({plain.Length} characters) is longer than the markup ({markup.Length}).");
        }

        if (!rich.Matches(plain))
        {
            throw new InvalidOperationException("The flat text does not match the string it was taken from.");
        }
    }

    private static bool SameFamilies(RichTextStyle left, RichTextStyle right) =>
        (left with { FontFamilies = null }).Equals(right with { FontFamilies = null })
        && (left.FontFamilies ?? []).SequenceEqual(right.FontFamilies ?? [], StringComparer.Ordinal);

    private static void Check(RichTextStyle style)
    {
        if (style.FontSize is { } size && !(size > 0 && double.IsFinite(size)))
        {
            throw new InvalidOperationException($"The font size {size} is not a positive finite number.");
        }

        if (style.BaselineShift is { } shift && !double.IsFinite(shift))
        {
            throw new InvalidOperationException($"The baseline shift {shift} is not finite.");
        }

        if (style.Color is { } color && !(color.Red is >= 0 and <= 1 && color.Green is >= 0 and <= 1 && color.Blue is >= 0 and <= 1))
        {
            throw new InvalidOperationException($"The color {color} has a component outside 0 to 1.");
        }

        if (style.FontWeight is { } weight && weight is < 1 or > 1000)
        {
            throw new InvalidOperationException($"The font weight {weight} is outside 1 to 1000.");
        }

        if (style.FontFamilies is { } families && (families.Count == 0 || families.Any(family => family.Length == 0)))
        {
            throw new InvalidOperationException("A font family list is empty or names an empty family.");
        }
    }
}
