using System.Text;

namespace Broadside.Office;

/// <summary>Text made safe for XML 1.0: every character the <c>Char</c> production excludes is replaced with U+FFFD.</summary>
/// <remarks>
/// XML 1.0 §2.2 (<c>Char</c>: tab, line feed, carriage return, U+0020 to U+D7FF, U+E000 to U+FFFD, and supplementary characters as
/// surrogate pairs). Text extracted from an untrusted PDF can hold any UTF-16 unit (ISO 32000-2 §9.10), and an <c>XmlWriter</c> that
/// checks characters would throw on it.
/// </remarks>
internal static class XmlText
{
    /// <summary>Returns <paramref name="text"/> with every character XML cannot carry replaced, counting the replacements in <paramref name="replaced"/>.</summary>
    public static string Clean(string text, ref int replaced)
    {
        int first = FirstInvalid(text);
        if (first < 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        builder.Append(text, 0, first);
        for (int index = first; index < text.Length; index++)
        {
            char c = text[index];
            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                builder.Append(c).Append(text[index + 1]);
                index++;
            }
            else if (IsValid(c))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('�');
                replaced++;
            }
        }

        return builder.ToString();
    }

    private static int FirstInvalid(string text)
    {
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }
            else if (!IsValid(c))
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsValid(char c) =>
        c is '\t' or '\n' or '\r' || (c >= ' ' && c <= '퟿') || (c >= '' && c <= '�');
}
