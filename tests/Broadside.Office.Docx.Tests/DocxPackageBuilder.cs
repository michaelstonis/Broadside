using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Broadside.Office.Docx.Tests;

/// <summary>
/// Writes WordprocessingML packages for the tests from XML written in the tests themselves: no third-party file is involved. The
/// defaults are a styles part (Arial 11 pt, the Normal, heading, list and table styles Word writes), a numbering part with a bullet list
/// (1) and a decimal list with lettered and Roman sub-levels (2), core properties with a title and a language, and a Letter page.
/// </summary>
/// <remarks>ISO/IEC 29500-2 §9 (packages), ISO/IEC 29500-1 §17 (WordprocessingML).</remarks>
internal sealed class DocxPackageBuilder
{
    public const string Namespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" " +
        "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" " +
        "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" " +
        "xmlns:adec=\"http://schemas.microsoft.com/office/drawing/2017/decorative\"";

    public const string DefaultSection =
        "<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr>";

    public const string DefaultStyles =
        "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Arial\" w:hAnsi=\"Arial\"/><w:sz w:val=\"22\"/><w:lang w:val=\"en-US\"/></w:rPr></w:rPrDefault>" +
        "<w:pPrDefault><w:pPr><w:spacing w:after=\"160\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
        "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:pPr><w:keepNext/><w:spacing w:before=\"240\" w:after=\"120\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:b/><w:sz w:val=\"32\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"Heading1\"/><w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:sz w:val=\"28\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Heading3\"><w:name w:val=\"heading 3\"/><w:basedOn w:val=\"Normal\"/><w:rPr><w:b/><w:i/><w:sz w:val=\"24\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Title\"><w:name w:val=\"Title\"/><w:basedOn w:val=\"Normal\"/><w:rPr><w:sz w:val=\"56\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"ListParagraph\"><w:name w:val=\"List Paragraph\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:spacing w:after=\"0\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Quote\"><w:name w:val=\"Quote\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:jc w:val=\"center\"/></w:pPr><w:rPr><w:i/><w:color w:val=\"404040\"/></w:rPr></w:style>" +
        "<w:style w:type=\"character\" w:default=\"1\" w:styleId=\"DefaultParagraphFont\"><w:name w:val=\"Default Paragraph Font\"/></w:style>" +
        "<w:style w:type=\"character\" w:styleId=\"Strong\"><w:name w:val=\"Strong\"/><w:rPr><w:b/></w:rPr></w:style>" +
        "<w:style w:type=\"character\" w:styleId=\"Hyperlink\"><w:name w:val=\"Hyperlink\"/><w:rPr><w:color w:val=\"0563C1\"/><w:u w:val=\"single\"/></w:rPr></w:style>" +
        "<w:style w:type=\"table\" w:default=\"1\" w:styleId=\"TableNormal\"><w:name w:val=\"Normal Table\"/></w:style>" +
        "<w:style w:type=\"table\" w:styleId=\"TableGrid\"><w:name w:val=\"Table Grid\"/><w:basedOn w:val=\"TableNormal\"/><w:tblPr><w:tblBorders><w:top w:val=\"single\" w:sz=\"4\" w:color=\"000000\"/><w:left w:val=\"single\" w:sz=\"4\"/><w:bottom w:val=\"single\" w:sz=\"4\"/><w:right w:val=\"single\" w:sz=\"4\"/><w:insideH w:val=\"single\" w:sz=\"4\"/><w:insideV w:val=\"single\" w:sz=\"4\"/></w:tblBorders></w:tblPr></w:style>";

    public const string DefaultNumbering =
        "<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"o\"/></w:lvl></w:abstractNum>" +
        "<w:abstractNum w:abstractNumId=\"1\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:start w:val=\"1\"/><w:numFmt w:val=\"lowerLetter\"/><w:lvlText w:val=\"(%2)\"/></w:lvl><w:lvl w:ilvl=\"2\"><w:start w:val=\"1\"/><w:numFmt w:val=\"lowerRoman\"/><w:lvlText w:val=\"%3)\"/></w:lvl></w:abstractNum>" +
        "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>" +
        "<w:num w:numId=\"2\"><w:abstractNumId w:val=\"1\"/></w:num>";

    private readonly Dictionary<string, (string Type, string Target, bool External)> _documentRelationships = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _parts = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the content of <c>w:body</c>; a final <c>w:sectPr</c> is added when it has none.</summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>Gets or sets the content of <c>w:styles</c>, or null for no styles part.</summary>
    public string? Styles { get; set; } = DefaultStyles;

    /// <summary>Gets or sets the content of <c>w:numbering</c>, or null for no numbering part.</summary>
    public string? Numbering { get; set; } = DefaultNumbering;

    /// <summary>Gets or sets the content of <c>w:settings</c>, or null for no settings part.</summary>
    public string? Settings { get; set; }

    /// <summary>Gets or sets the theme's minor and major Latin fonts, or null for no theme part.</summary>
    public (string Minor, string Major)? ThemeFonts { get; set; }

    /// <summary>Gets or sets the document title in the core properties, or null for none.</summary>
    public string? Title { get; set; } = "Test document";

    /// <summary>Gets or sets the document language in the core properties, or null for none.</summary>
    public string? Language { get; set; } = "en-US";

    /// <summary>Adds a header or footer part (<paramref name="kind"/> is <c>header</c> or <c>footer</c>) and returns its relationship id.</summary>
    public string AddHeaderFooter(string kind, string content)
    {
        string id = "rIdHf" + _documentRelationships.Count;
        string name = $"{kind}{_documentRelationships.Count}.xml";
        string root = kind == "header" ? "hdr" : "ftr";
        _parts["word/" + name] = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:{root} {Namespaces}>{content}</w:{root}>");
        _documentRelationships[id] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/" + kind, name, false);
        return id;
    }

    /// <summary>Adds an image part and returns its relationship id.</summary>
    public string AddImage(byte[] bytes, string extension = "png")
    {
        string id = "rIdImg" + _documentRelationships.Count;
        string name = $"media/image{_documentRelationships.Count}.{extension}";
        _parts["word/" + name] = bytes;
        _documentRelationships[id] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/image", name, false);
        return id;
    }

    /// <summary>Adds an external hyperlink relationship and returns its id.</summary>
    public string AddHyperlink(string target)
    {
        string id = "rIdLink" + _documentRelationships.Count;
        _documentRelationships[id] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink", target, true);
        return id;
    }

    /// <summary>Adds a relationship of any type from the main document part.</summary>
    public void AddRelationship(string id, string type, string target, bool external) => _documentRelationships[id] = (type, target, external);

    /// <summary>Adds a part with raw bytes.</summary>
    public void AddPart(string name, byte[] bytes) => _parts[name] = bytes;

    /// <summary>Writes the package.</summary>
    public byte[] Build()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var relationships = new Dictionary<string, (string Type, string Target, bool External)>(_documentRelationships, StringComparer.Ordinal);
            Add(zip, "[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            string packageRels = "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>";
            if (Title is not null || Language is not null)
            {
                packageRels += "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>";
                Add(zip, "docProps/core.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
                    (Title is null ? string.Empty : $"<dc:title>{Escape(Title)}</dc:title>") + (Language is null ? string.Empty : $"<dc:language>{Escape(Language)}</dc:language>") + "</cp:coreProperties>");
            }

            Add(zip, "_rels/.rels", Rels(packageRels));
            string body = Body.Contains("<w:sectPr>", StringComparison.Ordinal) && Body.TrimEnd().EndsWith("</w:sectPr>", StringComparison.Ordinal) ? Body : Body + DefaultSection;
            Add(zip, "word/document.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body>{body}</w:body></w:document>");
            if (Styles is not null)
            {
                Add(zip, "word/styles.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:styles {Namespaces}>{Styles}</w:styles>");
                relationships["rIdStyles"] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml", false);
            }

            if (Numbering is not null)
            {
                Add(zip, "word/numbering.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:numbering {Namespaces}>{Numbering}</w:numbering>");
                relationships["rIdNumbering"] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering", "numbering.xml", false);
            }

            if (Settings is not null)
            {
                Add(zip, "word/settings.xml", $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:settings {Namespaces}>{Settings}</w:settings>");
                relationships["rIdSettings"] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings", "settings.xml", false);
            }

            if (ThemeFonts is { } fonts)
            {
                Add(zip, "word/theme/theme1.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><a:theme xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" name=\"Test\"><a:themeElements><a:fontScheme name=\"Test\">" +
                    $"<a:majorFont><a:latin typeface=\"{Escape(fonts.Major)}\"/></a:majorFont><a:minorFont><a:latin typeface=\"{Escape(fonts.Minor)}\"/></a:minorFont></a:fontScheme></a:themeElements></a:theme>");
                relationships["rIdTheme"] = ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/theme", "theme/theme1.xml", false);
            }

            var documentRels = new StringBuilder();
            foreach ((string id, (string type, string target, bool external)) in relationships)
            {
                documentRels.Append(CultureInfo.InvariantCulture, $"<Relationship Id=\"{id}\" Type=\"{type}\" Target=\"{Escape(target)}\"{(external ? " TargetMode=\"External\"" : string.Empty)}/>");
            }

            Add(zip, "word/_rels/document.xml.rels", Rels(documentRels.ToString()));
            foreach ((string name, byte[] bytes) in _parts)
            {
                using Stream entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                entry.Write(bytes);
            }
        }

        return stream.ToArray();
    }

    /// <summary>A paragraph of one run of plain text, with an optional paragraph style.</summary>
    public static string P(string text, string? style = null) =>
        $"<w:p>{(style is null ? string.Empty : $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>")}<w:r><w:t xml:space=\"preserve\">{Escape(text)}</w:t></w:r></w:p>";

    /// <summary>A list paragraph of numbering instance <paramref name="numId"/> at <paramref name="level"/>.</summary>
    public static string Item(string text, int numId, int level = 0) =>
        $"<w:p><w:pPr><w:pStyle w:val=\"ListParagraph\"/><w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{numId}\"/></w:numPr></w:pPr><w:r><w:t xml:space=\"preserve\">{Escape(text)}</w:t></w:r></w:p>";

    /// <summary>A run of text with the given run properties.</summary>
    public static string R(string text, string properties = "") =>
        $"<w:r>{(properties.Length == 0 ? string.Empty : $"<w:rPr>{properties}</w:rPr>")}<w:t xml:space=\"preserve\">{Escape(text)}</w:t></w:r>";

    /// <summary>An inline picture of <paramref name="relationshipId"/>, <paramref name="width"/> by <paramref name="height"/> points.</summary>
    public static string Picture(string relationshipId, double width, double height, string? description, bool decorative = false, bool anchored = false)
    {
        string extent = $"<wp:extent cx=\"{(long)(width * 12700)}\" cy=\"{(long)(height * 12700)}\"/>";
        string docPr = $"<wp:docPr id=\"1\" name=\"Picture 1\"{(description is null ? string.Empty : $" descr=\"{Escape(description)}\"")}>" +
            (decorative ? "<a:extLst><a:ext uri=\"{C183D7F6-B498-43B3-948B-1728B52AA6E4}\"><adec:decorative val=\"1\"/></a:ext></a:extLst>" : string.Empty) + "</wp:docPr>";
        string graphic = "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"0\" name=\"image.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill><a:blip r:embed=\"{relationshipId}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr/></pic:pic></a:graphicData></a:graphic>";
        string element = anchored ? "anchor" : "inline";
        return $"<w:r><w:drawing><wp:{element}>{extent}{docPr}{graphic}</wp:{element}></w:drawing></w:r>";
    }

    public static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    private static string Rels(string content) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{content}</Relationships>";

    private static void Add(ZipArchive zip, string name, string content)
    {
        using Stream entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        entry.Write(Encoding.UTF8.GetBytes(content));
    }
}
