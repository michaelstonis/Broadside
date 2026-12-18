using System.Text;
using Broadside.Diagnostics;
using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>
/// Reads one story part (the main document, a header or a footer) into the intermediate model: blocks, paragraphs with resolved
/// properties and inline content, tables, pictures and, for the main document, sections. Content it does not support is reported and
/// left out; tracked changes are read as accepted.
/// </summary>
/// <remarks>
/// ISO/IEC 29500-1 §17.2 (main document story), §17.3 (paragraphs and runs), §17.4 (tables), §17.6 (sections), §17.10 (headers and
/// footers), §17.13.5 (revisions), §17.16 (fields and hyperlinks), §17.5.2 (content controls); §20.4 (DrawingML pictures in
/// WordprocessingML).
/// </remarks>
internal sealed class DocxReader
{
    private const string MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private const string Math = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private const string Decorative = "http://schemas.microsoft.com/office/drawing/2017/decorative";
    private const string TabText = "\t";

    private readonly DocxXml _xml;
    private readonly DocxPackage _package;
    private readonly DocxStyles _styles;
    private readonly DocxReport _report;
    private readonly DocxDocument _document;
    private readonly Dictionary<string, DocxRelationship> _relationships;
    private readonly Dictionary<string, byte[]?> _images;
    private readonly bool _story;
    private readonly Stack<Field> _fields = new();
    private readonly List<string> _pendingBookmarks = [];
    private DocxSectionProps? _sectionEnd;

    private DocxReader(DocxXml xml, DocxPackage package, DocxStyles styles, DocxDocument document, Dictionary<string, DocxRelationship> relationships, Dictionary<string, byte[]?> images, bool headerFooter)
    {
        _xml = xml;
        _package = package;
        _styles = styles;
        _report = package.Report;
        _document = document;
        _relationships = relationships;
        _images = images;
        _story = !headerFooter;
    }

    /// <summary>Reads the main document part <paramref name="part"/> into <paramref name="document"/>'s sections.</summary>
    public static void ReadMain(DocxPackage package, string part, DocxStyles styles, DocxDocument document, Dictionary<string, DocxRelationship> relationships, Dictionary<string, byte[]?> images)
    {
        using DocxXml xml = package.OpenXml(part) ?? throw new InvalidDataException($"The main document part /{part} cannot be read, so there is nothing to convert.");

        var reader = new DocxReader(xml, package, styles, document, relationships, images, headerFooter: false);
        var blocks = new List<DocxBlock>();
        DocxSectionProps? last = null;
        xml.Run(() =>
        {
            if (!xml.MoveToRoot())
            {
                return;
            }

            int root = xml.Begin();
            while (xml.Child(root))
            {
                if (xml.IsW("body"))
                {
                    int body = xml.Begin();
                    while (xml.Child(body))
                    {
                        if (xml.IsW("sectPr"))
                        {
                            last = reader.ReadSection();
                        }
                        else
                        {
                            reader.ReadBlock(blocks, props =>
                            {
                                document.Sections.Add(new DocxSection { Props = props, Blocks = [.. blocks] });
                                blocks.Clear();
                            });
                        }
                    }
                }
                else
                {
                    xml.Skip();
                }
            }
        });

        document.Sections.Add(new DocxSection { Props = last ?? new DocxSectionProps(), Blocks = [.. blocks] });
    }

    /// <summary>Reads a header or footer part into blocks, or returns null when it cannot be read.</summary>
    public static List<DocxBlock>? ReadHeaderFooter(DocxPackage package, string part, DocxStyles styles, DocxDocument document, Dictionary<string, byte[]?> images)
    {
        Dictionary<string, DocxRelationship> relationships = package.Relationships(part);
        using DocxXml? xml = package.OpenXml(part);
        if (xml is null)
        {
            return null;
        }

        var reader = new DocxReader(xml, package, styles, document, relationships, images, headerFooter: true);
        var blocks = new List<DocxBlock>();
        xml.Run(() =>
        {
            if (!xml.MoveToRoot())
            {
                return;
            }

            int root = xml.Begin();
            while (xml.Child(root))
            {
                reader.ReadBlock(blocks, null);
            }
        });

        return blocks;
    }

    /// <summary>Reads one block-level element into <paramref name="blocks"/>; a paragraph that ends a section calls <paramref name="sectionEnd"/> after it is added.</summary>
    private void ReadBlock(List<DocxBlock> blocks, Action<DocxSectionProps>? sectionEnd)
    {
        XmlName name = Name();
        switch (name)
        {
            case { W: true, Local: "p" }:
                _sectionEnd = null;
                blocks.Add(ReadParagraph(sectionEnd is not null));
                if (_sectionEnd is { } ended)
                {
                    _sectionEnd = null;
                    sectionEnd!(ended);
                }

                return;
            case { W: true, Local: "tbl" }:
                blocks.Add(ReadTable());
                return;
            case { W: true, Local: "sdt" }:
                ReadContentControl(() => ReadBlock(blocks, sectionEnd));
                return;
            case { W: true, Local: "customXml" }:
                ReadChildren(() => ReadBlock(blocks, sectionEnd));
                return;
            case { W: true, Local: "bookmarkStart" }:
                AddBookmark(_pendingBookmarks);
                break;
            case { W: true, Local: "altChunk" }:
                Dropped("w:altChunk", "imported content (altChunk)");
                break;
            case { W: true, Local: "commentRangeStart" or "commentRangeEnd" }:
                Comments();
                break;
            case { Namespace: Math }:
                Dropped("m:" + name.Local, "equations");
                break;
            case { Namespace: MarkupCompatibility, Local: "AlternateContent" }:
                Dropped("mc:AlternateContent", "alternate content (text boxes and shapes)");
                break;
        }

        _xml.Skip();
    }

    private DocxParagraph ReadParagraph(bool sections)
    {
        ParaProps direct = ParaProps.Empty;
        DocxParagraph? paragraph = null;
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (paragraph is null && _xml.IsW("pPr"))
            {
                direct = DocxStyles.ReadParagraph(_xml, _report, sections ? _ => _sectionEnd = ReadSection() : null);
                continue;
            }

            paragraph ??= NewParagraph(direct);
            ReadInline(paragraph, null);
        }

        paragraph ??= NewParagraph(direct);
        return paragraph;
    }

    private DocxParagraph NewParagraph(ParaProps direct)
    {
        (ParaProps style, RunProps run, int heading) = _styles.Paragraph(direct.StyleId);
        ParaProps props = style.Overlay(direct);
        if (direct.OutlineLevel is int outline)
        {
            heading = outline is >= 0 and <= 5 ? outline + 1 : 0;
        }

        var paragraph = new DocxParagraph
        {
            Props = props,
            Run = run,
            Heading = heading,
            NumId = props.NumId ?? 0,
            Level = System.Math.Clamp(props.Level ?? 0, 0, 8),
        };

        paragraph.Bookmarks.AddRange(_pendingBookmarks);
        _pendingBookmarks.Clear();
        return paragraph;
    }

    /// <summary>Reads one element inside a paragraph (a run or a container of runs), consuming it.</summary>
    private void ReadInline(DocxParagraph paragraph, DocxLink? link)
    {
        XmlName name = Name();
        switch (name)
        {
            case { W: true, Local: "r" }:
                ReadRun(paragraph, link);
                return;
            case { W: true, Local: "hyperlink" }:
                DocxLink? target = Hyperlink();
                ReadChildren(() => ReadInline(paragraph, target ?? link));
                return;
            case { W: true, Local: "fldSimple" }:
                ReadSimpleField(paragraph, link);
                return;
            case { W: true, Local: "ins" or "moveTo" }:
                TrackedChanges();
                ReadChildren(() => ReadInline(paragraph, link));
                return;
            case { W: true, Local: "del" or "moveFrom" }:
                TrackedChanges();
                break;
            case { W: true, Local: "smartTag" or "customXml" or "dir" or "bdo" }:
                ReadChildren(() => ReadInline(paragraph, link));
                return;
            case { W: true, Local: "sdt" }:
                ReadContentControl(() => ReadInline(paragraph, link));
                return;
            case { W: true, Local: "bookmarkStart" }:
                AddBookmark(paragraph.Bookmarks);
                break;
            case { W: true, Local: "commentRangeStart" or "commentRangeEnd" }:
                Comments();
                break;
            case { W: true, Local: "subDoc" }:
                Dropped("w:subDoc", "subdocuments");
                break;
            case { Namespace: Math }:
                Dropped("m:" + name.Local, "equations");
                break;
            case { Namespace: MarkupCompatibility, Local: "AlternateContent" }:
                Dropped("mc:AlternateContent", "alternate content (text boxes and shapes)");
                break;
        }

        _xml.Skip();
    }

    private void ReadRun(DocxParagraph paragraph, DocxLink? link)
    {
        RunProps? props = null;
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (props is null && _xml.IsW("rPr"))
            {
                RunProps direct = DocxStyles.ReadRun(_xml, _report);
                props = Resolve(paragraph, direct);
                continue;
            }

            props ??= Resolve(paragraph, RunProps.Empty);
            XmlName name = Name();
            switch (name)
            {
                case { W: true, Local: "t" }:
                    AddText(paragraph, _xml.ReadText(), props, link);
                    continue;
                case { W: true, Local: "tab" or "ptab" }:
                    _report.Ignored("tab stops (a tab is set as spaces)");
                    AddText(paragraph, TabText, props, link);
                    break;
                case { W: true, Local: "br" }:
                    switch (_xml.Attr("type"))
                    {
                        case "page" when _story:
                            if (Visible(props))
                            {
                                paragraph.Inlines.Add(DocxPageBreak.Instance);
                            }

                            break;
                        case "column":
                            _report.Ignored("column breaks (set as line breaks)");
                            AddBreak(paragraph, props);
                            break;
                        default:
                            AddBreak(paragraph, props);
                            break;
                    }

                    break;
                case { W: true, Local: "cr" }:
                    AddBreak(paragraph, props);
                    break;
                case { W: true, Local: "noBreakHyphen" }:
                    AddText(paragraph, "‑", props, link);
                    break;
                case { W: true, Local: "softHyphen" }:
                    AddText(paragraph, "­", props, link);
                    break;
                case { W: true, Local: "sym" }:
                    _report.Ignored("symbol characters (w:sym)");
                    break;
                case { W: true, Local: "drawing" }:
                    if (!Visible(props))
                    {
                        break;
                    }

                    if (ReadDrawing() is { } image)
                    {
                        paragraph.Inlines.Add(image);
                    }

                    continue;
                case { W: true, Local: "pict" or "object" }:
                    Dropped("w:" + name.Local, "VML pictures, shapes and embedded objects");
                    break;
                case { W: true, Local: "fldChar" }:
                    FieldCharacter(paragraph, props);
                    break;
                case { W: true, Local: "instrText" }:
                    string instruction = _xml.ReadText();
                    if (_fields.TryPeek(out Field? field) && !field.InResult)
                    {
                        field.Instruction.Append(instruction);
                    }

                    continue;
                case { W: true, Local: "footnoteReference" or "endnoteReference" }:
                    _report.Add(DocxDiagnostics.DocxNotesDropped, "The document has footnotes or endnotes; their references and text are left out.", "notes");
                    break;
                case { W: true, Local: "commentReference" }:
                    Comments();
                    break;
                case { Namespace: MarkupCompatibility, Local: "AlternateContent" }:
                    Dropped("mc:AlternateContent", "alternate content (text boxes and shapes)");
                    break;
            }

            _xml.Skip();
        }
    }

    private RunProps Resolve(DocxParagraph paragraph, RunProps direct)
    {
        RunProps props = paragraph.Run;
        if (direct.StyleId is { } style)
        {
            props = props.Overlay(_styles.Character(style));
        }

        return props.Overlay(direct);
    }

    private static bool Visible(RunProps props) => props.Hidden != true;

    private void AddText(DocxParagraph paragraph, string text, RunProps props, DocxLink? link)
    {
        if (text.Length == 0 || !Visible(props))
        {
            return;
        }

        string? field = null;
        if (_fields.Count > 0)
        {
            foreach (Field open in _fields)
            {
                if (!open.InResult)
                {
                    // Text inside a field's instruction, which is not shown.
                    return;
                }
            }

            Field innermost = _fields.Peek();
            innermost.HasResult = true;
            field = innermost.Name;
        }

        paragraph.Inlines.Add(new DocxText { Text = text, Props = props, Link = link, Field = field });
    }

    private void AddBreak(DocxParagraph paragraph, RunProps props)
    {
        if (Visible(props) && (_fields.Count == 0 || _fields.Peek().InResult))
        {
            paragraph.Inlines.Add(DocxLineBreak.Instance);
        }
    }

    private void FieldCharacter(DocxParagraph paragraph, RunProps props)
    {
        switch (_xml.Attr("fldCharType"))
        {
            case "begin":
                if (_fields.Count < 32)
                {
                    _fields.Push(new Field());
                }

                break;
            case "separate":
                if (_fields.TryPeek(out Field? field))
                {
                    field.InResult = true;
                }

                break;
            case "end":
                if (_fields.TryPop(out Field? ended) && !ended.HasResult && ended.Name is "PAGE" or "NUMPAGES" or "SECTIONPAGES")
                {
                    paragraph.Inlines.Add(new DocxText { Text = string.Empty, Props = props, Field = ended.Name });
                }

                break;
        }
    }

    private void ReadSimpleField(DocxParagraph paragraph, DocxLink? link)
    {
        var field = new Field { InResult = true };
        field.Instruction.Append(_xml.Attr("instr"));
        _fields.Push(field);
        ReadChildren(() => ReadInline(paragraph, link));
        _fields.Pop();
        if (!field.HasResult && field.Name is "PAGE" or "NUMPAGES" or "SECTIONPAGES")
        {
            paragraph.Inlines.Add(new DocxText { Text = string.Empty, Props = paragraph.Run, Field = field.Name });
        }
    }

    private DocxLink? Hyperlink()
    {
        string? anchor = _xml.Attr("anchor");
        string? id = _xml.Attr("id", DocxPackage.R);
        if (id is not null)
        {
            if (_relationships.TryGetValue(id, out DocxRelationship? relationship) && relationship.External)
            {
                string target = anchor is null ? relationship.Target : relationship.Target + "#" + anchor;
                if (Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    return new DocxLink(uri, null);
                }

                _report.Add(DocxDiagnostics.DocxLinkDropped, $"The hyperlink target '{Truncate(target)}' is not an http, https or mailto URI; its text is kept without the link.", "scheme:" + target);
                return null;
            }

            _report.Add(DocxDiagnostics.DocxLinkDropped, $"The hyperlink relationship '{Truncate(id)}' is missing or not external; its text is kept without the link.", "rel:" + id);
            return null;
        }

        return anchor is { Length: > 0 } ? new DocxLink(null, anchor) : null;
    }

    private void AddBookmark(List<string> bookmarks)
    {
        string? name = _xml.Attr("name");
        if (_story && name is { Length: > 0 } && name != "_GoBack" && _document.Bookmarks.Add(name))
        {
            bookmarks.Add(name);
        }
    }

    private DocxTable ReadTable()
    {
        var table = new DocxTable();
        string? style = null;
        DocxBorder? direct = null;
        bool none = false;
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (_xml.IsW("tblPr"))
            {
                int inner = _xml.Begin();
                while (_xml.Child(inner))
                {
                    if (_xml.IsW("tblStyle"))
                    {
                        style = _xml.Attr("val");
                    }
                    else if (_xml.IsW("tblBorders"))
                    {
                        direct = DocxStyles.ReadBorders(_xml, out none);
                        continue;
                    }
                    else if (_xml.IsW("jc"))
                    {
                        table.Alignment = _xml.Attr("val") switch
                        {
                            "center" => TextAlignment.Center,
                            "right" or "end" => TextAlignment.Right,
                            _ => TextAlignment.Left,
                        };
                    }

                    _xml.Skip();
                }
            }
            else if (_xml.IsW("tblGrid"))
            {
                int inner = _xml.Begin();
                while (_xml.Child(inner))
                {
                    if (_xml.IsW("gridCol"))
                    {
                        table.Grid.Add(System.Math.Clamp(DocxValues.Twips(_xml.Attr("w")) ?? 0, 0, 14_400));
                    }

                    _xml.Skip();
                }
            }
            else
            {
                ReadTableChild(table);
            }
        }

        table.Border = direct ?? (none ? null : _styles.TableBorder(style));
        return table;
    }

    private void ReadTableChild(DocxTable table)
    {
        if (_xml.IsW("tr"))
        {
            table.Rows.Add(ReadRow());
        }
        else if (_xml.IsW("sdt"))
        {
            ReadContentControl(() => ReadTableChild(table));
        }
        else if (_xml.IsW("customXml"))
        {
            ReadChildren(() => ReadTableChild(table));
        }
        else
        {
            _xml.Skip();
        }
    }

    private DocxRow ReadRow()
    {
        var row = new DocxRow();
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (_xml.IsW("trPr"))
            {
                int inner = _xml.Begin();
                while (_xml.Child(inner))
                {
                    if (_xml.IsW("tblHeader"))
                    {
                        row.Header = DocxValues.OnOff(_xml.Attr("val"));
                    }
                    else if (_xml.IsW("cantSplit"))
                    {
                        row.CantSplit = DocxValues.OnOff(_xml.Attr("val"));
                    }
                    else if (_xml.IsW("trHeight"))
                    {
                        row.MinHeight = System.Math.Clamp(DocxValues.Twips(_xml.Attr("val")) ?? 0, 0, 1440);
                    }
                    else if (_xml.IsW("gridBefore") || _xml.IsW("gridAfter"))
                    {
                        _report.Ignored("rows that skip grid columns (gridBefore, gridAfter)");
                    }

                    _xml.Skip();
                }
            }
            else
            {
                ReadRowChild(row);
            }
        }

        int column = 0;
        foreach (DocxCell cell in row.Cells)
        {
            cell.Column = column;
            column += cell.Span;
        }

        return row;
    }

    private void ReadRowChild(DocxRow row)
    {
        if (_xml.IsW("tc"))
        {
            row.Cells.Add(ReadCell());
        }
        else if (_xml.IsW("sdt"))
        {
            ReadContentControl(() => ReadRowChild(row));
        }
        else if (_xml.IsW("customXml"))
        {
            ReadChildren(() => ReadRowChild(row));
        }
        else
        {
            _xml.Skip();
        }
    }

    private DocxCell ReadCell()
    {
        var cell = new DocxCell();
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (_xml.IsW("tcPr"))
            {
                int inner = _xml.Begin();
                while (_xml.Child(inner))
                {
                    if (_xml.IsW("gridSpan"))
                    {
                        cell.Span = (int)System.Math.Clamp(DocxValues.Integer(_xml.Attr("val")) ?? 1, 1, 64);
                    }
                    else if (_xml.IsW("vMerge"))
                    {
                        cell.Merge = _xml.Attr("val") == "restart" ? DocxMerge.Restart : DocxMerge.Continue;
                    }
                    else if (_xml.IsW("shd"))
                    {
                        cell.Fill = DocxValues.Color(_xml.Attr("fill"));
                    }
                    else if (_xml.IsW("tcBorders"))
                    {
                        _report.Ignored("cell borders");
                    }
                    else if (_xml.IsW("vAlign"))
                    {
                        _report.Ignored("vertical alignment in cells");
                    }

                    _xml.Skip();
                }
            }
            else
            {
                ReadBlock(cell.Blocks, null);
            }
        }

        return cell;
    }

    /// <summary>Reads a <c>w:sectPr</c> (positioned on it) and consumes it.</summary>
    private DocxSectionProps ReadSection()
    {
        var props = new DocxSectionProps();
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (_xml.Reader.NamespaceURI != DocxPackage.W)
            {
                _xml.Skip();
                continue;
            }

            switch (_xml.Reader.LocalName)
            {
                case "pgSz":
                    props.Width = PageMeasure(_xml.Attr("w"), props.Width);
                    props.Height = PageMeasure(_xml.Attr("h"), props.Height);
                    break;
                case "pgMar":
                    props.Top = System.Math.Abs(DocxValues.Twips(_xml.Attr("top")) ?? props.Top);
                    props.Bottom = System.Math.Abs(DocxValues.Twips(_xml.Attr("bottom")) ?? props.Bottom);
                    props.Left = System.Math.Max(DocxValues.Twips(_xml.Attr("left") ?? _xml.Attr("start")) ?? props.Left, 0);
                    props.Right = System.Math.Max(DocxValues.Twips(_xml.Attr("right") ?? _xml.Attr("end")) ?? props.Right, 0);
                    props.HeaderDistance = System.Math.Max(DocxValues.Twips(_xml.Attr("header")) ?? props.HeaderDistance, 0);
                    props.FooterDistance = System.Math.Max(DocxValues.Twips(_xml.Attr("footer")) ?? props.FooterDistance, 0);
                    if ((DocxValues.Twips(_xml.Attr("gutter")) ?? 0) != 0)
                    {
                        _report.Ignored("gutter margins");
                    }

                    break;
                case "type":
                    props.BreakType = _xml.Attr("val");
                    break;
                case "titlePg":
                    props.TitlePage = DocxValues.OnOff(_xml.Attr("val"));
                    break;
                case "headerReference" or "footerReference":
                    if (_xml.Attr("id", DocxPackage.R) is { } id)
                    {
                        Dictionary<string, string> map = _xml.Reader.LocalName == "headerReference" ? props.Headers : props.Footers;
                        map[_xml.Attr("type") ?? "default"] = id;
                    }

                    break;
                case "cols":
                    if (DocxValues.Integer(_xml.Attr("num")) is > 1)
                    {
                        _report.Ignored("multiple text columns");
                    }

                    break;
                case "lnNumType":
                    _report.Ignored("line numbering");
                    break;
                case "pgNumType" when _xml.Reader.HasAttributes:
                    _report.Ignored("page number formats and restarts");
                    break;
                case "pgBorders":
                    _report.Ignored("page borders");
                    break;
                case "vAlign":
                    _report.Ignored("vertical alignment of the page");
                    break;
            }

            _xml.Skip();
        }

        // Margins that leave no room for content are reduced so the page keeps at least a quarter of each dimension.
        props.Width = System.Math.Max(props.Width, 72);
        props.Height = System.Math.Max(props.Height, 72);
        if (props.Left + props.Right > props.Width * 0.75)
        {
            props.Left = props.Right = props.Width * 0.125;
        }

        if (props.Top + props.Bottom > props.Height * 0.75)
        {
            props.Top = props.Bottom = props.Height * 0.125;
        }

        return props;
    }

    private static double PageMeasure(string? value, double fallback) => DocxValues.Twips(value) is double points && points >= 72 ? System.Math.Min(points, 14_400) : fallback;

    /// <summary>Reads a <c>w:drawing</c> (positioned on it), consuming it: a picture, or null with a diagnostic.</summary>
    private DocxImage? ReadDrawing()
    {
        var drawing = new Drawing();
        ScanDrawing(_xml.Begin(), drawing);
        if (!_story)
        {
            Dropped("w:drawing", "pictures in headers and footers");
            return null;
        }

        if (drawing.Anchored)
        {
            _report.Add(DocxDiagnostics.DocxFloatPlacedInline, "A floating picture is placed inline, as its own block, where it is anchored.", "float");
        }

        if (drawing.Embed is null)
        {
            if (drawing.Link is not null)
            {
                _report.Add(DocxDiagnostics.DocxImageNotDecoded, "A picture is linked to an external file, which is never fetched; it is left out.", "link");
                return null;
            }

            string kind = drawing.Uri switch
            {
                null => "drawings",
                _ when drawing.Uri.Contains("chart", StringComparison.OrdinalIgnoreCase) => "charts",
                _ when drawing.Uri.Contains("diagram", StringComparison.OrdinalIgnoreCase) => "SmartArt diagrams",
                _ when drawing.Uri.Contains("wordprocessingShape", StringComparison.Ordinal) => "shapes and text boxes",
                _ when drawing.Uri.Contains("wordprocessingGroup", StringComparison.Ordinal) || drawing.Uri.Contains("wordprocessingCanvas", StringComparison.Ordinal) => "drawing groups and canvases",
                _ => "drawings",
            };
            Dropped("w:drawing (" + kind + ")", kind);
            return null;
        }

        if (!_relationships.TryGetValue(drawing.Embed, out DocxRelationship? relationship) || relationship.External)
        {
            _report.Add(DocxDiagnostics.DocxPartMissing, $"The picture relationship '{Truncate(drawing.Embed)}' is missing; the picture is left out.", "image:" + drawing.Embed);
            return null;
        }

        if (!_images.TryGetValue(relationship.Target, out byte[]? bytes))
        {
            bytes = _package.Read(relationship.Target);
            _images[relationship.Target] = bytes;
        }

        if (bytes is null)
        {
            return null;
        }

        if (DocxImages.FormatOf(bytes) is null)
        {
            _report.Add(DocxDiagnostics.DocxImageNotDecoded, $"The picture /{relationship.Target} is not a PNG, JPEG, GIF, BMP or TIFF image; it is left out.", "format:" + relationship.Target);
            return null;
        }

        return new DocxImage
        {
            Bytes = bytes,
            Width = System.Math.Clamp(drawing.Width, 1, 14_400),
            Height = System.Math.Clamp(drawing.Height, 1, 14_400),
            Alt = string.IsNullOrWhiteSpace(drawing.Description) ? null : drawing.Description.Trim(),
            Decorative = drawing.Decorative,
        };
    }

    private void ScanDrawing(int depth, Drawing drawing)
    {
        while (_xml.Child(depth))
        {
            string ns = _xml.Reader.NamespaceURI;
            switch (_xml.Reader.LocalName)
            {
                case "anchor" when ns == DocxPackage.WP:
                    drawing.Anchored = true;
                    break;
                case "extent" when ns == DocxPackage.WP:
                    drawing.Width = (DocxValues.Integer(_xml.Reader.GetAttribute("cx")) ?? 0) / 12700.0;
                    drawing.Height = (DocxValues.Integer(_xml.Reader.GetAttribute("cy")) ?? 0) / 12700.0;
                    _xml.Skip();
                    continue;
                case "docPr" when ns == DocxPackage.WP:
                    drawing.Description = _xml.Reader.GetAttribute("descr");
                    break;
                case "decorative" when ns == Decorative:
                    drawing.Decorative = DocxValues.OnOff(_xml.Reader.GetAttribute("val"));
                    _xml.Skip();
                    continue;
                case "graphicData" when ns == DocxPackage.A:
                    drawing.Uri = _xml.Reader.GetAttribute("uri");
                    break;
                case "blip" when ns == DocxPackage.A:
                    drawing.Embed ??= _xml.Attr("embed", DocxPackage.R);
                    drawing.Link ??= _xml.Attr("link", DocxPackage.R);
                    _xml.Skip();
                    continue;
            }

            ScanDrawing(_xml.Begin(), drawing);
        }
    }

    private void ReadContentControl(Action child)
    {
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            if (_xml.IsW("sdtContent"))
            {
                ReadChildren(child);
            }
            else
            {
                _xml.Skip();
            }
        }
    }

    /// <summary>Walks the children of the current element, calling <paramref name="child"/> for each (which consumes it).</summary>
    private void ReadChildren(Action child)
    {
        int depth = _xml.Begin();
        while (_xml.Child(depth))
        {
            child();
        }
    }

    private void Dropped(string element, string what) =>
        _report.Add(DocxDiagnostics.DocxContentDropped, $"The document has {what} ({element}), which the conversion does not support; they are left out.", element);

    private void TrackedChanges() =>
        _report.Add(DocxDiagnostics.DocxTrackedChangesAccepted, "The document has tracked changes; it is shown as if they were accepted.", "revisions");

    private void Comments() =>
        _report.Add(DocxDiagnostics.DocxCommentsDropped, "The document has comments; they are left out.", "comments");

    private XmlName Name() => new(_xml.Reader.LocalName, _xml.Reader.NamespaceURI);

    private static string Truncate(string text) => text.Length <= 80 ? text : string.Concat(text.AsSpan(0, 77), "...");

    /// <summary>An element's name, for pattern matching.</summary>
    private readonly record struct XmlName(string Local, string Namespace)
    {
        public bool W => Namespace == DocxPackage.W;
    }

    /// <summary>A complex or simple field being read.</summary>
    private sealed class Field
    {
        public StringBuilder Instruction { get; } = new();

        public bool InResult { get; set; }

        public bool HasResult { get; set; }

        /// <summary>Gets the field's name: the first word of its instruction, in capitals.</summary>
        public string Name
        {
            get
            {
                string text = Instruction.ToString().Trim();
                int space = text.IndexOfAny([' ', '\t', '\\']);
                return (space < 0 ? text : text[..space]).ToUpperInvariant();
            }
        }
    }

    /// <summary>What a drawing holds, collected from its elements.</summary>
    private sealed class Drawing
    {
        public bool Anchored { get; set; }

        public double Width { get; set; }

        public double Height { get; set; }

        public string? Description { get; set; }

        public bool Decorative { get; set; }

        public string? Uri { get; set; }

        public string? Embed { get; set; }

        public string? Link { get; set; }
    }
}
