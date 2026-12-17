using System.Globalization;
using System.Text;

namespace Broadside.Office;

/// <summary>What a cell's text was read as.</summary>
internal enum CellNumberKind
{
    /// <summary>A plain number.</summary>
    Number,

    /// <summary>A percentage; the value is the fraction (50% is 0.5).</summary>
    Percent,

    /// <summary>A currency amount; the symbol is kept for the number format.</summary>
    Currency,
}

/// <summary>A number read from a cell's whole text, with how to show it.</summary>
/// <param name="Value">The value.</param>
/// <param name="Kind">What the text was.</param>
/// <param name="Decimals">How many digits the text gave after the decimal separator.</param>
/// <param name="Symbol">The currency symbol, for <see cref="CellNumberKind.Currency"/>.</param>
/// <param name="SymbolAfter">Whether the currency symbol followed the number.</param>
internal readonly record struct CellNumber(double Value, CellNumberKind Kind, int Decimals, string? Symbol, bool SymbolAfter);

/// <summary>
/// Reads numbers, percentages and currency amounts from cell text (issue #674): the whole text must be one, in the conventions of the
/// document's language (decimal and group separators from a built-in table) or else the invariant culture's, with digit groups of three, no leading zeros (an identifier such as 007 stays
/// text) and at most 15 significant digits (what a double keeps; an account number stays text). Dates are not read.
/// </summary>
/// <remarks>ISO 32000-2 §14.9.2 (the language the culture comes from). Thread-safe once built.</remarks>
internal sealed class NumberDetector
{
    private const int MaxLength = 64;
    private const int MaxSignificantDigits = 15;
    private static readonly string[] Symbols = ["$", "€", "£", "¥"];
    private readonly NumberFormatInfo[] _formats;
    private readonly string[] _symbols;

    // Languages (primary subtags) that write a decimal comma, by how they group digits: with a period, or with a space.
    private static readonly HashSet<string> PeriodGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        "ca", "da", "de", "el", "es", "eu", "gl", "hr", "id", "is", "it", "nl", "pt", "ro", "sl", "sr", "tr", "vi",
    };

    private static readonly HashSet<string> SpaceGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        "be", "bg", "cs", "et", "fi", "fr", "hu", "kk", "lt", "lv", "nb", "nn", "no", "pl", "ru", "sk", "sv", "uk",
    };

    public NumberDetector(string? language)
    {
        NumberFormatInfo invariant = NumberFormatInfo.InvariantInfo;
        NumberFormatInfo? local = Conventions(language);
        _formats = local is null ? [invariant] : [local, invariant];
        _symbols = Symbols;
    }

    /// <summary>
    /// The decimal and group separators of a language, from a built-in table rather than the host's culture data, so the same file
    /// gives the same workbook on every machine (ADR 0021) and under invariant globalization; <see langword="null"/> when the language
    /// writes numbers as the invariant culture does.
    /// </summary>
    private static NumberFormatInfo? Conventions(string? language)
    {
        if (language is not { Length: >= 2 and <= 35 } || !language.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return null;
        }

        string[] subtags = language.Split('-');
        string primary = subtags[0];
        bool swiss = subtags.Skip(1).Any(static subtag => subtag.Equals("CH", StringComparison.OrdinalIgnoreCase) || subtag.Equals("LI", StringComparison.OrdinalIgnoreCase));
        (string Decimal, string Group)? separators = swiss && primary is "de" or "fr" or "it" ? (".", "'")
            : PeriodGroups.Contains(primary) ? (",", ".")
            : SpaceGroups.Contains(primary) ? (",", "\u00A0")
            : null;
        if (separators is not { } chosen)
        {
            return null;
        }

        var format = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        format.NumberDecimalSeparator = chosen.Decimal;
        format.NumberGroupSeparator = chosen.Group;
        return NumberFormatInfo.ReadOnly(format);
    }

    /// <summary>Reads <paramref name="text"/> as a number, a percentage or a currency amount.</summary>
    public bool TryRead(string text, out CellNumber number)
    {
        number = default;
        ReadOnlySpan<char> s = text.AsSpan().Trim();
        if (s.IsEmpty || s.Length > MaxLength)
        {
            return false;
        }

        bool negative = false;
        if (s.Length > 2 && s[0] == '(' && s[^1] == ')')
        {
            // Accounting negatives: (1,234.50).
            negative = true;
            s = s[1..^1].Trim();
        }

        CellNumberKind kind = CellNumberKind.Number;
        string? symbol = null;
        bool after = false;
        if (s.Length > 1 && s[^1] == '%')
        {
            kind = CellNumberKind.Percent;
            s = s[..^1].TrimEnd();
        }
        else
        {
            foreach (string candidate in _symbols)
            {
                if (s.Length > candidate.Length && s.EndsWith(candidate, StringComparison.Ordinal))
                {
                    (kind, symbol, after) = (CellNumberKind.Currency, candidate, true);
                    s = s[..^candidate.Length].TrimEnd();
                    break;
                }

                // A sign may come before the symbol: -$5.
                int start = s.Length > 0 && s[0] is '-' or '+' ? 1 : 0;
                if (s.Length > start + candidate.Length && s[start..].StartsWith(candidate, StringComparison.Ordinal))
                {
                    (kind, symbol) = (CellNumberKind.Currency, candidate);
                    s = start == 1 ? string.Concat(s[..1], s[(1 + candidate.Length)..].TrimStart()) : s[candidate.Length..].TrimStart();
                    break;
                }
            }
        }

        foreach (NumberFormatInfo format in _formats)
        {
            if (TryNumber(s, format, out double value, out int decimals))
            {
                if (negative)
                {
                    if (value < 0)
                    {
                        return false;
                    }

                    value = -value;
                }

                number = new CellNumber(kind == CellNumberKind.Percent ? value / 100 : value, kind, decimals, symbol, after);
                return true;
            }
        }

        return false;
    }

    private static bool TryNumber(ReadOnlySpan<char> s, NumberFormatInfo format, out double value, out int decimals)
    {
        value = 0;
        decimals = 0;
        var normalized = new StringBuilder(s.Length + 1);
        int index = 0;
        if (s.Length > 0 && (s[0] == '-' || s[0] == '+' || s.StartsWith(format.NegativeSign, StringComparison.Ordinal)))
        {
            bool minus = s[0] == '-' || (s[0] != '+' && s.StartsWith(format.NegativeSign, StringComparison.Ordinal));
            index = s[0] is '-' or '+' ? 1 : format.NegativeSign.Length;
            if (minus)
            {
                normalized.Append('-');
            }
        }

        string group = format.NumberGroupSeparator;
        string separator = format.NumberDecimalSeparator;
        bool spaceGroup = group is " " or " ";
        int digits = 0;
        int run = 0;
        int groups = 0;
        int integerDigits = 0;
        bool leadingZero = false;
        while (index < s.Length)
        {
            char c = s[index];
            if (char.IsAsciiDigit(c))
            {
                if (integerDigits == 0 && c == '0')
                {
                    leadingZero = true;
                }

                normalized.Append(c);
                run++;
                integerDigits++;
                index++;
                continue;
            }

            int groupLength = group.Length > 0 && s[index..].StartsWith(group, StringComparison.Ordinal) ? group.Length
                : (spaceGroup && c is ' ' or '\u00A0' or '\u202F') || (group == "'" && c == '\u2019') ? 1 : 0;
            if (groupLength > 0 && !s[index..].StartsWith(separator, StringComparison.Ordinal))
            {
                // The first group has one to three digits, each later one exactly three.
                if (run == 0 || run > 3 || (groups > 0 && run != 3))
                {
                    return false;
                }

                groups++;
                run = 0;
                index += groupLength;
                continue;
            }

            break;
        }

        if (integerDigits == 0 || (groups > 0 && run != 3) || (leadingZero && integerDigits > 1))
        {
            return false;
        }

        digits = integerDigits;
        if (index < s.Length)
        {
            if (!s[index..].StartsWith(separator, StringComparison.Ordinal))
            {
                return false;
            }

            index += separator.Length;
            normalized.Append('.');
            int start = index;
            while (index < s.Length && char.IsAsciiDigit(s[index]))
            {
                normalized.Append(s[index]);
                index++;
            }

            decimals = index - start;
            if (decimals == 0 || index != s.Length)
            {
                return false;
            }

            digits += decimals;
        }

        if (digits - (leadingZero ? 1 : 0) > MaxSignificantDigits)
        {
            return false;
        }

        return double.TryParse(normalized.ToString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}
