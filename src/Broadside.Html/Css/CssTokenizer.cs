using System.Globalization;
using System.Text;

namespace Broadside.Html.Css;

/// <summary>The kinds of CSS token.</summary>
/// <remarks>CSS Syntax Module Level 3 §4 (tokenization).</remarks>
internal enum CssTokenKind : byte
{
    /// <summary>The end of the input.</summary>
    EndOfFile,

    /// <summary>An identifier.</summary>
    Ident,

    /// <summary>A function name with its opening parenthesis.</summary>
    Function,

    /// <summary>An at-keyword.</summary>
    AtKeyword,

    /// <summary>A hash (<c>#name</c>); <see cref="CssToken.IsIdHash"/> when it would be a valid identifier.</summary>
    Hash,

    /// <summary>A quoted string.</summary>
    String,

    /// <summary>A string that ended at a newline.</summary>
    BadString,

    /// <summary>An unquoted <c>url(...)</c>.</summary>
    Url,

    /// <summary>A malformed <c>url(...)</c>.</summary>
    BadUrl,

    /// <summary>A single code point that is no other token.</summary>
    Delim,

    /// <summary>A number.</summary>
    Number,

    /// <summary>A percentage.</summary>
    Percentage,

    /// <summary>A number with a unit.</summary>
    Dimension,

    /// <summary>White space.</summary>
    WhiteSpace,

    /// <summary><c>&lt;!--</c>.</summary>
    Cdo,

    /// <summary><c>--&gt;</c>.</summary>
    Cdc,

    /// <summary><c>:</c>.</summary>
    Colon,

    /// <summary><c>;</c>.</summary>
    Semicolon,

    /// <summary><c>,</c>.</summary>
    Comma,

    /// <summary><c>[</c>.</summary>
    OpenSquare,

    /// <summary><c>]</c>.</summary>
    CloseSquare,

    /// <summary><c>(</c>.</summary>
    OpenParen,

    /// <summary><c>)</c>.</summary>
    CloseParen,

    /// <summary><c>{</c>.</summary>
    OpenCurly,

    /// <summary><c>}</c>.</summary>
    CloseCurly,
}

/// <summary>A CSS token.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Value">The unescaped value of an identifier, function, at-keyword, hash, string or URL; the unit of a dimension; the code point of a delimiter.</param>
/// <param name="Number">The numeric value of a number, percentage or dimension.</param>
/// <param name="IsInteger">Whether a number was written as an integer.</param>
/// <param name="IsIdHash">Whether a hash is a valid identifier (an ID selector).</param>
internal readonly record struct CssToken(CssTokenKind Kind, string Value, double Number = 0, bool IsInteger = false, bool IsIdHash = false)
{
    /// <summary>Whether this is the delimiter <paramref name="c"/>.</summary>
    public bool IsDelim(char c) => Kind == CssTokenKind.Delim && Value.Length == 1 && Value[0] == c;

    /// <summary>Whether this is the identifier <paramref name="name"/>, ASCII case-insensitively.</summary>
    public bool IsIdent(string name) => Kind == CssTokenKind.Ident && string.Equals(Value, name, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public override string ToString() => Kind switch
    {
        CssTokenKind.Ident => Value,
        CssTokenKind.Function => Value + "(",
        CssTokenKind.AtKeyword => "@" + Value,
        CssTokenKind.Hash => "#" + Value,
        CssTokenKind.String => "\"" + Value + "\"",
        CssTokenKind.Url => "url(" + Value + ")",
        CssTokenKind.Delim => Value,
        CssTokenKind.Number => Number.ToString(CultureInfo.InvariantCulture),
        CssTokenKind.Percentage => Number.ToString(CultureInfo.InvariantCulture) + "%",
        CssTokenKind.Dimension => Number.ToString(CultureInfo.InvariantCulture) + Value,
        CssTokenKind.WhiteSpace => " ",
        CssTokenKind.Colon => ":",
        CssTokenKind.Semicolon => ";",
        CssTokenKind.Comma => ",",
        CssTokenKind.OpenSquare => "[",
        CssTokenKind.CloseSquare => "]",
        CssTokenKind.OpenParen => "(",
        CssTokenKind.CloseParen => ")",
        CssTokenKind.OpenCurly => "{",
        CssTokenKind.CloseCurly => "}",
        _ => string.Empty,
    };
}

/// <summary>
/// The CSS tokenizer: comments, white space, strings, numbers, percentages and dimensions, identifiers, functions, <c>url()</c>,
/// at-keywords, hashes, delimiters and punctuation, with escapes.
/// </summary>
/// <remarks>
/// CSS Syntax Module Level 3 §4.3 (tokenizer algorithms) and §3.3 (preprocessing: CR, FF and CR LF are newlines, U+0000 is U+FFFD).
/// Unicode-range tokens (§4.3.14) are not produced; <c>U+</c> reads as an identifier followed by a number.
/// </remarks>
internal sealed class CssTokenizer
{
    private readonly string _text;
    private int _position;

    /// <summary>Creates a tokenizer over <paramref name="text"/>.</summary>
    public CssTokenizer(string text)
    {
        _text = text;
    }

    /// <summary>Tokenizes all of <paramref name="text"/>, the end-of-file token excluded.</summary>
    public static List<CssToken> Tokenize(string text)
    {
        var tokenizer = new CssTokenizer(text);
        var tokens = new List<CssToken>();
        while (true)
        {
            CssToken token = tokenizer.Next();
            if (token.Kind == CssTokenKind.EndOfFile)
            {
                return tokens;
            }

            tokens.Add(token);
        }
    }

    private char Peek(int offset = 0)
    {
        int index = _position + offset;
        if (index >= _text.Length)
        {
            return '￿';
        }

        char c = _text[index];
        return c == '\0' ? '�' : c;
    }

    private bool AtEnd(int offset = 0) => _position + offset >= _text.Length;

    /// <summary>Consumes the next token (§4.3.1).</summary>
    public CssToken Next()
    {
        while (true)
        {
            if (AtEnd())
            {
                return new CssToken(CssTokenKind.EndOfFile, string.Empty);
            }

            // Comments (§4.3.2) are consumed and produce no token.
            if (Peek() == '/' && Peek(1) == '*')
            {
                int close = _text.IndexOf("*/", _position + 2, StringComparison.Ordinal);
                _position = close < 0 ? _text.Length : close + 2;
                continue;
            }

            break;
        }

        char c = Peek();
        if (IsWhiteSpace(c))
        {
            while (!AtEnd() && IsWhiteSpace(Peek()))
            {
                _position++;
            }

            return new CssToken(CssTokenKind.WhiteSpace, " ");
        }

        switch (c)
        {
            case '"':
            case '\'':
                _position++;
                return ConsumeString(c);
            case '#':
                if (IsNameCodePoint(Peek(1)) || IsValidEscape(Peek(1), Peek(2)))
                {
                    _position++;
                    bool id = WouldStartIdent(Peek(), Peek(1), Peek(2));
                    return new CssToken(CssTokenKind.Hash, ConsumeName(), IsIdHash: id);
                }

                _position++;
                return new CssToken(CssTokenKind.Delim, "#");
            case '(':
                _position++;
                return new CssToken(CssTokenKind.OpenParen, "(");
            case ')':
                _position++;
                return new CssToken(CssTokenKind.CloseParen, ")");
            case '[':
                _position++;
                return new CssToken(CssTokenKind.OpenSquare, "[");
            case ']':
                _position++;
                return new CssToken(CssTokenKind.CloseSquare, "]");
            case '{':
                _position++;
                return new CssToken(CssTokenKind.OpenCurly, "{");
            case '}':
                _position++;
                return new CssToken(CssTokenKind.CloseCurly, "}");
            case ',':
                _position++;
                return new CssToken(CssTokenKind.Comma, ",");
            case ':':
                _position++;
                return new CssToken(CssTokenKind.Colon, ":");
            case ';':
                _position++;
                return new CssToken(CssTokenKind.Semicolon, ";");
            case '+':
            case '.':
                if (WouldStartNumber(c, Peek(1), Peek(2)))
                {
                    return ConsumeNumeric();
                }

                _position++;
                return new CssToken(CssTokenKind.Delim, c.ToString());
            case '-':
                if (WouldStartNumber(c, Peek(1), Peek(2)))
                {
                    return ConsumeNumeric();
                }

                if (Peek(1) == '-' && Peek(2) == '>')
                {
                    _position += 3;
                    return new CssToken(CssTokenKind.Cdc, "-->");
                }

                if (WouldStartIdent(c, Peek(1), Peek(2)))
                {
                    return ConsumeIdentLike();
                }

                _position++;
                return new CssToken(CssTokenKind.Delim, "-");
            case '<':
                if (Peek(1) == '!' && Peek(2) == '-' && Peek(3) == '-')
                {
                    _position += 4;
                    return new CssToken(CssTokenKind.Cdo, "<!--");
                }

                _position++;
                return new CssToken(CssTokenKind.Delim, "<");
            case '@':
                if (WouldStartIdent(Peek(1), Peek(2), Peek(3)))
                {
                    _position++;
                    return new CssToken(CssTokenKind.AtKeyword, ConsumeName());
                }

                _position++;
                return new CssToken(CssTokenKind.Delim, "@");
            case '\\':
                if (IsValidEscape(c, Peek(1)))
                {
                    return ConsumeIdentLike();
                }

                _position++;
                return new CssToken(CssTokenKind.Delim, "\\");
        }

        if (char.IsAsciiDigit(c))
        {
            return ConsumeNumeric();
        }

        if (IsNameStartCodePoint(c))
        {
            return ConsumeIdentLike();
        }

        _position++;
        if (char.IsHighSurrogate(c) && !AtEnd() && char.IsLowSurrogate(_text[_position]))
        {
            _position++;
            return new CssToken(CssTokenKind.Delim, _text.Substring(_position - 2, 2));
        }

        return new CssToken(CssTokenKind.Delim, c.ToString());
    }

    private CssToken ConsumeString(char quote)
    {
        var builder = new StringBuilder();
        while (true)
        {
            if (AtEnd())
            {
                return new CssToken(CssTokenKind.String, builder.ToString());
            }

            char c = Peek();
            if (c == quote)
            {
                _position++;
                return new CssToken(CssTokenKind.String, builder.ToString());
            }

            if (c is '\n' or '\r' or '\f')
            {
                return new CssToken(CssTokenKind.BadString, builder.ToString());
            }

            if (c == '\\')
            {
                if (AtEnd(1))
                {
                    _position++;
                    continue;
                }

                if (Peek(1) is '\n' or '\r' or '\f')
                {
                    _position += Peek(1) == '\r' && Peek(2) == '\n' ? 3 : 2;
                    continue;
                }

                _position++;
                AppendEscape(builder);
                continue;
            }

            builder.Append(c);
            _position++;
        }
    }

    private CssToken ConsumeNumeric()
    {
        (double number, bool integer) = ConsumeNumber();
        if (WouldStartIdent(Peek(), Peek(1), Peek(2)))
        {
            return new CssToken(CssTokenKind.Dimension, ConsumeName(), number, integer);
        }

        if (Peek() == '%')
        {
            _position++;
            return new CssToken(CssTokenKind.Percentage, "%", number, integer);
        }

        return new CssToken(CssTokenKind.Number, string.Empty, number, integer);
    }

    private (double Number, bool Integer) ConsumeNumber()
    {
        int start = _position;
        bool integer = true;
        if (Peek() is '+' or '-')
        {
            _position++;
        }

        while (char.IsAsciiDigit(Peek()))
        {
            _position++;
        }

        if (Peek() == '.' && char.IsAsciiDigit(Peek(1)))
        {
            integer = false;
            _position += 2;
            while (char.IsAsciiDigit(Peek()))
            {
                _position++;
            }
        }

        if ((Peek() | 0x20) == 'e' && (char.IsAsciiDigit(Peek(1)) || (Peek(1) is '+' or '-' && char.IsAsciiDigit(Peek(2)))))
        {
            integer = false;
            _position += 2;
            while (char.IsAsciiDigit(Peek()))
            {
                _position++;
            }
        }

        double value = double.TryParse(_text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
        if (!double.IsFinite(value))
        {
            value = value > 0 ? double.MaxValue : double.MinValue;
        }

        return (value, integer);
    }

    private CssToken ConsumeIdentLike()
    {
        string name = ConsumeName();
        if (Peek() != '(')
        {
            return new CssToken(CssTokenKind.Ident, name);
        }

        _position++;
        if (string.Equals(name, "url", StringComparison.OrdinalIgnoreCase))
        {
            int look = _position;
            while (look < _text.Length && IsWhiteSpace(_text[look]))
            {
                look++;
            }

            if (look < _text.Length && _text[look] is '"' or '\'')
            {
                return new CssToken(CssTokenKind.Function, name);
            }

            return ConsumeUrl();
        }

        return new CssToken(CssTokenKind.Function, name);
    }

    private CssToken ConsumeUrl()
    {
        var builder = new StringBuilder();
        while (!AtEnd() && IsWhiteSpace(Peek()))
        {
            _position++;
        }

        while (true)
        {
            if (AtEnd())
            {
                return new CssToken(CssTokenKind.Url, builder.ToString());
            }

            char c = Peek();
            if (c == ')')
            {
                _position++;
                return new CssToken(CssTokenKind.Url, builder.ToString());
            }

            if (IsWhiteSpace(c))
            {
                while (!AtEnd() && IsWhiteSpace(Peek()))
                {
                    _position++;
                }

                if (AtEnd() || Peek() == ')')
                {
                    if (!AtEnd())
                    {
                        _position++;
                    }

                    return new CssToken(CssTokenKind.Url, builder.ToString());
                }

                ConsumeBadUrlRemnants();
                return new CssToken(CssTokenKind.BadUrl, string.Empty);
            }

            if (c is '"' or '\'' or '(' || (c < ' ' && c != '\t') || c == '\u007F')
            {
                ConsumeBadUrlRemnants();
                return new CssToken(CssTokenKind.BadUrl, string.Empty);
            }

            if (c == '\\')
            {
                if (IsValidEscape(c, Peek(1)))
                {
                    _position++;
                    AppendEscape(builder);
                    continue;
                }

                ConsumeBadUrlRemnants();
                return new CssToken(CssTokenKind.BadUrl, string.Empty);
            }

            builder.Append(c);
            _position++;
        }
    }

    private void ConsumeBadUrlRemnants()
    {
        while (!AtEnd())
        {
            char c = Peek();
            _position++;
            if (c == ')')
            {
                return;
            }

            if (c == '\\' && !AtEnd())
            {
                _position++;
            }
        }
    }

    private string ConsumeName()
    {
        var builder = new StringBuilder();
        while (!AtEnd())
        {
            char c = Peek();
            if (IsNameCodePoint(c))
            {
                builder.Append(c);
                _position++;
            }
            else if (IsValidEscape(c, Peek(1)))
            {
                _position++;
                AppendEscape(builder);
            }
            else
            {
                break;
            }
        }

        return builder.ToString();
    }

    /// <summary>Consumes an escaped code point after its backslash (§4.3.7).</summary>
    private void AppendEscape(StringBuilder builder)
    {
        if (AtEnd())
        {
            builder.Append('�');
            return;
        }

        char c = Peek();
        if (char.IsAsciiHexDigit(c))
        {
            int value = 0;
            int digits = 0;
            while (digits < 6 && char.IsAsciiHexDigit(Peek()))
            {
                value = (value * 16) + (Peek() <= '9' ? Peek() - '0' : (Peek() | 0x20) - 'a' + 10);
                _position++;
                digits++;
            }

            if (IsWhiteSpace(Peek()))
            {
                _position += Peek() == '\r' && Peek(1) == '\n' ? 2 : 1;
            }

            builder.Append(value == 0 || value > 0x10FFFF || (value >= 0xD800 && value <= 0xDFFF) ? "�" : char.ConvertFromUtf32(value));
            return;
        }

        builder.Append(c);
        _position++;
    }

    private static bool IsWhiteSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static bool IsNameStartCodePoint(char c) => char.IsAsciiLetter(c) || c == '_' || c >= '\u0080' && c != '￿';

    private static bool IsNameCodePoint(char c) => IsNameStartCodePoint(c) || char.IsAsciiDigit(c) || c == '-';

    private static bool IsValidEscape(char first, char second) => first == '\\' && second is not ('\n' or '\r' or '\f' or '￿');

    private static bool WouldStartIdent(char first, char second, char third) => first switch
    {
        '-' => IsNameStartCodePoint(second) || second == '-' || IsValidEscape(second, third),
        '\\' => IsValidEscape(first, second),
        _ => IsNameStartCodePoint(first),
    };

    private static bool WouldStartNumber(char first, char second, char third) => first switch
    {
        '+' or '-' => char.IsAsciiDigit(second) || (second == '.' && char.IsAsciiDigit(third)),
        '.' => char.IsAsciiDigit(second),
        _ => char.IsAsciiDigit(first),
    };
}
