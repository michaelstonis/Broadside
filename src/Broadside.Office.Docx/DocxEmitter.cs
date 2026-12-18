using System.Globalization;
using System.Text;
using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Images;
using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>
/// Lays the intermediate model out through the document builder: one builder section per document section with its page, headers
/// and footers; headings, paragraphs of styled spans, lists, tables and figures. Every style is set explicitly, so the builder's theme
/// never shows through.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4 (the structure types the builder writes: <c>H1</c>–<c>H6</c>, <c>P</c>, <c>L</c>, <c>Table</c>, <c>Figure</c>,
/// <c>Link</c>), §14.9.2 (<c>Lang</c>), §14.9.3 (<c>Alt</c>); ISO/IEC 29500-1 §17.4 (tables), §17.6 (sections), §17.8 (fonts),
/// §17.10 (headers and footers), §17.16 (fields and hyperlinks, §17.16.5 field definitions) and §20.4 (pictures).
/// </remarks>
internal sealed class DocxEmitter
{
    /// <summary>The line height of single spacing, as a multiple of the font size, close to Word's for common fonts.</summary>
    private const double SingleLine = 1.15;

    private const string DefaultFont = "Times New Roman";
    private const double DefaultSize = 10;

    private static readonly PdfColor Black = PdfColor.FromGray(0);

    private readonly DocxDocument _document;
    private readonly DocxStyles _styles;
    private readonly DocxNumbering _numbering;
    private readonly DocxOptions _options;
    private readonly DocxReport _report;
    private readonly Dictionary<string, FontFamily> _fonts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<DocxParagraph, string> _paragraphIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _bookmarkTargets = new(StringComparer.Ordinal);
    private readonly Dictionary<byte[], ImageSource?> _images = new(ReferenceEqualityComparer.Instance);
    private readonly string? _language;
    private PdfDocument? _pdf;

    public DocxEmitter(DocxDocument document, DocxStyles styles, DocxNumbering numbering, DocxOptions options, DocxReport report)
    {
        _document = document;
        _styles = styles;
        _numbering = numbering;
        _options = options;
        _report = report;
        _language = document.Language ?? styles.DefaultRun.Language;
    }

    /// <summary>Describes the whole document to <paramref name="builder"/>, then reports the conversion's diagnostics on its document.</summary>
    public void Build(DocumentBuilder builder)
    {
        _pdf = builder.Document;
        AssignAnchors();
        string? title = _document.Title;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = FirstHeading();
            _report.Add(
                DocxDiagnostics.DocxTitleMissing,
                title is null ? "The document properties have no title and the document has no heading; the PDF has no title." : $"The document properties have no title; the first heading, '{title}', is used.");
        }

        builder.WithTagging(_options.Tagged);
        if (!string.IsNullOrWhiteSpace(title))
        {
            builder.WithTitle(title.Trim());
        }

        if (!string.IsNullOrWhiteSpace(_language))
        {
            builder.WithLanguage(_language);
        }

        if (_options.PdfUAConformance != PdfUAConformance.None)
        {
            builder.WithPdfUAConformance(_options.PdfUAConformance);
        }

        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        var footers = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 0; index < _document.Sections.Count; index++)
        {
            DocxSection section = _document.Sections[index];
            if (index > 0 && section.Props.BreakType is "continuous" or "evenPage" or "oddPage" or "nextColumn")
            {
                _report.Add(DocxDiagnostics.DocxSectionBreakApproximated, $"A section starts with a '{section.Props.BreakType}' break; it starts on the next page instead.", "break:" + section.Props.BreakType);
            }

            // A section without a reference of a type inherits the previous section's (ISO/IEC 29500-1 §17.10.5).
            foreach ((string type, string id) in section.Props.Headers)
            {
                headers[type] = id;
            }

            foreach ((string type, string id) in section.Props.Footers)
            {
                footers[type] = id;
            }

            Dictionary<string, string> sectionHeaders = new(headers, StringComparer.Ordinal);
            Dictionary<string, string> sectionFooters = new(footers, StringComparer.Ordinal);
            builder.Section(s => Section(s, section, sectionHeaders, sectionFooters));
        }

        foreach (Diagnostic diagnostic in _report.Merged())
        {
            _pdf.ReportDiagnostic(diagnostic);
        }
    }

    private void Section(SectionBuilder builder, DocxSection section, Dictionary<string, string> headers, Dictionary<string, string> footers)
    {
        DocxSectionProps page = section.Props;
        builder.Size(page.Width, page.Height).Margins(page.Top, page.Right, page.Bottom, page.Left);
        if (HeaderFooter(headers, "default") is { } header)
        {
            builder.Header(h => Fill(h, header, page.HeaderDistance));
        }

        if (HeaderFooter(footers, "default") is { } footer)
        {
            builder.Footer(h => Fill(h, footer, page.FooterDistance));
        }

        if (page.TitlePage)
        {
            HeaderText? first = HeaderFooter(headers, "first");
            builder.FirstPageHeader(h => Fill(h, first, page.HeaderDistance));
            HeaderText? firstFooter = HeaderFooter(footers, "first");
            builder.FirstPageFooter(h => Fill(h, firstFooter, page.FooterDistance));
        }

        if (_document.EvenAndOddHeaders)
        {
            HeaderText? even = HeaderFooter(headers, "even");
            builder.EvenPageHeader(h => Fill(h, even, page.HeaderDistance));
            HeaderText? evenFooter = HeaderFooter(footers, "even");
            builder.EvenPageFooter(h => Fill(h, evenFooter, page.FooterDistance));
        }

        double width = page.Width - page.Left - page.Right;
        builder.Content(c => Blocks(c, section.Blocks, width));
    }

    private void Blocks(ContainerBuilder container, List<DocxBlock> blocks, double width)
    {
        for (int index = 0; index < blocks.Count; index++)
        {
            switch (blocks[index])
            {
                case DocxParagraph paragraph when IsListItem(paragraph):
                    var items = new List<DocxParagraph>();
                    while (index < blocks.Count && blocks[index] is DocxParagraph item && IsListItem(item))
                    {
                        items.Add(item);
                        index++;
                    }

                    index--;
                    foreach (ListNode list in ListTree(items))
                    {
                        List(container, list, width);
                    }

                    break;
                case DocxParagraph paragraph:
                    Paragraph(container, paragraph, width);
                    break;
                case DocxTable table:
                    Table(container, table, width);
                    break;
            }
        }
    }

    private bool IsListItem(DocxParagraph paragraph) => paragraph.NumId > 0 && _numbering.Level(paragraph.NumId, paragraph.Level) is not null;

    /// <summary>Nests consecutive list paragraphs by level; a different list at the same level starts a new list.</summary>
    private List<ListNode> ListTree(List<DocxParagraph> items)
    {
        var roots = new List<ListNode>();
        var stack = new List<ListNode>();
        foreach (DocxParagraph paragraph in items)
        {
            DocxListLevel format = _numbering.Level(paragraph.NumId, paragraph.Level)!;
            while (stack.Count > 0 && (stack[^1].Level > paragraph.Level || (stack[^1].Level == paragraph.Level && stack[^1].NumId != paragraph.NumId)))
            {
                stack.RemoveAt(stack.Count - 1);
            }

            int number = _numbering.Next(paragraph.NumId, paragraph.Level, format.Start);
            if (stack.Count == 0 || stack[^1].Level < paragraph.Level)
            {
                var list = new ListNode(paragraph.NumId, paragraph.Level, format, number);
                if (stack.Count > 0)
                {
                    stack[^1].Items[^1].Children.Add(list);
                }
                else
                {
                    roots.Add(list);
                }

                stack.Add(list);
            }

            stack[^1].Items.Add(new ListItemNode(paragraph));
        }

        return roots;
    }

    private void List(ContainerBuilder container, ListNode list, double width)
    {
        ListElement element = container.List(l =>
        {
            foreach (ListItemNode item in list.Items)
            {
                l.Item(c =>
                {
                    Paragraph(c, item.Paragraph, width);
                    foreach (ListNode child in item.Children)
                    {
                        List(c, child, width);
                    }
                });
            }
        });

        element.Style(TextStyleOf(list.Items[0].Paragraph.Run));
        if (list.Format.Format == ListNumbering.Bullet)
        {
            element.Bullet(list.Format.Bullet);
        }
        else
        {
            element.Numbering(list.Format.Format).StartAt(Math.Max(list.Start, 1)).Affixes(list.Format.Prefix, list.Format.Suffix);
        }
    }

    private void Paragraph(ContainerBuilder container, DocxParagraph paragraph, double width)
    {
        if (paragraph.Props.PageBreakBefore == true)
        {
            container.PageBreak();
        }

        int start = 0;
        bool first = true;
        bool any = false;
        for (int index = 0; index <= paragraph.Inlines.Count; index++)
        {
            DocxInline? inline = index < paragraph.Inlines.Count ? paragraph.Inlines[index] : null;
            if (inline is null or DocxPageBreak or DocxImage)
            {
                if (HasText(paragraph.Inlines, start, index))
                {
                    TextBlock(container, paragraph, start, index, first);
                    first = false;
                    any = true;
                }

                switch (inline)
                {
                    case DocxPageBreak:
                        container.PageBreak();
                        break;
                    case DocxImage image:
                        Image(container, image, paragraph.Props.Alignment, width);
                        any = true;
                        break;
                }

                start = index + 1;
            }
        }

        if (!any)
        {
            // An empty paragraph is vertical space in Word; it carries no structure.
            double size = paragraph.Run.Size ?? DefaultSize;
            double height = (size * SingleLine * (paragraph.Props.LineMultiple ?? 1)) + (paragraph.Props.SpaceBefore ?? 0) + (paragraph.Props.SpaceAfter ?? 0);
            container.Spacer(Math.Max(height, 0));
        }
    }

    private static bool HasText(List<DocxInline> inlines, int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            if (inlines[index] is DocxText { Text.Length: > 0 } text && !string.IsNullOrWhiteSpace(text.Text))
            {
                return true;
            }
        }

        return false;
    }

    private void TextBlock(ContainerBuilder container, DocxParagraph paragraph, int start, int end, bool first)
    {
        Style style = ParagraphStyleOf(paragraph);
        string? id = first && _paragraphIds.TryGetValue(paragraph, out string? anchor) ? anchor : null;
        if (paragraph.Heading > 0)
        {
            var text = new StringBuilder();
            RunProps? props = null;
            for (int index = start; index < end; index++)
            {
                switch (paragraph.Inlines[index])
                {
                    case DocxText run:
                        props ??= run.Text.Trim().Length > 0 ? run.Props : null;
                        text.Append(Shown(run));
                        break;
                    case DocxLineBreak:
                        text.Append(' ');
                        break;
                }
            }

            ParagraphElement heading = container.Heading(paragraph.Heading, Collapse(text.ToString()));
            heading.Style(style.Merge(TextStyleOf(props ?? paragraph.Run)));
            Finish(heading, paragraph, id);
            return;
        }

        ParagraphElement element = container.Paragraph(t =>
        {
            for (int index = start; index < end; index++)
            {
                switch (paragraph.Inlines[index])
                {
                    case DocxText run when run.Text.Length > 0:
                        Span(t, run);
                        break;
                    case DocxLineBreak:
                        t.LineBreak();
                        break;
                }
            }
        });

        element.Style(style);
        Finish(element, paragraph, id);
    }

    private void Finish(ParagraphElement element, DocxParagraph paragraph, string? id)
    {
        if (id is not null)
        {
            element.Id(id);
        }

        if (paragraph.Props.KeepNext == true)
        {
            element.KeepWithNext();
        }

        if (paragraph.Props.KeepLines == true)
        {
            element.KeepTogether();
        }

        if (paragraph.Run.Language is { Length: > 0 } language && !string.Equals(language, _language, StringComparison.OrdinalIgnoreCase))
        {
            element.Language(language);
        }
    }

    private void Span(TextBuilder text, DocxText run)
    {
        string shown = Shown(run);
        Style style = TextStyleOf(run.Props);
        if (run.Link?.Uri is { } uri)
        {
            text.Link(shown, uri).Style(style);
        }
        else if (run.Link?.Anchor is { } anchor)
        {
            if (_bookmarkTargets.TryGetValue(anchor, out string? target))
            {
                text.Link(shown, target).Style(style);
            }
            else
            {
                _report.Add(DocxDiagnostics.DocxLinkDropped, $"A hyperlink points to the bookmark '{anchor}', which the document does not have; its text is kept without the link.", "anchor:" + anchor);
                text.Text(shown).Style(style);
            }
        }
        else
        {
            text.Text(shown).Style(style);
        }
    }

    private static string Shown(DocxText run)
    {
        string text = run.Text.Replace("\t", "    ", StringComparison.Ordinal);
        return run.Props.Caps == true ? text.ToUpper(CultureInfo.InvariantCulture) : text;
    }

    private static string Collapse(string text)
    {
        var result = new StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (space && result.Length > 0)
            {
                result.Append(' ');
            }

            space = false;
            result.Append(c);
        }

        return result.ToString();
    }

    private Style ParagraphStyleOf(DocxParagraph paragraph)
    {
        ParaProps props = paragraph.Props;
        double indent = props.FirstLineIndent ?? 0;
        if (indent < 0)
        {
            _report.Ignored("hanging indents");
            indent = 0;
        }

        return TextStyleOf(paragraph.Run) with
        {
            Alignment = props.Alignment ?? TextAlignment.Left,
            SpaceBefore = props.SpaceBefore ?? 0,
            SpaceAfter = props.SpaceAfter ?? 0,
            LineHeight = SingleLine * (props.LineMultiple ?? 1),
            FirstLineIndent = indent,
        };
    }

    private Style TextStyleOf(RunProps props) => new()
    {
        FontFamily = Font(props.Font),
        FontSize = props.Size ?? DefaultSize,
        Bold = props.Bold ?? false,
        Italic = props.Italic ?? false,
        Underline = props.Underline ?? false,
        StrikeThrough = props.Strike ?? false,
        Color = props.Color ?? Black,
        Language = props.Language is { Length: > 0 } language && !string.Equals(language, _language, StringComparison.OrdinalIgnoreCase) ? language : null,
    };

    private FontFamily Font(string? font)
    {
        string name = _styles.FontName(font) ?? _styles.MinorFont ?? DefaultFont;
        if (_fonts.TryGetValue(name, out FontFamily? family))
        {
            return family;
        }

        family = _options.FontResolver?.Invoke(name) ?? Known(name) ?? FontFamily.Resolve(name);
        _fonts[name] = family;
        return family;
    }

    /// <summary>The fonts set in the embedded Liberation families, which are metric-compatible with them.</summary>
    private static FontFamily? Known(string name) => name.ToUpperInvariant() switch
    {
        "ARIAL" or "HELVETICA" or "LIBERATION SANS" or "ARIMO" => FontFamily.Standard(Standard14Family.Helvetica),
        "TIMES NEW ROMAN" or "TIMES" or "LIBERATION SERIF" or "TINOS" => FontFamily.Standard(Standard14Family.Times),
        "COURIER NEW" or "COURIER" or "LIBERATION MONO" or "COUSINE" => FontFamily.Standard(Standard14Family.Courier),
        _ => null,
    };

    private void Image(ContainerBuilder container, DocxImage image, TextAlignment? alignment, double width)
    {
        ImageSource? source = Source(image.Bytes);
        if (source is null)
        {
            return;
        }

        double w = image.Width;
        double h = image.Height;
        if (w > width && width > 0)
        {
            h *= width / w;
            w = width;
        }

        ImageElement element;
        if (image.Decorative || image.Alt is null)
        {
            if (!image.Decorative)
            {
                _report.Add(DocxDiagnostics.DocxImageAlternateTextMissing, "A picture has no description and is not marked decorative; it is laid out as a decorative artifact.", "alt:" + _report.Diagnostics.Count.ToString(CultureInfo.InvariantCulture));
            }

            element = container.DecorativeImage(source);
        }
        else
        {
            element = container.Image(source, image.Alt);
        }

        element.Size(w, h);
        _ = alignment switch
        {
            TextAlignment.Center => element.AlignCenter(),
            TextAlignment.Right => element.AlignRight(),
            _ => element.AlignLeft(),
        };
    }

    /// <summary>Embeds a picture's bytes once; a picture that does not decode is reported and left out.</summary>
    private ImageSource? Source(byte[] bytes)
    {
        if (_images.TryGetValue(bytes, out ImageSource? cached))
        {
            return cached;
        }

        ImageSource? source = null;
        try
        {
            PdfImage image = DocxImages.FormatOf(bytes) switch
            {
                "png" => _pdf!.CreateImageFromPng(bytes),
                "jpeg" => _pdf!.CreateImageFromJpeg(bytes),
                "gif" => _pdf!.CreateImageFromGif(bytes),
                "bmp" => _pdf!.CreateImageFromBmp(bytes),
                _ => _pdf!.CreateImageFromTiff(bytes, 0),
            };
            source = ImageSource.FromImage(image);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or NotSupportedException or FormatException or OverflowException)
        {
            _report.Add(DocxDiagnostics.DocxImageNotDecoded, $"A picture cannot be decoded ({exception.Message}); it is left out.");
        }

        _images[bytes] = source;
        return source;
    }

    private void Table(ContainerBuilder container, DocxTable table, double width)
    {
        if (table.Rows.Count == 0)
        {
            return;
        }

        int headerRows = 0;
        while (headerRows < table.Rows.Count && table.Rows[headerRows].Header)
        {
            headerRows++;
        }

        // Cells a vertical merge covers, by row and grid column; a continuation with nothing to continue stays a cell. A merge does
        // not cross from the header rows into the body, which the builder cannot lay out.
        var covered = new HashSet<(int Row, int Column)>();
        var rowSpans = new Dictionary<DocxCell, int>(ReferenceEqualityComparer.Instance);
        for (int r = 0; r < table.Rows.Count; r++)
        {
            foreach (DocxCell cell in table.Rows[r].Cells)
            {
                if (cell.Merge != DocxMerge.Restart || covered.Contains((r, cell.Column)))
                {
                    continue;
                }

                int span = 1;
                int end = r < headerRows ? headerRows : table.Rows.Count;
                while (r + span < end && table.Rows[r + span].Cells.Find(c => c.Column == cell.Column && c.Merge == DocxMerge.Continue) is not null)
                {
                    for (int k = 0; k < Math.Max(cell.Span, 1); k++)
                    {
                        covered.Add((r + span, cell.Column + k));
                    }

                    span++;
                }

                rowSpans[cell] = span;
            }
        }

        // Grid columns: the grid as written, widened to the widest row, each at least a point.
        int columns = table.Grid.Count;
        var occupied = new List<bool[]>();
        int[] rowWidth = new int[table.Rows.Count];
        for (int r = 0; r < table.Rows.Count; r++)
        {
            foreach (DocxCell cell in table.Rows[r].Cells)
            {
                rowWidth[r] = Math.Max(rowWidth[r], cell.Column + cell.Span);
            }

            columns = Math.Max(columns, rowWidth[r]);
        }

        columns = Math.Max(columns, 1);
        var weights = new double[columns];
        double average = table.Grid.Count > 0 ? Math.Max(table.Grid.Average(), 1) : Math.Max(width / columns, 1);
        for (int c = 0; c < columns; c++)
        {
            weights[c] = c < table.Grid.Count ? Math.Max(table.Grid[c], 1) : average;
        }

        double total = weights.Sum();
        double tableWidth = width > 0 ? Math.Min(total, width) : total;

        TableElement element = container.Table(t =>
        {
            ColumnWidth[] widths = new ColumnWidth[columns];
            for (int c = 0; c < columns; c++)
            {
                widths[c] = ColumnWidth.Proportional(weights[c]);
            }

            t.Columns(widths);
            for (int r = 0; r < table.Rows.Count; r++)
            {
                DocxRow row = table.Rows[r];
                int rowIndex = r;
                bool header = r < headerRows;
                Action<RowBuilder> cells = b => Row(b, table, rowIndex, header, covered, rowSpans, columns, weights, total, tableWidth);
                RowElement rowElement = header ? t.Header(cells) : t.Row(cells);
                if (row.CantSplit)
                {
                    rowElement.KeepTogether();
                }

                if (row.MinHeight > 0)
                {
                    rowElement.MinHeight(row.MinHeight);
                }
            }
        });

        element.Width(tableWidth).Striped(false).HeaderBackground(null).RepeatHeaderRows(headerRows > 0).SpaceBefore(0).SpaceAfter(0);
        element.Border(table.Border is { } border ? new TableBorder(border.Width, border.Color ?? Black) : TableBorder.None);
        _ = table.Alignment switch
        {
            TextAlignment.Center => element.AlignCenter(),
            TextAlignment.Right => element.AlignRight(),
            _ => element.AlignLeft(),
        };
    }

    private void Row(RowBuilder builder, DocxTable table, int r, bool header, HashSet<(int, int)> covered, Dictionary<DocxCell, int> rowSpans, int columns, double[] weights, double total, double tableWidth)
    {
        int used = 0;
        for (int c = 0; c < columns; c++)
        {
            if (covered.Contains((r, c)))
            {
                used++;
            }
        }

        foreach (DocxCell cell in table.Rows[r].Cells)
        {
            if (covered.Contains((r, cell.Column)))
            {
                continue;
            }

            int span = Math.Min(cell.Span, columns - used);
            if (span < 1)
            {
                break;
            }

            double cellWidth = 0;
            for (int c = cell.Column; c < Math.Min(cell.Column + span, columns); c++)
            {
                cellWidth += weights[c] / total * tableWidth;
            }

            Action<ContainerBuilder> content = c => Blocks(c, cell.Blocks, Math.Max(cellWidth - 8, 1));
            CellElement element = header ? builder.HeaderCell(content) : builder.Cell(content);
            if (span > 1)
            {
                element.ColumnSpan(span);
            }

            if (rowSpans.TryGetValue(cell, out int rows) && rows > 1)
            {
                element.RowSpan(rows);
            }

            if (cell.Fill is { } fill)
            {
                element.Background(fill);
            }

            used += span;
        }

        for (; used < columns; used++)
        {
            _ = header ? builder.HeaderCell(string.Empty) : builder.Cell(string.Empty);
        }
    }

    /// <summary>Gives each paragraph that starts bookmarks an anchor id; bookmarks of an empty paragraph move to the next paragraph with text.</summary>
    private void AssignAnchors()
    {
        var pending = new List<string>();
        foreach (DocxSection section in _document.Sections)
        {
            Walk(section.Blocks, pending);
        }

        void Walk(List<DocxBlock> blocks, List<string> pending)
        {
            foreach (DocxBlock block in blocks)
            {
                switch (block)
                {
                    case DocxParagraph paragraph:
                        pending.AddRange(paragraph.Bookmarks);
                        if (pending.Count > 0 && HasText(paragraph.Inlines, 0, paragraph.Inlines.Count))
                        {
                            string id = pending[0];
                            _paragraphIds[paragraph] = id;
                            foreach (string name in pending)
                            {
                                _bookmarkTargets[name] = id;
                            }

                            pending.Clear();
                        }

                        break;
                    case DocxTable table:
                        foreach (DocxRow row in table.Rows)
                        {
                            foreach (DocxCell cell in row.Cells)
                            {
                                Walk(cell.Blocks, pending);
                            }
                        }

                        break;
                }
            }
        }
    }

    private string? FirstHeading()
    {
        foreach (DocxSection section in _document.Sections)
        {
            foreach (DocxBlock block in section.Blocks)
            {
                if (block is DocxParagraph { Heading: > 0 } paragraph)
                {
                    var text = new StringBuilder();
                    foreach (DocxInline inline in paragraph.Inlines)
                    {
                        if (inline is DocxText run)
                        {
                            text.Append(Shown(run));
                        }
                    }

                    string title = Collapse(text.ToString());
                    if (title.Length > 0)
                    {
                        return title;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>The text of a header or footer part, placed left, center and right.</summary>
    private HeaderText? HeaderFooter(Dictionary<string, string> references, string type)
    {
        if (!references.TryGetValue(type, out string? id) || !_document.HeaderFooters.TryGetValue(id, out List<DocxBlock>? blocks))
        {
            return null;
        }

        var result = new HeaderText();
        int lines = 0;
        foreach (DocxBlock block in blocks)
        {
            switch (block)
            {
                case DocxParagraph paragraph:
                    if (AddLine(result, paragraph))
                    {
                        lines++;
                    }

                    break;
                case DocxTable table:
                    foreach (DocxRow row in table.Rows)
                    {
                        for (int c = 0; c < row.Cells.Count; c++)
                        {
                            int slot = row.Cells.Count == 1 ? 0 : row.Cells.Count == 2 ? (c == 0 ? 0 : 2) : Math.Min(c, 2);
                            foreach (DocxBlock inner in row.Cells[c].Blocks)
                            {
                                if (inner is DocxParagraph cellParagraph && AddSegments(result, cellParagraph, slot))
                                {
                                    lines++;
                                }
                            }
                        }
                    }

                    break;
            }
        }

        if (lines > 1)
        {
            _report.Ignored("multi-line headers and footers (set on one line)");
        }

        return result.IsEmpty ? null : result;
    }

    /// <summary>Adds a paragraph: tab-separated parts go left, center and right; a single part goes where the paragraph is aligned.</summary>
    private bool AddLine(HeaderText result, DocxParagraph paragraph)
    {
        List<List<object>> segments = Segments(paragraph);
        if (segments.TrueForAll(static s => s.Count == 0))
        {
            return false;
        }

        result.Style ??= TextStyleOf(FirstProps(paragraph) ?? paragraph.Run);
        if (segments.Count == 1)
        {
            int slot = paragraph.Props.Alignment switch
            {
                TextAlignment.Center => 1,
                TextAlignment.Right => 2,
                _ => 0,
            };
            result.Add(slot, segments[0]);
        }
        else
        {
            for (int index = 0; index < segments.Count; index++)
            {
                result.Add(Math.Min(index, 2), segments[index]);
            }
        }

        return true;
    }

    private bool AddSegments(HeaderText result, DocxParagraph paragraph, int slot)
    {
        List<object> parts = [.. Segments(paragraph).SelectMany(static s => s)];
        if (parts.Count == 0)
        {
            return false;
        }

        result.Style ??= TextStyleOf(FirstProps(paragraph) ?? paragraph.Run);
        result.Add(slot, parts);
        return true;
    }

    private static RunProps? FirstProps(DocxParagraph paragraph)
    {
        foreach (DocxInline inline in paragraph.Inlines)
        {
            if (inline is DocxText { Text.Length: > 0 } run && run.Text.Trim().Length > 0)
            {
                return run.Props;
            }
        }

        return null;
    }

    /// <summary>The paragraph's content split at tabs: literal strings and page fields.</summary>
    private static List<List<object>> Segments(DocxParagraph paragraph)
    {
        var segments = new List<List<object>> { new() };
        foreach (DocxInline inline in paragraph.Inlines)
        {
            if (inline is not DocxText run)
            {
                if (inline is DocxLineBreak)
                {
                    segments[^1].Add(" ");
                }

                continue;
            }

            switch (run.Field)
            {
                case "PAGE":
                    segments[^1].Add(PageField.Number);
                    continue;
                case "NUMPAGES" or "SECTIONPAGES":
                    segments[^1].Add(PageField.Count);
                    continue;
            }

            string text = run.Props.Caps == true ? run.Text.ToUpper(CultureInfo.InvariantCulture) : run.Text;
            string[] parts = text.Split('\t');
            for (int index = 0; index < parts.Length; index++)
            {
                if (index > 0)
                {
                    segments.Add([]);
                }

                if (parts[index].Length > 0)
                {
                    segments[^1].Add(parts[index]);
                }
            }
        }

        return segments;
    }

    private static void Fill(HeaderFooterBuilder builder, HeaderText? text, double offset)
    {
        builder.Offset(Math.Max(offset, 0));
        if (text is null)
        {
            return;
        }

        if (text.Style is { } style)
        {
            builder.Style(style);
        }

        if (text.Text(0) is { } left)
        {
            builder.Left(left);
        }

        if (text.Text(1) is { } center)
        {
            builder.Center(center);
        }

        if (text.Text(2) is { } right)
        {
            builder.Right(right);
        }
    }

    private sealed record ListNode(int NumId, int Level, DocxListLevel Format, int Start)
    {
        public List<ListItemNode> Items { get; } = [];
    }

    private sealed record ListItemNode(DocxParagraph Paragraph)
    {
        public List<ListNode> Children { get; } = [];
    }

    /// <summary>The three slots of a header or footer line, each a sequence of literal strings and page fields.</summary>
    private sealed class HeaderText
    {
        private readonly List<object>[] _slots = [[], [], []];

        public Style? Style { get; set; }

        public bool IsEmpty => Array.TrueForAll(_slots, static s => s.Count == 0);

        public void Add(int slot, List<object> parts)
        {
            if (parts.Count == 0)
            {
                return;
            }

            if (_slots[slot].Count > 0)
            {
                _slots[slot].Add(" ");
            }

            _slots[slot].AddRange(parts);
        }

        public PageText? Text(int slot)
        {
            List<object> parts = _slots[slot];
            if (parts.Count == 0)
            {
                return null;
            }

            var text = new PageText(0, parts.Count);
            foreach (object part in parts)
            {
                if (part is PageField field)
                {
                    text.AppendFormatted(field);
                }
                else
                {
                    text.AppendLiteral((string)part);
                }
            }

            return text;
        }
    }
}
