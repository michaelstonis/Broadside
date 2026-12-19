using System.Buffers;

namespace Broadside.Html.Parsing;

/// <summary>The kinds of token the HTML tokenizer emits.</summary>
internal enum HtmlTokenKind : byte
{
    /// <summary>No token; the input is exhausted.</summary>
    EndOfFile,

    /// <summary>A run of character data (its character references not yet decoded).</summary>
    Text,

    /// <summary>A start tag, with attributes.</summary>
    StartTag,

    /// <summary>An end tag.</summary>
    EndTag,

    /// <summary>A comment, or a bogus comment (<c>&lt;?...&gt;</c>, <c>&lt;![CDATA[...]]&gt;</c>).</summary>
    Comment,

    /// <summary>A DOCTYPE.</summary>
    Doctype,
}

/// <summary>The content models the tokenizer reads text in.</summary>
/// <remarks>HTML Standard §13.2.5.1 to §13.2.5.5: the data, RCDATA, RAWTEXT, script data and PLAINTEXT states.</remarks>
internal enum HtmlContentModel : byte
{
    /// <summary>Markup: tags, comments, character references.</summary>
    Data,

    /// <summary>Text with character references, up to the appropriate end tag (<c>title</c>, <c>textarea</c>).</summary>
    RcData,

    /// <summary>Text as written, up to the appropriate end tag (<c>style</c>, <c>xmp</c>, <c>iframe</c>, <c>noembed</c>, <c>noframes</c>).</summary>
    RawText,

    /// <summary>The content of <c>script</c>, up to the appropriate end tag.</summary>
    ScriptData,

    /// <summary>Text as written, to the end of the input.</summary>
    PlainText,
}

/// <summary>
/// One token: its kind and the range of the source it covers (a tag's name, a text run, a comment's data). Tokens point into the
/// source; nothing is copied, so tokenizing allocates nothing per token.
/// </summary>
/// <param name="Kind">The kind.</param>
/// <param name="Start">Where the name or data starts in the source.</param>
/// <param name="Length">The length of the name or data.</param>
/// <param name="SelfClosing">Whether a tag ends in <c>/&gt;</c>.</param>
/// <param name="HasReferences">Whether a text run holds an ampersand, so it may need its character references decoded.</param>
/// <param name="AttributeCount">The number of attributes of a start tag, read with <see cref="HtmlTokenizer.GetAttribute"/>.</param>
/// <param name="Raw">Whether a text run is the content of a RAWTEXT, script data or PLAINTEXT element, where references are not decoded.</param>
internal readonly record struct HtmlToken(HtmlTokenKind Kind, int Start, int Length, bool SelfClosing, bool HasReferences, int AttributeCount, bool Raw);

/// <summary>An attribute of the last start tag: the ranges of its name and value in the source.</summary>
/// <param name="NameStart">Where the name starts.</param>
/// <param name="NameLength">The length of the name.</param>
/// <param name="ValueStart">Where the value starts.</param>
/// <param name="ValueLength">The length of the value; 0 for none.</param>
/// <param name="HasReferences">Whether the value holds an ampersand.</param>
internal readonly record struct HtmlAttributeRange(int NameStart, int NameLength, int ValueStart, int ValueLength, bool HasReferences);

/// <summary>
/// The HTML tokenizer: splits markup into text runs, tags with attributes, comments and DOCTYPEs. It switches to the RCDATA content model
/// after a <c>title</c> or <c>textarea</c> start tag, to RAWTEXT after <c>style</c>, <c>xmp</c>, <c>iframe</c>, <c>noembed</c> and
/// <c>noframes</c>, to script data after <c>script</c> and to PLAINTEXT after <c>plaintext</c>, as the tree builder would ask it to.
/// </summary>
/// <remarks>
/// HTML Standard §13.2.5 (tokenization): the data, RCDATA, RAWTEXT, script data and PLAINTEXT states, the tag, attribute, comment,
/// markup declaration and DOCTYPE states. Error recovery follows the standard where it changes the tree (an unterminated tag at the end
/// of the input is dropped, <c>&lt;/&gt;</c> is ignored, <c>&lt;?</c> and <c>&lt;!</c> markup that is neither a comment nor a DOCTYPE is a
/// bogus comment). Script data escapes (<c>&lt;!--</c> inside a script) are not tracked: a script ends at the first <c>&lt;/script</c>.
/// The tokenizer reads the source as it is and allocates nothing per token: scanning for the next tag uses <see cref="SearchValues{T}"/>,
/// and attribute ranges go to a buffer reused from tag to tag.
/// </remarks>
internal sealed class HtmlTokenizer
{
    private static readonly SearchValues<char> TagOrReference = SearchValues.Create("<&");
    private static readonly SearchValues<char> AttributeValueEnd = SearchValues.Create("\t\n\f\r >&");

    private readonly string _source;
    private readonly int _end;
    private int _position;
    private HtmlContentModel _model;
    private int _rawTagStart;
    private int _rawTagLength;
    private string? _rawTagName;
    private HtmlAttributeRange[] _attributes = new HtmlAttributeRange[8];

    /// <summary>Creates a tokenizer over <paramref name="source"/>, up to <paramref name="length"/> characters.</summary>
    public HtmlTokenizer(string source, int length)
    {
        _source = source;
        _end = Math.Min(length, source.Length);
    }

    /// <summary>
    /// Starts in <paramref name="model"/>, as if a start tag named <paramref name="lastStartTag"/> had just switched to it (null: no
    /// end tag is appropriate, so the text runs to the end). The html5lib tokenizer tests begin in a given state this way.
    /// </summary>
    internal void StartIn(HtmlContentModel model, string? lastStartTag)
    {
        _model = model;
        _rawTagName = lastStartTag ?? string.Empty;
    }

    /// <summary>Gets the source.</summary>
    public string Source => _source;

    /// <summary>Gets the attribute <paramref name="index"/> of the last start tag.</summary>
    public HtmlAttributeRange GetAttribute(int index) => _attributes[index];

    /// <summary>Reads the next token; <see cref="HtmlTokenKind.EndOfFile"/> at the end of the input.</summary>
    public HtmlToken Next()
    {
        while (_position < _end)
        {
            switch (_model)
            {
                case HtmlContentModel.PlainText:
                    {
                        int start = _position;
                        _position = _end;
                        return new HtmlToken(HtmlTokenKind.Text, start, _end - start, false, false, 0, true);
                    }

                case HtmlContentModel.RcData:
                case HtmlContentModel.RawText:
                case HtmlContentModel.ScriptData:
                    {
                        int start = _position;
                        int close = FindRawEnd(start);
                        bool rc = _model == HtmlContentModel.RcData;
                        _model = HtmlContentModel.Data;
                        _position = close;
                        if (close > start)
                        {
                            bool references = rc && _source.AsSpan(start, close - start).Contains('&');
                            return new HtmlToken(HtmlTokenKind.Text, start, close - start, false, references, 0, !rc);
                        }

                        continue;
                    }
            }

            if (_source[_position] != '<')
            {
                return ReadText();
            }

            if (TryReadMarkup(out HtmlToken token))
            {
                return token;
            }

            // A '<' that starts no tag is text: read it with the run that follows.
            return ReadText();
        }

        return default;
    }

    /// <summary>Reads character data up to the next '&lt;' that may start markup.</summary>
    private HtmlToken ReadText()
    {
        int start = _position;
        int scan = _position + (_source[_position] == '<' ? 1 : 0);
        bool references = false;
        while (scan < _end)
        {
            int found = _source.AsSpan(scan, _end - scan).IndexOfAny(TagOrReference);
            if (found < 0)
            {
                scan = _end;
                break;
            }

            scan += found;
            if (_source[scan] == '&')
            {
                references = true;
                scan++;
                continue;
            }

            if (StartsMarkup(scan))
            {
                break;
            }

            scan++;
        }

        _position = scan;
        return new HtmlToken(HtmlTokenKind.Text, start, scan - start, false, references, 0, false);
    }

    /// <summary>Whether the '&lt;' at <paramref name="index"/> opens a tag, an end tag, a comment, a DOCTYPE or a bogus comment.</summary>
    private bool StartsMarkup(int index)
    {
        if (index + 1 >= _end)
        {
            return false;
        }

        char next = _source[index + 1];
        return char.IsAsciiLetter(next) || next is '!' or '?' || (next == '/' && index + 2 < _end);
    }

    private bool TryReadMarkup(out HtmlToken token)
    {
        int at = _position;
        token = default;
        if (!StartsMarkup(at))
        {
            return false;
        }

        char next = _source[at + 1];
        if (char.IsAsciiLetter(next))
        {
            return TryReadTag(at + 1, end: false, out token);
        }

        if (next == '/')
        {
            char after = _source[at + 2];
            if (char.IsAsciiLetter(after))
            {
                return TryReadTag(at + 2, end: true, out token);
            }

            if (after == '>')
            {
                // "</>" is ignored (§13.2.5.7, missing-end-tag-name).
                _position = at + 3;
                token = new HtmlToken(HtmlTokenKind.Comment, at + 3, 0, false, false, 0, false);
                return true;
            }

            token = ReadBogusComment(at + 2);
            return true;
        }

        if (next == '?')
        {
            token = ReadBogusComment(at + 1);
            return true;
        }

        // '<!': a comment, a DOCTYPE, CDATA (a bogus comment in HTML content) or a bogus comment.
        ReadOnlySpan<char> rest = _source.AsSpan(at + 2, _end - at - 2);
        if (rest.StartsWith("--", StringComparison.Ordinal))
        {
            token = ReadComment(at + 4);
            return true;
        }

        if (rest.StartsWith("DOCTYPE", StringComparison.OrdinalIgnoreCase))
        {
            int close = _source.AsSpan(at + 9, _end - at - 9).IndexOf('>');
            int dataEnd = close < 0 ? _end : at + 9 + close;
            _position = close < 0 ? _end : dataEnd + 1;
            token = new HtmlToken(HtmlTokenKind.Doctype, at + 9, dataEnd - at - 9, false, false, 0, false);
            return true;
        }

        token = ReadBogusComment(at + 2);
        return true;
    }

    private HtmlToken ReadComment(int dataStart)
    {
        ReadOnlySpan<char> rest = _source.AsSpan(dataStart, _end - dataStart);

        // "<!-->" and "<!--->" close at once (abrupt-closing-of-empty-comment).
        if (rest.StartsWith('>'))
        {
            _position = dataStart + 1;
            return new HtmlToken(HtmlTokenKind.Comment, dataStart, 0, false, false, 0, false);
        }

        if (rest.StartsWith("->", StringComparison.Ordinal))
        {
            _position = dataStart + 2;
            return new HtmlToken(HtmlTokenKind.Comment, dataStart, 0, false, false, 0, false);
        }

        int index = 0;
        while (true)
        {
            int dashes = rest[index..].IndexOf("--", StringComparison.Ordinal);
            if (dashes < 0)
            {
                _position = _end;
                return new HtmlToken(HtmlTokenKind.Comment, dataStart, rest.Length, false, false, 0, false);
            }

            int close = index + dashes + 2;
            if (close < rest.Length && rest[close] == '>')
            {
                _position = dataStart + close + 1;
                return new HtmlToken(HtmlTokenKind.Comment, dataStart, index + dashes, false, false, 0, false);
            }

            if (close + 1 < rest.Length && rest[close] == '!' && rest[close + 1] == '>')
            {
                _position = dataStart + close + 2;
                return new HtmlToken(HtmlTokenKind.Comment, dataStart, index + dashes, false, false, 0, false);
            }

            index += dashes + 1;
        }
    }

    private HtmlToken ReadBogusComment(int dataStart)
    {
        int close = _source.AsSpan(dataStart, _end - dataStart).IndexOf('>');
        int dataEnd = close < 0 ? _end : dataStart + close;
        _position = close < 0 ? _end : dataEnd + 1;
        return new HtmlToken(HtmlTokenKind.Comment, dataStart, dataEnd - dataStart, false, false, 0, false);
    }

    private bool TryReadTag(int nameStart, bool end, out HtmlToken token)
    {
        token = default;
        int index = nameStart;
        while (index < _end && !IsTagNameEnd(_source[index]))
        {
            index++;
        }

        int nameLength = index - nameStart;
        int count = 0;
        bool selfClosing = false;
        while (true)
        {
            while (index < _end && (IsWhiteSpace(_source[index]) || _source[index] == '/'))
            {
                if (_source[index] == '/' && index + 1 < _end && _source[index + 1] == '>')
                {
                    selfClosing = true;
                }

                index++;
            }

            if (index >= _end)
            {
                // EOF in a tag: the tag is dropped (eof-in-tag).
                _position = _end;
                token = default;
                return true;
            }

            if (_source[index] == '>')
            {
                index++;
                break;
            }

            selfClosing = false;
            int attributeStart = index;
            index++;
            while (index < _end && !IsAttributeNameEnd(_source[index]))
            {
                index++;
            }

            int attributeNameLength = index - attributeStart;
            while (index < _end && IsWhiteSpace(_source[index]))
            {
                index++;
            }

            int valueStart = index;
            int valueLength = 0;
            bool valueReferences = false;
            if (index < _end && _source[index] == '=')
            {
                index++;
                while (index < _end && IsWhiteSpace(_source[index]))
                {
                    index++;
                }

                if (index < _end && _source[index] is '"' or '\'')
                {
                    char quote = _source[index];
                    int close = _source.AsSpan(index + 1, _end - index - 1).IndexOf(quote);
                    valueStart = index + 1;
                    if (close < 0)
                    {
                        _position = _end;
                        token = default;
                        return true;
                    }

                    valueLength = close;
                    valueReferences = _source.AsSpan(valueStart, valueLength).Contains('&');
                    index = valueStart + close + 1;
                }
                else
                {
                    valueStart = index;
                    while (index < _end)
                    {
                        int found = _source.AsSpan(index, _end - index).IndexOfAny(AttributeValueEnd);
                        if (found < 0)
                        {
                            index = _end;
                            break;
                        }

                        index += found;
                        if (_source[index] == '&')
                        {
                            valueReferences = true;
                            index++;
                            continue;
                        }

                        break;
                    }

                    valueLength = index - valueStart;
                }
            }
            else
            {
                valueStart = index;
            }

            if (!end)
            {
                if (count == _attributes.Length)
                {
                    Array.Resize(ref _attributes, _attributes.Length * 2);
                }

                _attributes[count++] = new HtmlAttributeRange(attributeStart, attributeNameLength, valueStart, valueLength, valueReferences);
            }
        }

        _position = index;
        if (end)
        {
            token = new HtmlToken(HtmlTokenKind.EndTag, nameStart, nameLength, selfClosing, false, 0, false);
            return true;
        }

        token = new HtmlToken(HtmlTokenKind.StartTag, nameStart, nameLength, selfClosing, false, count, false);
        HtmlContentModel model = ModelAfter(_source.AsSpan(nameStart, nameLength));
        if (model != HtmlContentModel.Data)
        {
            _model = model;
            _rawTagStart = nameStart;
            _rawTagLength = nameLength;
            _rawTagName = null;
        }

        return true;
    }

    /// <summary>The content model the tree builder switches to after a start tag named <paramref name="name"/> (HTML Standard §13.2.6.4.7).</summary>
    private static HtmlContentModel ModelAfter(ReadOnlySpan<char> name) => name.Length switch
    {
        3 when name.Equals("xmp", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RawText,
        5 when name.Equals("title", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RcData,
        5 when name.Equals("style", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RawText,
        6 when name.Equals("iframe", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RawText,
        6 when name.Equals("script", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.ScriptData,
        7 when name.Equals("noembed", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RawText,
        8 when name.Equals("textarea", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RcData,
        8 when name.Equals("noframes", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.RawText,
        9 when name.Equals("plaintext", StringComparison.OrdinalIgnoreCase) => HtmlContentModel.PlainText,
        _ => HtmlContentModel.Data,
    };

    /// <summary>Finds the "appropriate end tag" (<c>&lt;/name</c> then white space, '/' or '&gt;') that closes the raw element, or the end.</summary>
    private int FindRawEnd(int start)
    {
        ReadOnlySpan<char> name = _rawTagName is null ? _source.AsSpan(_rawTagStart, _rawTagLength) : _rawTagName;
        if (name.IsEmpty)
        {
            return _end;
        }

        int index = start;
        while (index < _end)
        {
            int found = _source.AsSpan(index, _end - index).IndexOf("</", StringComparison.Ordinal);
            if (found < 0)
            {
                return _end;
            }

            int at = index + found;
            int nameEnd = at + 2 + name.Length;
            if (nameEnd < _end
                && _source.AsSpan(at + 2, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase)
                && (IsWhiteSpace(_source[nameEnd]) || _source[nameEnd] is '/' or '>'))
            {
                return at;
            }

            index = at + 2;
        }

        return _end;
    }

    private static bool IsWhiteSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    private static bool IsTagNameEnd(char c) => IsWhiteSpace(c) || c is '/' or '>';

    private static bool IsAttributeNameEnd(char c) => IsWhiteSpace(c) || c is '/' or '>' or '=';
}
