using System.Text;
using Broadside.Layout.Flow;

namespace Broadside.Html.Parsing;

/// <summary>
/// Decodes character references in text and attribute values: named references from the HTML table (with their semicolon, and the
/// legacy few without one), and decimal and hexadecimal references, with the replacements the standard makes for zero, surrogates,
/// code points past U+10FFFF and the C1 controls of windows-1252.
/// </summary>
/// <remarks>HTML Standard §13.2.5.72 to §13.2.5.80 (character reference states) and §13.5 (named character references).</remarks>
internal static class HtmlCharacterReferences
{
    // The named references that the standard also recognizes without a semicolon and that templates use; the full legacy list is longer.
    private static readonly string[] Legacy = ["nbsp", "amp", "lt", "gt", "quot", "copy", "reg", "AMP", "LT", "GT", "QUOT", "COPY", "REG"];

    // §13.2.5.80: numeric references 0x80 to 0x9F name windows-1252 characters.
    private static readonly char[] C1 =
    [
        '€', '\u0081', '‚', 'ƒ', '„', '…', '†', '‡', 'ˆ', '‰', 'Š', '‹', 'Œ', '\u008D', 'Ž', '\u008F',
        '\u0090', '‘', '’', '“', '”', '•', '–', '—', '˜', '™', 'š', '›', 'œ', '\u009D', 'ž', 'Ÿ',
    ];

    /// <summary>Returns <paramref name="text"/> with its character references decoded.</summary>
    /// <param name="text">The raw text.</param>
    /// <param name="inAttribute">Whether the text is an attribute value: a named reference without its semicolon followed by '=' or an
    /// alphanumeric is then left as written (§13.2.5.73).</param>
    public static string Decode(ReadOnlySpan<char> text, bool inAttribute)
    {
        int first = text.IndexOf('&');
        if (first < 0)
        {
            return text.ToString();
        }

        var builder = new StringBuilder(text.Length);
        builder.Append(text[..first]);
        int index = first;
        while (index < text.Length)
        {
            char c = text[index];
            if (c != '&')
            {
                int next = text[index..].IndexOf('&');
                int end = next < 0 ? text.Length : index + next;
                builder.Append(text[index..end]);
                index = end;
                continue;
            }

            int consumed = Match(text, index, inAttribute, builder);
            if (consumed == 0)
            {
                builder.Append('&');
                index++;
            }
            else
            {
                index += consumed;
            }
        }

        return builder.ToString();
    }

    private static int Match(ReadOnlySpan<char> text, int start, bool inAttribute, StringBuilder builder)
    {
        int index = start + 1;
        if (index >= text.Length)
        {
            return 0;
        }

        if (text[index] == '#')
        {
            return MatchNumeric(text, start, builder);
        }

        int named = MarkdownEntities.Match(text, start, out string? replacement);
        if (named > 0)
        {
            builder.Append(replacement);
            return named;
        }

        foreach (string legacy in Legacy)
        {
            if (text[index..].StartsWith(legacy, StringComparison.Ordinal))
            {
                int after = index + legacy.Length;
                if (inAttribute && after < text.Length && (text[after] == '=' || char.IsAsciiLetterOrDigit(text[after])))
                {
                    return 0;
                }

                builder.Append(legacy.ToUpperInvariant() switch
                {
                    "NBSP" => ' ',
                    "AMP" => '&',
                    "LT" => '<',
                    "GT" => '>',
                    "QUOT" => '"',
                    "COPY" => '©',
                    _ => '®',
                });
                return legacy.Length + 1;
            }
        }

        return 0;
    }

    private static int MatchNumeric(ReadOnlySpan<char> text, int start, StringBuilder builder)
    {
        int index = start + 2;
        bool hex = index < text.Length && (text[index] | 0x20) == 'x';
        if (hex)
        {
            index++;
        }

        int digitsStart = index;
        long value = 0;
        while (index < text.Length && (hex ? char.IsAsciiHexDigit(text[index]) : char.IsAsciiDigit(text[index])))
        {
            if (value <= 0x10FFFF)
            {
                value = (value * (hex ? 16 : 10)) + HexValue(text[index]);
            }

            index++;
        }

        if (index == digitsStart)
        {
            // "&#" or "&#x" with no digits is not a reference (absence-of-digits-in-numeric-character-reference).
            return 0;
        }

        if (index < text.Length && text[index] == ';')
        {
            index++;
        }

        if (value == 0 || value > 0x10FFFF || (value >= 0xD800 && value <= 0xDFFF))
        {
            builder.Append('�');
        }
        else if (value is >= 0x80 and <= 0x9F)
        {
            builder.Append(C1[(int)value - 0x80]);
        }
        else
        {
            builder.Append(char.ConvertFromUtf32((int)value));
        }

        return index - start;
    }

    private static int HexValue(char c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
}
