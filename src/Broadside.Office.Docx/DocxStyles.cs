using System.Globalization;
using Broadside.Diagnostics;
using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>One style of <c>styles.xml</c> as read.</summary>
internal sealed class DocxStyle
{
    public required string Id { get; init; }

    public required string Type { get; init; }

    public string? Name { get; set; }

    public string? BasedOn { get; set; }

    public bool IsDefault { get; set; }

    public ParaProps Para { get; set; } = ParaProps.Empty;

    public RunProps Run { get; set; } = RunProps.Empty;

    public DocxBorder? TableBorder { get; set; }
}

/// <summary>
/// The styles part and the theme's fonts, with the property readers every part uses and style resolution: each style's properties
/// overlaid on its base styles', cached per conversion. Heading levels come from <c>outlineLvl</c> or the built-in heading names.
/// </summary>
/// <remarks>
/// ISO/IEC 29500-1 §17.7 (styles): §17.7.2 (the order properties apply: document defaults, paragraph style chain, character style chain,
/// direct formatting), §17.7.4.3 (<c>basedOn</c>), §17.7.5 (document defaults); §17.3.1 and §17.3.2 (paragraph and run properties);
/// §17.8 (fonts: the names runs give); §20.1.4.1.24 and §20.1.4.1.25 (theme major and minor fonts).
/// </remarks>
internal sealed class DocxStyles
{
    private const int MaxChain = 32;

    private readonly Dictionary<string, DocxStyle> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ParaProps Para, RunProps Run, int Heading)> _paragraphCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunProps> _characterCache = new(StringComparer.Ordinal);
    private readonly DocxReport _report;

    public DocxStyles(DocxReport report) => _report = report;

    /// <summary>Gets or sets the theme's major (headings) Latin font.</summary>
    public string? MajorFont { get; set; }

    /// <summary>Gets or sets the theme's minor (body) Latin font.</summary>
    public string? MinorFont { get; set; }

    /// <summary>Gets the document-default run properties.</summary>
    public RunProps DefaultRun { get; private set; } = RunProps.Empty;

    /// <summary>Gets the document-default paragraph properties.</summary>
    public ParaProps DefaultPara { get; private set; } = ParaProps.Empty;

    /// <summary>Gets the id of the default paragraph style, or null.</summary>
    public string? DefaultParagraphStyle { get; private set; }

    /// <summary>Gets the id of the default table style, or null.</summary>
    public string? DefaultTableStyle { get; private set; }

    /// <summary>Reads <c>styles.xml</c>.</summary>
    public void Read(DocxXml xml) => xml.Run(() =>
    {
        if (!xml.MoveToRoot())
        {
            return;
        }

        int root = xml.Begin();
        while (xml.Child(root))
        {
            if (xml.IsW("docDefaults"))
            {
                ReadDefaults(xml);
            }
            else if (xml.IsW("style"))
            {
                ReadStyle(xml);
            }
            else
            {
                xml.Skip();
            }
        }
    });

    /// <summary>
    /// Resolves the paragraph style <paramref name="styleId"/> (or the default paragraph style): document defaults overlaid by the
    /// style chain, from the base up, and the heading level (1 to 6, or 0).
    /// </summary>
    public (ParaProps Para, RunProps Run, int Heading) Paragraph(string? styleId)
    {
        styleId ??= DefaultParagraphStyle ?? string.Empty;
        if (_paragraphCache.TryGetValue(styleId, out var cached))
        {
            return cached;
        }

        ParaProps para = DefaultPara;
        RunProps run = DefaultRun;
        int heading = 0;
        foreach (DocxStyle style in Chain(styleId, "paragraph"))
        {
            para = para.Overlay(style.Para);
            run = run.Overlay(style.Run);
            if (HeadingFromName(style.Name) is int level and > 0)
            {
                heading = level;
            }
        }

        if (para.OutlineLevel is int outline)
        {
            heading = outline is >= 0 and <= 5 ? outline + 1 : 0;
        }

        var result = (para, run, heading);
        _paragraphCache[styleId] = result;
        return result;
    }

    /// <summary>Resolves the character style <paramref name="styleId"/>: its chain's run properties, from the base up.</summary>
    public RunProps Character(string styleId)
    {
        if (_characterCache.TryGetValue(styleId, out RunProps? cached))
        {
            return cached;
        }

        RunProps run = RunProps.Empty;
        foreach (DocxStyle style in Chain(styleId, "character"))
        {
            run = run.Overlay(style.Run);
        }

        _characterCache[styleId] = run;
        return run;
    }

    /// <summary>Resolves the border of the table style <paramref name="styleId"/> (or the default table style), or null.</summary>
    public DocxBorder? TableBorder(string? styleId)
    {
        DocxBorder? border = null;
        foreach (DocxStyle style in Chain(styleId ?? DefaultTableStyle ?? string.Empty, "table"))
        {
            border = style.TableBorder ?? border;
        }

        return border;
    }

    /// <summary>Resolves a font name or a theme font reference (<c>+minor</c>, <c>+major</c>) to a family name.</summary>
    public string? FontName(string? font) => font switch
    {
        "+major" => MajorFont ?? MinorFont,
        "+minor" => MinorFont ?? MajorFont,
        _ => font,
    };

    /// <summary>Reads a <c>w:rPr</c> element (positioned on it) and consumes it.</summary>
    public static RunProps ReadRun(DocxXml xml, DocxReport report)
    {
        var props = new RunProps();
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.Reader.NamespaceURI != DocxPackage.W)
            {
                xml.Skip();
                continue;
            }

            string? val = xml.Attr("val");
            switch (xml.Reader.LocalName)
            {
                case "rStyle":
                    props.StyleId = val;
                    break;
                case "rFonts":
                    props.Font = xml.Attr("ascii") ?? xml.Attr("hAnsi") ?? ThemeFont(xml.Attr("asciiTheme") ?? xml.Attr("hAnsiTheme"));
                    break;
                case "b":
                    props.Bold = DocxValues.OnOff(val);
                    break;
                case "i":
                    props.Italic = DocxValues.OnOff(val);
                    break;
                case "u":
                    props.Underline = val != "none";
                    break;
                case "strike" or "dstrike":
                    props.Strike = DocxValues.OnOff(val);
                    break;
                case "color":
                    props.Color = DocxValues.Color(val);
                    props.ColorAuto = props.Color is null;
                    break;
                case "sz":
                    props.Size = DocxValues.HalfPoints(val) is double size and > 0 ? Math.Min(size, 1638) : null;
                    break;
                case "caps":
                    props.Caps = DocxValues.OnOff(val);
                    break;
                case "smallCaps":
                    props.Caps = DocxValues.OnOff(val);
                    report.Ignored("small caps (set as capitals)");
                    break;
                case "vanish":
                    props.Hidden = DocxValues.OnOff(val);
                    break;
                case "lang":
                    props.Language = val;
                    break;
                case "vertAlign" when val is "superscript" or "subscript":
                    report.Ignored("superscript and subscript");
                    break;
                case "highlight":
                    report.Ignored("highlighting");
                    break;
                case "shd":
                    report.Ignored("run shading");
                    break;
                case "spacing" or "w" or "kern" or "position":
                    report.Ignored("character spacing, scale and position");
                    break;
                case "bdr" or "emboss" or "imprint" or "outline" or "shadow" or "effect":
                    report.Ignored("text effects (" + xml.Reader.LocalName + ")");
                    break;
            }

            xml.Skip();
        }

        return props;
    }

    /// <summary>Reads a <c>w:pPr</c> element (positioned on it) and consumes it; a <c>w:sectPr</c> inside it goes to <paramref name="section"/>.</summary>
    public static ParaProps ReadParagraph(DocxXml xml, DocxReport report, Action<DocxXml>? section = null)
    {
        var props = new ParaProps();
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.Reader.NamespaceURI != DocxPackage.W)
            {
                xml.Skip();
                continue;
            }

            string? val = xml.Attr("val");
            switch (xml.Reader.LocalName)
            {
                case "pStyle":
                    props.StyleId = val;
                    break;
                case "jc":
                    props.Alignment = val switch
                    {
                        "center" => TextAlignment.Center,
                        "right" or "end" => TextAlignment.Right,
                        "both" or "distribute" or "thaiDistribute" or "lowKashida" or "mediumKashida" or "highKashida" => TextAlignment.Justify,
                        _ => TextAlignment.Left,
                    };
                    break;
                case "spacing":
                    props.SpaceBefore = NonNegative(DocxValues.Twips(xml.Attr("before")));
                    props.SpaceAfter = NonNegative(DocxValues.Twips(xml.Attr("after")));
                    if (DocxValues.Integer(xml.Attr("line")) is long line && line > 0)
                    {
                        if (xml.Attr("lineRule") is null or "auto")
                        {
                            props.LineMultiple = Math.Clamp(line / 240.0, 0.25, 10);
                        }
                        else
                        {
                            report.Ignored("exact and at-least line spacing");
                        }
                    }

                    break;
                case "ind":
                    if (DocxValues.Twips(xml.Attr("hanging")) is double hanging)
                    {
                        props.FirstLineIndent = -hanging;
                    }
                    else if (DocxValues.Twips(xml.Attr("firstLine")) is double first)
                    {
                        props.FirstLineIndent = first;
                    }

                    if ((DocxValues.Twips(xml.Attr("left") ?? xml.Attr("start")) ?? 0) != 0 || (DocxValues.Twips(xml.Attr("right") ?? xml.Attr("end")) ?? 0) != 0)
                    {
                        report.Ignored("paragraph side indents");
                    }

                    break;
                case "keepNext":
                    props.KeepNext = DocxValues.OnOff(val);
                    break;
                case "keepLines":
                    props.KeepLines = DocxValues.OnOff(val);
                    break;
                case "pageBreakBefore":
                    props.PageBreakBefore = DocxValues.OnOff(val);
                    break;
                case "outlineLvl":
                    props.OutlineLevel = (int?)DocxValues.Integer(val);
                    break;
                case "numPr":
                    ReadNumbering(xml, props);
                    continue;
                case "sectPr" when section is not null:
                    section(xml);
                    continue;
                case "pBdr":
                    report.Ignored("paragraph borders");
                    break;
                case "shd":
                    report.Ignored("paragraph shading");
                    break;
                case "framePr":
                    report.Ignored("text frames");
                    break;
                case "bidi":
                    report.Ignored("right-to-left paragraphs");
                    break;
                case "contextualSpacing":
                    report.Ignored("contextual spacing");
                    break;
            }

            xml.Skip();
        }

        return props;
    }

    /// <summary>Reads a <c>w:tblBorders</c> element (positioned on it) and consumes it: the first visible edge, as one border for the table.</summary>
    public static DocxBorder? ReadBorders(DocxXml xml, out bool none)
    {
        DocxBorder? border = null;
        none = false;
        bool any = false;
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.Reader.NamespaceURI == DocxPackage.W && xml.Reader.LocalName is "top" or "left" or "bottom" or "right" or "start" or "end" or "insideH" or "insideV")
            {
                any = true;
                string? val = xml.Attr("val");
                if (border is null && val is not (null or "nil" or "none"))
                {
                    double width = DocxValues.Integer(xml.Attr("sz")) is long eighths ? Math.Clamp(eighths / 8.0, 0.25, 12) : 0.5;
                    border = new DocxBorder(width, DocxValues.Color(xml.Attr("color")));
                }
            }

            xml.Skip();
        }

        none = any && border is null;
        return border;
    }

    private static void ReadNumbering(DocxXml xml, ParaProps props)
    {
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.IsW("numId"))
            {
                props.NumId = (int?)DocxValues.Integer(xml.Attr("val"));
            }
            else if (xml.IsW("ilvl"))
            {
                props.Level = (int?)DocxValues.Integer(xml.Attr("val"));
            }

            xml.Skip();
        }
    }

    private static double? NonNegative(double? value) => value is double v ? Math.Max(v, 0) : null;

    private static string? ThemeFont(string? theme) => theme switch
    {
        null => null,
        _ when theme.StartsWith("major", StringComparison.Ordinal) => "+major",
        _ when theme.StartsWith("minor", StringComparison.Ordinal) => "+minor",
        _ => null,
    };

    private static int HeadingFromName(string? name)
    {
        if (name is { Length: 9 } && name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase) && name[8] is >= '1' and <= '6')
        {
            return name[8] - '0';
        }

        return 0;
    }

    /// <summary>The style <paramref name="styleId"/> and its base styles of the same type, base first; a broken chain is cut and reported.</summary>
    private List<DocxStyle> Chain(string styleId, string type)
    {
        var chain = new List<DocxStyle>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? id = styleId;
        while (id is { Length: > 0 })
        {
            if (!_styles.TryGetValue(id, out DocxStyle? style) || style.Type != type)
            {
                _report.Add(DocxDiagnostics.DocxStyleChainBroken, $"The {type} style '{id}' does not exist; the chain of styles is cut there.", type + ":" + id);

                break;
            }

            if (!seen.Add(id) || chain.Count >= MaxChain)
            {
                _report.Add(DocxDiagnostics.DocxStyleChainBroken, $"The chain of base styles of '{styleId}' loops or is deeper than {MaxChain}; it is cut at '{id}'.", "chain:" + styleId);
                break;
            }

            chain.Add(style);
            id = style.BasedOn;
        }

        chain.Reverse();
        return chain;
    }

    private void ReadDefaults(DocxXml xml)
    {
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.IsW("rPrDefault") || xml.IsW("pPrDefault"))
            {
                bool run = xml.IsW("rPrDefault");
                int inner = xml.Begin();
                while (xml.Child(inner))
                {
                    if (run && xml.IsW("rPr"))
                    {
                        DefaultRun = ReadRun(xml, _report);
                    }
                    else if (!run && xml.IsW("pPr"))
                    {
                        DefaultPara = ReadParagraph(xml, _report);
                    }
                    else
                    {
                        xml.Skip();
                    }
                }
            }
            else
            {
                xml.Skip();
            }
        }
    }

    private void ReadStyle(DocxXml xml)
    {
        string? id = xml.Attr("styleId");
        string type = xml.Attr("type") ?? "paragraph";
        bool isDefault = DocxValues.OnOff(xml.Attr("default") ?? "0");
        var style = new DocxStyle { Id = id ?? string.Empty, Type = type, IsDefault = isDefault };
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.IsW("name"))
            {
                style.Name = xml.Attr("val");
                xml.Skip();
            }
            else if (xml.IsW("basedOn"))
            {
                style.BasedOn = xml.Attr("val");
                xml.Skip();
            }
            else if (xml.IsW("pPr"))
            {
                style.Para = ReadParagraph(xml, _report);
            }
            else if (xml.IsW("rPr"))
            {
                style.Run = ReadRun(xml, _report);
            }
            else if (xml.IsW("tblPr"))
            {
                int inner = xml.Begin();
                while (xml.Child(inner))
                {
                    if (xml.IsW("tblBorders"))
                    {
                        style.TableBorder = ReadBorders(xml, out _);
                    }
                    else
                    {
                        xml.Skip();
                    }
                }
            }
            else
            {
                xml.Skip();
            }
        }

        if (id is null)
        {
            return;
        }

        _styles.TryAdd(id, style);
        if (isDefault)
        {
            switch (type)
            {
                case "paragraph":
                    DefaultParagraphStyle ??= id;
                    break;
                case "table":
                    DefaultTableStyle ??= id;
                    break;
            }
        }
    }

    /// <summary>Formats a number for a diagnostic message.</summary>
    internal static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
