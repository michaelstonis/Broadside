using System.Globalization;
using System.Xml;
using Broadside.Annotations;
using Broadside.Fonts;
using Broadside.Graphics;
using Broadside.Images;
using Broadside.Layout;
using Broadside.Text;

namespace Broadside.Office;

/// <summary>
/// Writes a layout tree as a Word document (issue #674): headings as heading styles, paragraphs, lists as numbered or bulleted lists,
/// tables as tables with their spans and header rows, figures as inline pictures, links as hyperlinks, and runs with the font family,
/// size, bold and italic of their glyphs.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4 (the structure types the node kinds stand for), §14.8.2.5.1 (reading order), §9.8 (font descriptors), §12.6.4.8
/// (URI actions), §14.9.2 and §14.9.3 (languages and alternate descriptions); ISO/IEC 29500-1 §17 (WordprocessingML) and §20
/// (DrawingML pictures). Reads only the public tree: the nodes, the glyphs and words of their pages' text, and the pages' images.
/// </para>
/// <para>
/// Bounded (ADR 0021): nesting past <see cref="MaxDepth"/> is written as plain paragraphs, list levels past Word's nine share the last,
/// tables wider than Word's <see cref="MaxTableColumns"/> columns are written as paragraphs, and images stop at
/// <see cref="MaxImageBytes"/>. Not thread-safe: one instance per export.
/// </para>
/// </remarks>
internal sealed class DocxWriter
{
    public const int MaxDepth = 64;
    public const int MaxListLevel = 8;
    public const int MaxTableColumns = 63;
    public const long MaxImageBytes = 256L * 1024 * 1024;

    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string Pic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string R = OpcPackage.DocumentRelationshipsNamespace;

    // EMUs per point (ISO/IEC 29500-1 §20.1.2.1: 12,700 a point) and the largest picture: 6.5 by 9 inches, a letter page's text area.
    private const long EmuPerPoint = 12_700;
    private const long MaxPictureWidth = 5_943_600;
    private const long MaxPictureHeight = 8_229_600;

    /// <summary>The list formats, one abstract numbering each, in <c>abstractNumId</c> order.</summary>
    private static readonly (string Format, string Text)[] ListFormats =
    [
        ("bullet", "•"), ("bullet", "◦"), ("bullet", "▪"), ("decimal", "%"), ("upperRoman", "%"), ("lowerRoman", "%"),
        ("upperLetter", "%"), ("lowerLetter", "%"),
    ];

    private readonly DocxSaveOptions _options;
    private readonly ExportReport _report;
    private readonly List<(string Id, string Type, string Target, bool External)> _relationships = [];
    private readonly Dictionary<string, string> _linkIds = new(StringComparer.Ordinal);
    private readonly List<(string Part, ReadOnlyMemory<byte> Data)> _media = [];
    private readonly Dictionary<object, string> _imageIds = [];
    private readonly List<(int NumId, int AbstractId, int Level)> _numbers = [];
    private readonly HashSet<LayoutTable> _consumedParts = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LayoutPage, IReadOnlyList<ExtractedImage>> _pageImages = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PdfFont, (string? Family, bool Bold, bool Italic)> _fonts = new(ReferenceEqualityComparer.Instance);
    private XmlWriter _w = null!;
    private long _imageBytes;
    private int _drawings;
    private int _lastPage = -1;
    private int _cellDepth;
    private int _listLevel = -1;
    private int _replaced;
    private bool _lastWasParagraph;

    // The list item being written: its level, the numbering its first paragraph takes (0 for none, -1 once used), and its label
    // text when the list is not numbered, which leads its first paragraph.
    private bool _inItem;
    private int _itemLevel;
    private int _pendingNumber;
    private List<Segment>? _carry;

    public DocxWriter(DocxSaveOptions options, ExportReport report)
    {
        _options = options;
        _report = report;
        _relationships.Add(("rId1", R + "/styles", "styles.xml", false));
        _relationships.Add(("rId2", R + "/numbering", "numbering.xml", false));
    }

    /// <summary>A range of a page's glyphs in a paragraph, and the URI of the link it is in.</summary>
    private readonly record struct Segment(LayoutPage Page, int Start, int Count, string? Uri);

    /// <summary>How a run of text is shown.</summary>
    private readonly record struct RunFormat(string? Family, int HalfPoints, bool Bold, bool Italic, string? Uri);

    public void Write(LayoutTree tree, Stream stream)
    {
        using (var package = new OpcPackage(stream))
        {
            package.WriteContentTypes(
                [("rels", "application/vnd.openxmlformats-package.relationships+xml"), ("xml", "application/xml"), ("jpeg", "image/jpeg")],
                [
                    ("word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"),
                    ("word/styles.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"),
                    ("word/numbering.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml"),
                ]);
            package.WriteRelationships("_rels/.rels", [("rId1", R + "/officeDocument", "word/document.xml", false)]);
            package.WriteXml("word/document.xml", writer =>
            {
                _w = writer;
                Document(tree);
            });
            package.WriteRelationships("word/_rels/document.xml.rels", _relationships);
            package.WriteXml("word/styles.xml", Styles);
            package.WriteXml("word/numbering.xml", Numbering);
            foreach ((string part, ReadOnlyMemory<byte> data) in _media)
            {
                package.WriteBinary(part, data.Span);
            }
        }

        if (_replaced > 0)
        {
            _report.Add(OfficeDiagnostics.CharacterReplaced, "characters XML cannot carry replaced with U+FFFD", -1, _replaced);
        }
    }

    // ---- Blocks ---------------------------------------------------------------------------------------------------------------

    private void Document(LayoutTree tree)
    {
        _w.WriteStartElement("w", "document", W);
        _w.WriteAttributeString("xmlns", "r", null, R);
        _w.WriteAttributeString("xmlns", "wp", null, Wp);
        _w.WriteAttributeString("xmlns", "a", null, A);
        _w.WriteAttributeString("xmlns", "pic", null, Pic);
        _w.WriteStartElement("body", W);
        Flow(tree.Root, null, 0);
        if (!_lastWasParagraph)
        {
            EmptyParagraph();
        }

        _w.WriteEndElement();
        _w.WriteEndElement();
    }

    /// <summary>
    /// Writes a node's content: runs of its own glyphs and inline children as paragraphs in <paramref name="style"/>, block children
    /// as what they are, in reading order.
    /// </summary>
    private void Flow(LayoutNode node, string? style, int depth)
    {
        if (depth > MaxDepth)
        {
            Flattened(node);
            return;
        }

        var segments = new List<Segment>();
        foreach (Item item in Items(node))
        {
            if (item.Child is not { } child)
            {
                segments.Add(new Segment(item.Page!, item.Start, item.Count, null));
            }
            else if (IsInline(child, node))
            {
                Inline(child, segments, null, depth + 1);
            }
            else
            {
                Paragraph(segments, style);
                segments.Clear();
                Block(child, style, depth + 1);
            }
        }

        Paragraph(segments, style);
    }

    private static bool IsInline(LayoutNode child, LayoutNode parent) => child.Kind switch
    {
        LayoutNodeKind.Span or LayoutNodeKind.Link or LayoutNodeKind.Label => true,
        LayoutNodeKind.Note => parent.Kind is LayoutNodeKind.Paragraph or LayoutNodeKind.Heading or LayoutNodeKind.Span or LayoutNodeKind.Link
            or LayoutNodeKind.Caption or LayoutNodeKind.Label or LayoutNodeKind.TableCell,
        _ => false,
    };

    private void Block(LayoutNode node, string? style, int depth)
    {
        if (depth > MaxDepth)
        {
            Flattened(node);
            return;
        }

        switch (node)
        {
            case LayoutHeading heading:
                Flow(heading, heading.Level <= 0 ? "Title" : "Heading" + Math.Min(heading.Level, 6).ToString(CultureInfo.InvariantCulture), depth);
                break;
            case LayoutTable table:
                Table(table, depth);
                break;
            case LayoutList list:
                List(list, list.Numbering, depth);
                break;
            case LayoutFigure or { Kind: LayoutNodeKind.Figure }:
                Figure(node, depth);
                break;
            case { Kind: LayoutNodeKind.List }:
                List(node, "None", depth);
                break;
            case { Kind: LayoutNodeKind.ListItem }:
                ListItem(node, 0, Math.Clamp(_listLevel, 0, MaxListLevel), depth);
                break;
            case { Kind: LayoutNodeKind.Caption }:
                Flow(node, "Caption", depth);
                break;
            case { Kind: LayoutNodeKind.Paragraph }:
                Flow(node, null, depth);
                break;
            default:
                // Sections, notes, list bodies, and table parts out of place: their content in the current style.
                Flow(node, style, depth);
                break;
        }
    }

    /// <summary>Writes a node nested past <see cref="MaxDepth"/> as its text, a paragraph per line.</summary>
    private void Flattened(LayoutNode node)
    {
        _report.Add(OfficeDiagnostics.LimitExceeded, "nodes nested too deeply written as plain paragraphs", ExportReport.PageOf(node));
        foreach (string line in node.Text.Split('\n'))
        {
            if (line.Length > 0)
            {
                PlainParagraph(line, null);
            }
        }
    }

    private void List(LayoutNode list, string numbering, int depth)
    {
        int abstractId = numbering switch
        {
            "Unordered" or "Disc" => 0,
            "Circle" => 1,
            "Square" => 2,
            "Ordered" or "Decimal" => 3,
            "UpperRoman" => 4,
            "LowerRoman" => 5,
            "UpperAlpha" => 6,
            "LowerAlpha" => 7,
            _ => -1,
        };

        _listLevel++;
        int level = Math.Min(_listLevel, MaxListLevel);
        int numId = 0;
        if (abstractId >= 0)
        {
            numId = _numbers.Count + 1;
            _numbers.Add((numId, abstractId, level));
        }

        foreach (LayoutNode child in list.Children)
        {
            if (child.Kind == LayoutNodeKind.ListItem)
            {
                ListItem(child, numId, level, depth + 1);
            }
            else
            {
                Block(child, null, depth + 1);
            }
        }

        _listLevel--;
    }

    private void ListItem(LayoutNode item, int numId, int level, int depth)
    {
        (bool inItem, int itemLevel, int pending, List<Segment>? carry) = (_inItem, _itemLevel, _pendingNumber, _carry);
        (_inItem, _itemLevel, _pendingNumber, _carry) = (true, level, numId, []);
        foreach (Item entry in Items(item))
        {
            if (entry.Child is not { } child)
            {
                _carry.Add(new Segment(entry.Page!, entry.Start, entry.Count, null));
            }
            else if (child.Kind == LayoutNodeKind.Label)
            {
                // A numbered list's label is the number Word writes; an unnumbered list keeps its label as text.
                if (numId == 0)
                {
                    Inline(child, _carry, null, depth + 1);
                }
            }
            else if (IsInline(child, item))
            {
                Inline(child, _carry, null, depth + 1);
            }
            else
            {
                Block(child, null, depth + 1);
            }
        }

        if (_carry.Count > 0)
        {
            Paragraph([], null);
        }

        (_inItem, _itemLevel, _pendingNumber, _carry) = (inItem, itemLevel, pending, carry);
    }

    // ---- Paragraphs and runs --------------------------------------------------------------------------------------------------

    /// <summary>Writes the segments, after any carried label text, as one paragraph; nothing when they hold no word.</summary>
    private void Paragraph(List<Segment> segments, string? style)
    {
        if (_carry is { Count: > 0 })
        {
            segments = [.. _carry, .. segments];
            _carry.Clear();
        }

        List<(string Text, RunFormat Format)> runs = Runs(segments);
        if (runs.Count == 0)
        {
            return;
        }

        BreakBefore(segments[0].Page.PageIndex);
        _w.WriteStartElement("p", W);
        ParagraphProperties(style);
        string? language = Language(segments);
        int index = 0;
        while (index < runs.Count)
        {
            string? uri = runs[index].Format.Uri;
            if (uri is not null)
            {
                _w.WriteStartElement("hyperlink", W);
                _w.WriteAttributeString("id", R, LinkId(uri));
            }

            do
            {
                Run(runs[index].Text, runs[index].Format, language);
                index++;
            }
            while (index < runs.Count && uri is not null && string.Equals(runs[index].Format.Uri, uri, StringComparison.Ordinal));

            if (uri is not null)
            {
                _w.WriteEndElement();
            }
        }

        _w.WriteEndElement();
        _lastWasParagraph = true;
    }

    private void ParagraphProperties(string? style)
    {
        string? listStyle = style is null && _inItem ? "ListParagraph" : null;
        if ((style ?? listStyle) is not { } styleId)
        {
            return;
        }

        _w.WriteStartElement("pPr", W);
        Value("pStyle", styleId);
        if (listStyle is not null)
        {
            if (_pendingNumber > 0)
            {
                _w.WriteStartElement("numPr", W);
                Value("ilvl", _itemLevel.ToString(CultureInfo.InvariantCulture));
                Value("numId", _pendingNumber.ToString(CultureInfo.InvariantCulture));
                _w.WriteEndElement();
                _pendingNumber = -1;
            }
            else
            {
                _w.WriteStartElement("ind", W);
                _w.WriteAttributeString("left", W, (720 * (_itemLevel + 1)).ToString(CultureInfo.InvariantCulture));
                _w.WriteEndElement();
            }
        }

        _w.WriteEndElement();
    }

    private void Run(string text, RunFormat format, string? language)
    {
        _w.WriteStartElement("r", W);
        _w.WriteStartElement("rPr", W);
        if (format.Uri is not null)
        {
            Value("rStyle", "Hyperlink");
        }

        if (format.Family is { } family)
        {
            _w.WriteStartElement("rFonts", W);
            foreach (string slot in (ReadOnlySpan<string>)["ascii", "hAnsi", "eastAsia", "cs"])
            {
                _w.WriteAttributeString(slot, W, family);
            }

            _w.WriteEndElement();
        }

        if (format.Bold)
        {
            _w.WriteElementString("b", W, string.Empty);
        }

        if (format.Italic)
        {
            _w.WriteElementString("i", W, string.Empty);
        }

        if (format.HalfPoints > 0)
        {
            Value("sz", format.HalfPoints.ToString(CultureInfo.InvariantCulture));
            Value("szCs", format.HalfPoints.ToString(CultureInfo.InvariantCulture));
        }

        if (language is not null)
        {
            Value("lang", language);
        }

        _w.WriteEndElement();
        Text(text);
        _w.WriteEndElement();
    }

    private void Text(string text)
    {
        _w.WriteStartElement("t", W);
        _w.WriteAttributeString("xml", "space", null, "preserve");
        _w.WriteString(XmlText.Clean(text, ref _replaced));
        _w.WriteEndElement();
    }

    private void PlainParagraph(string text, string? style)
    {
        _w.WriteStartElement("p", W);
        ParagraphProperties(style);
        _w.WriteStartElement("r", W);
        Text(text);
        _w.WriteEndElement();
        _w.WriteEndElement();
        _lastWasParagraph = true;
    }

    private void EmptyParagraph()
    {
        _w.WriteElementString("p", W, string.Empty);
        _lastWasParagraph = true;
    }

    private void BreakBefore(int page)
    {
        if (!_options.PageBreaks || _cellDepth > 0)
        {
            return;
        }

        if (_lastPage >= 0 && page > _lastPage)
        {
            _w.WriteStartElement("p", W);
            _w.WriteStartElement("r", W);
            _w.WriteStartElement("br", W);
            _w.WriteAttributeString("type", W, "page");
            _w.WriteEndElement();
            _w.WriteEndElement();
            _w.WriteEndElement();
        }

        _lastPage = Math.Max(_lastPage, page);
    }

    private void Value(string element, string value)
    {
        _w.WriteStartElement(element, W);
        _w.WriteAttributeString("val", W, value);
        _w.WriteEndElement();
    }

    /// <summary>Adds an inline node's glyphs to <paramref name="segments"/>, its descendants flattened, with the URI of the innermost link.</summary>
    private void Inline(LayoutNode node, List<Segment> segments, string? uri, int depth)
    {
        string? target = node.Kind == LayoutNodeKind.Link ? LinkUri(node) ?? uri : uri;
        if (depth > MaxDepth)
        {
            foreach (LayoutExtent extent in node.Extents)
            {
                segments.Add(new Segment(extent.Page, extent.GlyphStart, extent.GlyphCount, target));
            }

            return;
        }

        foreach (Item item in Items(node))
        {
            if (item.Child is not { } child)
            {
                segments.Add(new Segment(item.Page!, item.Start, item.Count, target));
            }
            else
            {
                if (child.Kind == LayoutNodeKind.Figure && _options.IncludeImages)
                {
                    _report.Add(OfficeDiagnostics.FigureNotExported, "figures inside text written as their text", ExportReport.PageOf(child));
                }

                Inline(child, segments, target, depth + 1);
            }
        }
    }

    /// <summary>The words of the segments as runs, words of one format and link joined, a space between words.</summary>
    private List<(string Text, RunFormat Format)> Runs(List<Segment> segments)
    {
        var runs = new List<(string Text, RunFormat Format)>();
        LayoutPage? lastPage = null;
        int lastWord = -1;
        foreach (Segment segment in segments)
        {
            if (segment.Count <= 0)
            {
                continue;
            }

            TextPage page = segment.Page.Text;
            IReadOnlyList<TextWord> words = page.Words;
            IReadOnlyList<TextGlyph> glyphs = page.Glyphs;
            int end = Math.Min(segment.Start + segment.Count, glyphs.Count);
            for (int index = FirstWord(words, segment.Start); index < words.Count && words[index].GlyphStart < end; index++)
            {
                TextWord word = words[index];
                int first = Math.Max(word.GlyphStart, segment.Start);
                int last = Math.Min(word.GlyphStart + word.GlyphCount, end) - 1;
                if (last < first || (glyphs[first].Flags & TextGlyphFlags.Artifact) != 0)
                {
                    continue;
                }

                string text;
                if (first == word.GlyphStart && last == word.GlyphStart + word.GlyphCount - 1)
                {
                    text = page.GetWordText(word).ToString();
                }
                else
                {
                    int from = glyphs[first].TextStart;
                    int to = glyphs[last].TextStart + glyphs[last].TextLength;
                    text = to > from && to <= page.Text.Length ? page.Text[from..to] : string.Empty;
                }

                if (text.Length == 0)
                {
                    continue;
                }

                // A word split between two segments (part of it in a link) is joined back without a space.
                bool joined = ReferenceEquals(lastPage, segment.Page) && lastWord == index;
                if (runs.Count > 0 && !joined)
                {
                    text = " " + text;
                }

                RunFormat format = Format(glyphs[first], segment.Uri);
                if (runs.Count > 0 && runs[^1].Format == format)
                {
                    runs[^1] = (runs[^1].Text + text, format);
                }
                else
                {
                    runs.Add((text, format));
                }

                lastPage = segment.Page;
                lastWord = index;
            }
        }

        return runs;
    }

    /// <summary>The index of the first word that ends after glyph <paramref name="glyph"/>: words are in glyph order.</summary>
    private static int FirstWord(IReadOnlyList<TextWord> words, int glyph)
    {
        int low = 0;
        int high = words.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (words[middle].GlyphStart + words[middle].GlyphCount <= glyph)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private RunFormat Format(in TextGlyph glyph, string? uri)
    {
        if (!_fonts.TryGetValue(glyph.Font, out (string? Family, bool Bold, bool Italic) font))
        {
            font = FontOf(glyph.Font);
            _fonts.Add(glyph.Font, font);
        }

        // The size the glyph shows at: the length of the text rendering matrix's vertical axis (§9.4.4), else the font size.
        Matrix m = glyph.TextRenderingMatrix;
        double size = Math.Sqrt((m.C * m.C) + (m.D * m.D));
        if (!double.IsFinite(size) || size < 0.5)
        {
            size = Math.Abs(glyph.FontSize);
        }

        int halfPoints = double.IsFinite(size) ? (int)Math.Clamp(Math.Round(size * 2), 2, 3276) : 0;
        return new RunFormat(font.Family, halfPoints, font.Bold, font.Italic, uri);
    }

    /// <summary>
    /// A font's family, without a subset prefix (<c>ABCDEF+Calibri</c> is <c>Calibri</c>) or a style suffix, and its emphasis: bold when
    /// its descriptor forces bold or gives a weight of 600 or more, or its name says so; italic when the descriptor has the italic flag
    /// or a non-zero italic angle, or its name says so.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.6.4 (subset tags), §9.8.1 (Table 120, <c>FontFamily</c>, <c>FontWeight</c>, <c>ItalicAngle</c>) and §9.8.2 (Table 121).</remarks>
    internal static (string? Family, bool Bold, bool Italic) FontOf(PdfFont font)
    {
        bool bold = false;
        bool italic = false;
        string? family = null;
        if (font.Descriptor is { } descriptor)
        {
            PdfFontFlags flags = descriptor.Flags;
            bold = (flags & PdfFontFlags.ForceBold) != 0 || descriptor.FontWeight >= 600;
            italic = (flags & PdfFontFlags.Italic) != 0 || Math.Abs(descriptor.ItalicAngle) >= 1;
            family = descriptor.FontFamily;
        }

        if (font.BaseFont is { } name)
        {
            ReadOnlySpan<char> face = name.Length > 7 && name[6] == '+' && name.AsSpan(0, 6).ContainsAnyExceptInRange('A', 'Z') is false ? name.AsSpan(7) : name.AsSpan();
            bold |= face.Contains("Bold", StringComparison.OrdinalIgnoreCase) || face.Contains("Black", StringComparison.OrdinalIgnoreCase)
                || face.Contains("Heavy", StringComparison.OrdinalIgnoreCase) || face.Contains("Semibold", StringComparison.OrdinalIgnoreCase)
                || face.Contains("Demi", StringComparison.OrdinalIgnoreCase);
            italic |= face.Contains("Italic", StringComparison.OrdinalIgnoreCase) || face.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
            if (family is null)
            {
                int cut = face.IndexOfAny(',', '-');
                family = (cut > 0 ? face[..cut] : face).ToString();
                // PostScript names often end in a vendor tag: ArialMT, TimesNewRomanPSMT.
                int tag = family.EndsWith("PSMT", StringComparison.Ordinal) ? 4 : family.EndsWith("PS", StringComparison.Ordinal) || family.EndsWith("MT", StringComparison.Ordinal) ? 2 : 0;
                if (tag > 0 && family.Length > tag)
                {
                    family = family[..^tag];
                }
            }
        }

        family = family?.Trim();
        if (family is not { Length: > 0 and <= 31 } || family.Any(static c => char.IsControl(c) || char.IsSurrogate(c)))
        {
            family = null;
        }

        return (family, bold, italic);
    }

    /// <summary>The language of the first glyphs' node, as a BCP 47 tag Word accepts, or <see langword="null"/>.</summary>
    private static string? Language(List<Segment> segments)
    {
        foreach (Segment segment in segments)
        {
            if (segment.Count > 0 && segment.Start < segment.Page.Text.Glyphs.Count)
            {
                string? language = segment.Page.Text.Glyphs[segment.Start].Language;
                return language is { Length: > 0 and <= 35 } && language.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-') ? language : null;
            }
        }

        return null;
    }

    /// <summary>The URI a link node goes to, when it is an absolute http, https or mailto URI; other URIs are reported and dropped.</summary>
    /// <remarks>ISO 32000-2 §12.5.6.5 and §12.6.4.8.</remarks>
    private string? LinkUri(LayoutNode link)
    {
        foreach (PdfAnnotation annotation in link.Annotations)
        {
            if (annotation is PdfLinkAnnotation { Action: PdfUriAction { Uri: { Length: > 0 } uri } })
            {
                if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) && parsed.Scheme is "http" or "https" or "mailto")
                {
                    int replaced = 0;
                    string target = XmlText.Clean(parsed.AbsoluteUri, ref replaced);
                    if (replaced == 0)
                    {
                        return target;
                    }
                }

                _report.Add(OfficeDiagnostics.LinkNotExported, "links without an http, https or mailto URI written as plain text", ExportReport.PageOf(link));
                return null;
            }
        }

        return null;
    }

    private string LinkId(string uri)
    {
        if (!_linkIds.TryGetValue(uri, out string? id))
        {
            id = "rId" + (_relationships.Count + 1).ToString(CultureInfo.InvariantCulture);
            _relationships.Add((id, R + "/hyperlink", uri, true));
            _linkIds.Add(uri, id);
        }

        return id;
    }

    // ---- Tables ---------------------------------------------------------------------------------------------------------------

    /// <summary>A position of a part's grid: the cell that starts there, or the column of a cell spanning down into it, or a column a cell to its left covers.</summary>
    private struct Slot
    {
        public LayoutTableCell? Cell;
        public int Width;
        public int Height;
        public bool Continued;
        public bool Covered;
    }

    private void Table(LayoutTable table, int depth)
    {
        if (!_consumedParts.Add(table))
        {
            return;
        }

        LayoutNode root = RootOf(table);
        var parts = new List<LayoutTable> { table };
        for (LayoutTable? next = table.NextPart; next is not null && ReferenceEquals(RootOf(next), root) && _consumedParts.Add(next); next = next.NextPart)
        {
            parts.Add(next);
        }

        int columns = parts.Max(static part => part.ColumnCount);
        Captions(table, first: true, depth);
        if (columns > MaxTableColumns)
        {
            _report.Add(OfficeDiagnostics.LimitExceeded, "tables wider than Word's 63 columns written as paragraphs", ExportReport.PageOf(table));
            foreach (LayoutTable part in parts)
            {
                foreach (LayoutNode row in part.Children)
                {
                    if (row.Kind == LayoutNodeKind.TableRow)
                    {
                        Flow(row, null, depth + 1);
                    }
                }
            }
        }
        else if (columns > 0)
        {
            Grid(parts, columns, depth);
        }

        Captions(table, first: false, depth);
    }

    private void Captions(LayoutTable table, bool first, int depth)
    {
        IReadOnlyList<LayoutNode> children = table.Children;
        if (children.Count == 0)
        {
            return;
        }

        LayoutNode edge = first ? children[0] : children[^1];
        if (edge.Kind == LayoutNodeKind.Caption && (first || children.Count > 1))
        {
            Flow(edge, "Caption", depth + 1);
        }
    }

    private void Grid(List<LayoutTable> parts, int columns, int depth)
    {
        BreakBefore(ExportReport.PageOf(parts[0]));
        (bool inItem, int pending, List<Segment>? carry) = (_inItem, _pendingNumber, _carry);
        (_inItem, _carry) = (false, null);
        _w.WriteStartElement("tbl", W);
        _w.WriteStartElement("tblPr", W);
        Value("tblStyle", "TableGrid");
        _w.WriteStartElement("tblW", W);
        _w.WriteAttributeString("w", W, "0");
        _w.WriteAttributeString("type", W, "auto");
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteStartElement("tblGrid", W);
        string width = (9360 / columns).ToString(CultureInfo.InvariantCulture);
        for (int column = 0; column < columns; column++)
        {
            _w.WriteStartElement("gridCol", W);
            _w.WriteAttributeString("w", W, width);
            _w.WriteEndElement();
        }

        _w.WriteEndElement();

        List<string[]>? header = null;
        for (int index = 0; index < parts.Count; index++)
        {
            Slot[][] slots = Place(parts[index], columns);
            int headerRows = HeaderRows(slots);
            int skip = 0;
            if (header is null)
            {
                header = [.. slots.Take(headerRows).Select(row => RowTexts(row))];
            }
            else if (header.Count > 0 && slots.Length >= header.Count
                && header.Select((texts, row) => texts.AsSpan().SequenceEqual(RowTexts(slots[row]))).All(static same => same))
            {
                // A header repeated at the top of a later part.
                skip = header.Count;
            }

            for (int row = skip; row < slots.Length; row++)
            {
                Row(slots[row], columns, index == 0 && row < headerRows, depth);
            }
        }

        _w.WriteEndElement();
        _lastWasParagraph = false;
        (_inItem, _pendingNumber, _carry) = (inItem, pending, carry);
    }

    /// <summary>Places each cell of a part by its row and column, its spans clipped to the free positions; a cell whose start is taken is reported and dropped.</summary>
    private Slot[][] Place(LayoutTable part, int columns)
    {
        int rows = Math.Max(part.RowCount, 0);
        var slots = new Slot[rows][];
        for (int row = 0; row < rows; row++)
        {
            slots[row] = new Slot[columns];
        }

        foreach (LayoutNode rowNode in part.Children)
        {
            foreach (LayoutNode node in rowNode.Children)
            {
                if (node is not LayoutTableCell cell)
                {
                    continue;
                }

                if (cell.Row < 0 || cell.Row >= rows || cell.Column < 0 || cell.Column >= columns || slots[cell.Row][cell.Column].Cell is not null
                    || slots[cell.Row][cell.Column].Continued || slots[cell.Row][cell.Column].Covered)
                {
                    if (cell.Text.Length > 0)
                    {
                        _report.Add(OfficeDiagnostics.ContentDropped, "table cells overlapping another cell not written", ExportReport.PageOf(cell));
                    }

                    continue;
                }

                Slot[] start = slots[cell.Row];
                int width = 1;
                while (width < cell.ColumnSpan && cell.Column + width < columns && IsFree(start[cell.Column + width]))
                {
                    width++;
                }

                int height = 1;
                while (height < cell.RowSpan && cell.Row + height < rows && Free(slots[cell.Row + height], cell.Column, width))
                {
                    height++;
                }

                start[cell.Column] = new Slot { Cell = cell, Width = width, Height = height };
                for (int row = cell.Row; row < cell.Row + height; row++)
                {
                    if (row > cell.Row)
                    {
                        slots[row][cell.Column] = new Slot { Continued = true, Width = width };
                    }

                    for (int column = cell.Column + 1; column < cell.Column + width; column++)
                    {
                        slots[row][column].Covered = true;
                    }
                }
            }
        }

        return slots;

        static bool IsFree(Slot slot) => slot.Cell is null && !slot.Continued && !slot.Covered;

        static bool Free(Slot[] row, int column, int width)
        {
            for (int index = column; index < column + width; index++)
            {
                if (!IsFree(row[index]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>How many first rows of a part are header rows: every cell that starts in them is a header cell, and at least one does.</summary>
    private static int HeaderRows(Slot[][] slots)
    {
        int count = 0;
        foreach (Slot[] row in slots)
        {
            bool any = false;
            foreach (Slot slot in row)
            {
                if (slot.Cell is { } cell)
                {
                    if (!cell.IsHeader)
                    {
                        return count;
                    }

                    any = true;
                }
            }

            if (!any)
            {
                return count;
            }

            count++;
        }

        return count;
    }

    private static string[] RowTexts(Slot[] row) =>
        [.. row.Select(static slot => slot.Cell is { } cell ? string.Join(' ', cell.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) : string.Empty)];

    private void Row(Slot[] row, int columns, bool header, int depth)
    {
        _w.WriteStartElement("tr", W);
        if (header)
        {
            _w.WriteStartElement("trPr", W);
            _w.WriteElementString("tblHeader", W, string.Empty);
            _w.WriteEndElement();
        }

        int column = 0;
        while (column < columns)
        {
            Slot slot = row[column];
            int width = slot.Cell is not null || slot.Continued ? Math.Max(slot.Width, 1) : 1;
            _w.WriteStartElement("tc", W);
            if (width > 1 || slot.Height > 1 || slot.Continued)
            {
                _w.WriteStartElement("tcPr", W);
                if (width > 1)
                {
                    Value("gridSpan", width.ToString(CultureInfo.InvariantCulture));
                }

                if (slot.Height > 1)
                {
                    Value("vMerge", "restart");
                }
                else if (slot.Continued)
                {
                    _w.WriteElementString("vMerge", W, string.Empty);
                }

                _w.WriteEndElement();
            }

            if (slot.Cell is { } cell)
            {
                _cellDepth++;
                _lastWasParagraph = false;
                Flow(cell, null, depth + 1);
                if (!_lastWasParagraph)
                {
                    EmptyParagraph();
                }

                _cellDepth--;
            }
            else
            {
                EmptyParagraph();
            }

            _w.WriteEndElement();
            column += width;
        }

        _w.WriteEndElement();
    }

    private static LayoutNode RootOf(LayoutNode node)
    {
        while (node.Parent is { } parent)
        {
            node = parent;
        }

        return node;
    }

    // ---- Figures --------------------------------------------------------------------------------------------------------------

    private void Figure(LayoutNode figure, int depth)
    {
        IReadOnlyList<LayoutNode> children = figure.Children;
        bool captionFirst = children.Count > 0 && children[0].Kind == LayoutNodeKind.Caption;
        bool captionLast = children.Count > (captionFirst ? 1 : 0) && children[^1].Kind == LayoutNodeKind.Caption;
        if (captionFirst)
        {
            Flow(children[0], "Caption", depth + 1);
        }

        (ReadOnlyMemory<byte> Data, PdfImage Image, PdfRectangle Box)? image = _options.IncludeImages ? ImageOf(figure) : null;
        if (image is { } picture && _imageBytes + picture.Data.Length <= MaxImageBytes)
        {
            Picture(figure, picture.Data, picture.Image, picture.Box);
        }
        else
        {
            if (image is not null)
            {
                _report.Add(OfficeDiagnostics.LimitExceeded, "images past the 256 MiB budget written as their alternate description", ExportReport.PageOf(figure));
            }
            else if (_options.IncludeImages)
            {
                _report.Add(OfficeDiagnostics.FigureNotExported, "figures written as their alternate description or text", ExportReport.PageOf(figure));
            }

            if (figure.AlternateDescription is { Length: > 0 } alternate)
            {
                PlainParagraph(alternate, null);
            }
            else
            {
                // The figure's own text, such as the recognized text of a scan.
                var segments = new List<Segment>();
                foreach (Item item in Items(figure))
                {
                    if (item.Child is null)
                    {
                        segments.Add(new Segment(item.Page!, item.Start, item.Count, null));
                    }
                }

                Paragraph(segments, null);
            }
        }

        if (captionLast)
        {
            Flow(children[^1], "Caption", depth + 1);
        }
    }

    private void Picture(LayoutNode figure, ReadOnlyMemory<byte> data, PdfImage image, PdfRectangle box)
    {
        object key = (object?)image.Reference ?? image;
        if (!_imageIds.TryGetValue(key, out string? id))
        {
            string part = "media/image" + (_media.Count + 1).ToString(CultureInfo.InvariantCulture) + ".jpeg";
            id = "rId" + (_relationships.Count + 1).ToString(CultureInfo.InvariantCulture);
            _relationships.Add((id, R + "/image", part, false));
            _media.Add(("word/" + part, data));
            _imageIds.Add(key, id);
            _imageBytes += data.Length;
        }

        long width = Math.Max(1, (long)Math.Round(box.Width * EmuPerPoint));
        long height = Math.Max(1, (long)Math.Round(box.Height * EmuPerPoint));
        double scale = Math.Min(1, Math.Min((double)MaxPictureWidth / width, (double)MaxPictureHeight / height));
        width = Math.Max(1, (long)(width * scale));
        height = Math.Max(1, (long)(height * scale));
        string cx = width.ToString(CultureInfo.InvariantCulture);
        string cy = height.ToString(CultureInfo.InvariantCulture);
        string number = (++_drawings).ToString(CultureInfo.InvariantCulture);
        int replaced = 0;
        string description = XmlText.Clean(figure.AlternateDescription ?? string.Empty, ref replaced);
        _replaced += replaced;

        BreakBefore(ExportReport.PageOf(figure));
        _w.WriteStartElement("p", W);
        _w.WriteStartElement("r", W);
        _w.WriteStartElement("drawing", W);
        _w.WriteStartElement("wp", "inline", Wp);
        foreach (string distance in (ReadOnlySpan<string>)["distT", "distB", "distL", "distR"])
        {
            _w.WriteAttributeString(distance, "0");
        }

        _w.WriteStartElement("wp", "extent", Wp);
        _w.WriteAttributeString("cx", cx);
        _w.WriteAttributeString("cy", cy);
        _w.WriteEndElement();
        _w.WriteStartElement("wp", "docPr", Wp);
        _w.WriteAttributeString("id", number);
        _w.WriteAttributeString("name", "Picture " + number);
        if (description.Length > 0)
        {
            _w.WriteAttributeString("descr", description);
        }

        _w.WriteEndElement();
        _w.WriteStartElement("a", "graphic", A);
        _w.WriteStartElement("a", "graphicData", A);
        _w.WriteAttributeString("uri", Pic);
        _w.WriteStartElement("pic", "pic", Pic);
        _w.WriteStartElement("pic", "nvPicPr", Pic);
        _w.WriteStartElement("pic", "cNvPr", Pic);
        _w.WriteAttributeString("id", number);
        _w.WriteAttributeString("name", "Picture " + number);
        if (description.Length > 0)
        {
            _w.WriteAttributeString("descr", description);
        }

        _w.WriteEndElement();
        _w.WriteElementString("pic", "cNvPicPr", Pic, string.Empty);
        _w.WriteEndElement();
        _w.WriteStartElement("pic", "blipFill", Pic);
        _w.WriteStartElement("a", "blip", A);
        _w.WriteAttributeString("embed", R, id);
        _w.WriteEndElement();
        _w.WriteStartElement("a", "stretch", A);
        _w.WriteElementString("a", "fillRect", A, string.Empty);
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteStartElement("pic", "spPr", Pic);
        _w.WriteStartElement("a", "xfrm", A);
        _w.WriteStartElement("a", "off", A);
        _w.WriteAttributeString("x", "0");
        _w.WriteAttributeString("y", "0");
        _w.WriteEndElement();
        _w.WriteStartElement("a", "ext", A);
        _w.WriteAttributeString("cx", cx);
        _w.WriteAttributeString("cy", cy);
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteStartElement("a", "prstGeom", A);
        _w.WriteAttributeString("prst", "rect");
        _w.WriteElementString("a", "avLst", A, string.Empty);
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _w.WriteEndElement();
        _lastWasParagraph = true;
    }

    /// <summary>
    /// The image of a figure that can be passed through: the figure's single image, painted upright and covering most of the figure,
    /// when it is a baseline JPEG in gray or RGB with the default decode array; otherwise <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.9.4 (image space), §8.9.5 (image XObjects), §7.4.8 (<c>DCTDecode</c>) and §14.8.5.4.3 (<c>BBox</c>).</remarks>
    private (ReadOnlyMemory<byte> Data, PdfImage Image, PdfRectangle Box)? ImageOf(LayoutNode figure)
    {
        if (figure.Extents.Count == 0 || GraphicBounds(figure) is not { } box || box.Width <= 0 || box.Height <= 0)
        {
            return null;
        }

        LayoutPage page = figure.Extents[0].Page;
        if (!_pageImages.TryGetValue(page, out IReadOnlyList<ExtractedImage>? images))
        {
            images = page.Page.ExtractImages();
            _pageImages.Add(page, images);
        }

        ExtractedImage? single = null;
        int inside = 0;
        foreach (ExtractedImage candidate in images)
        {
            PdfRectangle bounds = candidate.Bounds;
            double area = bounds.Width * bounds.Height;
            if (area > 0 && Overlap(bounds, box) >= area / 2)
            {
                inside++;
                single = candidate;
            }
        }

        if (inside != 1 || single is not { } image || (image.Flags & ExtractedImageFlags.ImageMask) != 0
            || Overlap(image.Bounds, box) < box.Width * box.Height * 0.8 || !IsUpright(image.Ctm) || !IsPassable(image.Image)
            || !image.Image.TryGetJpegData(out ReadOnlyMemory<byte> jpeg) || jpeg.IsEmpty)
        {
            return null;
        }

        return (jpeg, image.Image, image.Bounds);
    }

    /// <summary>The bounds of a figure's graphic: its bounding box less a caption inside it along its top or bottom edge.</summary>
    private static PdfRectangle? GraphicBounds(LayoutNode figure)
    {
        if (((figure as LayoutFigure)?.BoundingBox ?? figure.Extents[0].Bounds) is not { } box)
        {
            return null;
        }

        foreach (LayoutNode child in figure.Children)
        {
            if (child.Kind != LayoutNodeKind.Caption || child.Extents.Count == 0 || child.Extents[0].Bounds is not { } caption
                || !ReferenceEquals(child.Extents[0].Page, figure.Extents[0].Page) || caption.Left < box.Left - 1 || caption.Right > box.Right + 1)
            {
                continue;
            }

            if (caption.Bottom <= box.Bottom + 1 && caption.Top > box.Bottom && caption.Top < box.Top)
            {
                box = new PdfRectangle(box.Left, caption.Top, box.Right, box.Top);
            }
            else if (caption.Top >= box.Top - 1 && caption.Bottom < box.Top && caption.Bottom > box.Bottom)
            {
                box = new PdfRectangle(box.Left, box.Bottom, box.Right, caption.Bottom);
            }
        }

        return box;
    }

    private static double Overlap(PdfRectangle a, PdfRectangle b)
    {
        double width = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        double height = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        return width > 0 && height > 0 ? width * height : 0;
    }

    // §8.9.4: the image's first row is the top of the unit square, so it shows as stored when the matrix only scales up the page.
    private static bool IsUpright(Matrix ctm) => ctm.B == 0 && ctm.C == 0 && ctm.A > 0 && ctm.D > 0;

    private static bool IsPassable(PdfImage image)
    {
        PdfColorSpaceFamily? family = image.ColorSpace?.Family;
        bool passable = family is PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb or PdfColorSpaceFamily.CalGray
            or PdfColorSpaceFamily.CalRgb or PdfColorSpaceFamily.IccBased;
        if (!passable || image.ColorSpace!.ComponentCount is not (1 or 3))
        {
            return false;
        }

        IReadOnlyList<double> decode = image.DecodeArray;
        for (int index = 0; index < decode.Count; index++)
        {
            if (decode[index] != (index % 2 == 0 ? 0 : 1))
            {
                return false;
            }
        }

        return true;
    }

    // ---- Content order --------------------------------------------------------------------------------------------------------

    /// <summary>One item of a node's content in reading order: a child, or a range of the node's own glyphs no child holds.</summary>
    private readonly record struct Item(LayoutNode? Child, LayoutPage? Page, int Start, int Count);

    /// <summary>
    /// Splits a node's content into its children and the ranges of its own glyphs before, between and after them, in reading order.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.2.5.1: a node holds the content of its descendants, so each child's ranges lie in its parent's.</remarks>
    private static List<Item> Items(LayoutNode node)
    {
        var items = new List<Item>(node.Children.Count + 1);
        IReadOnlyList<LayoutExtent> extents = node.Extents;
        int extent = 0;
        int cursor = extents.Count > 0 ? extents[0].GlyphStart : 0;
        foreach (LayoutNode child in node.Children)
        {
            if (child.Extents.Count == 0)
            {
                items.Add(new Item(child, null, 0, 0));
                continue;
            }

            LayoutExtent first = child.Extents[0];
            Advance(first.Page, first.GlyphStart, emit: true);
            items.Add(new Item(child, null, 0, 0));
            LayoutExtent last = child.Extents[^1];
            Advance(last.Page, last.GlyphStart + last.GlyphCount, emit: false);
        }

        while (extent < extents.Count)
        {
            LayoutExtent current = extents[extent];
            Emit(current.Page, cursor, current.GlyphStart + current.GlyphCount);
            extent++;
            cursor = extent < extents.Count ? extents[extent].GlyphStart : 0;
        }

        return items;

        void Advance(LayoutPage page, int glyph, bool emit)
        {
            int target = extent;
            while (target < extents.Count && !ReferenceEquals(extents[target].Page, page))
            {
                target++;
            }

            if (target == extents.Count)
            {
                return;
            }

            while (extent < target)
            {
                LayoutExtent current = extents[extent];
                if (emit)
                {
                    Emit(current.Page, cursor, current.GlyphStart + current.GlyphCount);
                }

                extent++;
                cursor = extents[extent].GlyphStart;
            }

            if (emit)
            {
                Emit(page, cursor, glyph);
            }

            cursor = Math.Max(cursor, glyph);
        }

        void Emit(LayoutPage page, int start, int end)
        {
            if (end > start)
            {
                items.Add(new Item(null, page, start, end - start));
            }
        }
    }

    // ---- Styles and numbering -------------------------------------------------------------------------------------------------

    private static void Styles(XmlWriter w)
    {
        w.WriteStartElement("w", "styles", W);
        w.WriteStartElement("docDefaults", W);
        w.WriteStartElement("rPrDefault", W);
        w.WriteStartElement("rPr", W);
        w.WriteStartElement("rFonts", W);
        foreach (string slot in (ReadOnlySpan<string>)["ascii", "hAnsi", "eastAsia", "cs"])
        {
            w.WriteAttributeString(slot, W, "Calibri");
        }

        w.WriteEndElement();
        StyleValue(w, "sz", "22");
        StyleValue(w, "szCs", "22");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("pPrDefault", W);
        w.WriteStartElement("pPr", W);
        w.WriteStartElement("spacing", W);
        w.WriteAttributeString("after", W, "160");
        w.WriteAttributeString("line", W, "259");
        w.WriteAttributeString("lineRule", W, "auto");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();

        Style(w, "paragraph", "Normal", "Normal", isDefault: true, basedOn: null, outline: -1, bold: false, italic: false, size: 0);
        Style(w, "paragraph", "Title", "Title", isDefault: false, basedOn: "Normal", outline: -1, bold: false, italic: false, size: 56);
        int[] sizes = [32, 26, 24, 22, 22, 22];
        for (int level = 1; level <= 6; level++)
        {
            string id = "Heading" + level.ToString(CultureInfo.InvariantCulture);
            Style(w, "paragraph", id, "heading " + level.ToString(CultureInfo.InvariantCulture), isDefault: false, basedOn: "Normal", outline: level - 1,
                bold: true, italic: level == 6, size: sizes[level - 1]);
        }

        Style(w, "paragraph", "ListParagraph", "List Paragraph", isDefault: false, basedOn: "Normal", outline: -1, bold: false, italic: false, size: 0);
        Style(w, "paragraph", "Caption", "caption", isDefault: false, basedOn: "Normal", outline: -1, bold: false, italic: true, size: 18);
        Style(w, "character", "DefaultParagraphFont", "Default Paragraph Font", isDefault: true, basedOn: null, outline: -1, bold: false, italic: false, size: 0);
        Style(w, "character", "Hyperlink", "Hyperlink", isDefault: false, basedOn: "DefaultParagraphFont", outline: -1, bold: false, italic: false, size: 0);
        Style(w, "table", "TableNormal", "Normal Table", isDefault: true, basedOn: null, outline: -1, bold: false, italic: false, size: 0);
        Style(w, "table", "TableGrid", "Table Grid", isDefault: false, basedOn: "TableNormal", outline: -1, bold: false, italic: false, size: 0);
        w.WriteEndElement();
    }

    private static void Style(XmlWriter w, string type, string id, string name, bool isDefault, string? basedOn, int outline, bool bold, bool italic, int size)
    {
        w.WriteStartElement("style", W);
        w.WriteAttributeString("type", W, type);
        if (isDefault)
        {
            w.WriteAttributeString("default", W, "1");
        }

        w.WriteAttributeString("styleId", W, id);
        StyleValue(w, "name", name);
        if (basedOn is not null)
        {
            StyleValue(w, "basedOn", basedOn);
        }

        if (outline >= 0 || id == "Title")
        {
            StyleValue(w, "next", "Normal");
        }

        if (type != "table" || id == "TableGrid")
        {
            w.WriteElementString("qFormat", W, string.Empty);
        }

        if (outline >= 0 || id == "ListParagraph")
        {
            w.WriteStartElement("pPr", W);
            if (outline >= 0)
            {
                w.WriteElementString("keepNext", W, string.Empty);
                StyleValue(w, "outlineLvl", outline.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                w.WriteElementString("contextualSpacing", W, string.Empty);
                w.WriteStartElement("ind", W);
                w.WriteAttributeString("left", W, "720");
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        if (bold || italic || size > 0 || id == "Hyperlink")
        {
            w.WriteStartElement("rPr", W);
            if (bold)
            {
                w.WriteElementString("b", W, string.Empty);
            }

            if (italic)
            {
                w.WriteElementString("i", W, string.Empty);
            }

            if (id == "Hyperlink")
            {
                StyleValue(w, "color", "0563C1");
            }

            if (size > 0)
            {
                StyleValue(w, "sz", size.ToString(CultureInfo.InvariantCulture));
                StyleValue(w, "szCs", size.ToString(CultureInfo.InvariantCulture));
            }

            if (id == "Hyperlink")
            {
                StyleValue(w, "u", "single");
            }

            w.WriteEndElement();
        }

        if (id == "TableGrid")
        {
            w.WriteStartElement("tblPr", W);
            w.WriteStartElement("tblBorders", W);
            foreach (string side in (ReadOnlySpan<string>)["top", "left", "bottom", "right", "insideH", "insideV"])
            {
                w.WriteStartElement(side, W);
                w.WriteAttributeString("val", W, "single");
                w.WriteAttributeString("sz", W, "4");
                w.WriteAttributeString("space", W, "0");
                w.WriteAttributeString("color", W, "auto");
                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndElement();
        }

        w.WriteEndElement();
    }

    private static void StyleValue(XmlWriter w, string element, string value)
    {
        w.WriteStartElement(element, W);
        w.WriteAttributeString("val", W, value);
        w.WriteEndElement();
    }

    private void Numbering(XmlWriter w)
    {
        w.WriteStartElement("w", "numbering", W);
        for (int id = 0; id < ListFormats.Length; id++)
        {
            (string format, string text) = ListFormats[id];
            w.WriteStartElement("abstractNum", W);
            w.WriteAttributeString("abstractNumId", W, id.ToString(CultureInfo.InvariantCulture));
            StyleValue(w, "multiLevelType", "hybridMultilevel");
            for (int level = 0; level <= MaxListLevel; level++)
            {
                w.WriteStartElement("lvl", W);
                w.WriteAttributeString("ilvl", W, level.ToString(CultureInfo.InvariantCulture));
                StyleValue(w, "start", "1");
                StyleValue(w, "numFmt", format);
                StyleValue(w, "lvlText", text == "%" ? "%" + (level + 1).ToString(CultureInfo.InvariantCulture) + "." : text);
                StyleValue(w, "lvlJc", "left");
                w.WriteStartElement("pPr", W);
                w.WriteStartElement("ind", W);
                w.WriteAttributeString("left", W, (720 * (level + 1)).ToString(CultureInfo.InvariantCulture));
                w.WriteAttributeString("hanging", W, "360");
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        foreach ((int numId, int abstractId, int level) in _numbers)
        {
            w.WriteStartElement("num", W);
            w.WriteAttributeString("numId", W, numId.ToString(CultureInfo.InvariantCulture));
            StyleValue(w, "abstractNumId", abstractId.ToString(CultureInfo.InvariantCulture));
            w.WriteStartElement("lvlOverride", W);
            w.WriteAttributeString("ilvl", W, level.ToString(CultureInfo.InvariantCulture));
            StyleValue(w, "startOverride", "1");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        w.WriteEndElement();
    }
}
