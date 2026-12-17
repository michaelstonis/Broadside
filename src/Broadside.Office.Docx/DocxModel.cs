using Broadside.Graphics;
using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>A block of the intermediate model the reader builds and the emitter lays out.</summary>
internal abstract class DocxBlock;

/// <summary>A paragraph: resolved properties, its inline content, the bookmarks that start in it, and its list and heading roles.</summary>
/// <remarks>ISO/IEC 29500-1 §17.3.1.22 (<c>w:p</c>).</remarks>
internal sealed class DocxParagraph : DocxBlock
{
    public required ParaProps Props { get; init; }

    /// <summary>Gets the run properties of the paragraph's style chain, for text that sets none and for an empty paragraph's height.</summary>
    public required RunProps Run { get; init; }

    public List<DocxInline> Inlines { get; } = [];

    public List<string> Bookmarks { get; } = [];

    /// <summary>Gets or sets the heading level, 1 to 6, or 0 for body text.</summary>
    public int Heading { get; set; }

    /// <summary>Gets or sets the numbering instance, or 0 for none.</summary>
    public int NumId { get; set; }

    public int Level { get; set; }
}

/// <summary>A table: grid columns (points), rows, a table-wide border and an explicit width.</summary>
/// <remarks>ISO/IEC 29500-1 §17.4.38 (<c>w:tbl</c>).</remarks>
internal sealed class DocxTable : DocxBlock
{
    public List<double> Grid { get; } = [];

    public List<DocxRow> Rows { get; } = [];

    public DocxBorder? Border { get; set; }

    public TextAlignment Alignment { get; set; }
}

/// <summary>A table row.</summary>
/// <remarks>ISO/IEC 29500-1 §17.4.79 (<c>w:tr</c>).</remarks>
internal sealed class DocxRow
{
    public List<DocxCell> Cells { get; } = [];

    public bool Header { get; set; }

    public bool CantSplit { get; set; }

    public double MinHeight { get; set; }
}

/// <summary>How a cell takes part in a vertical merge.</summary>
internal enum DocxMerge
{
    None,
    Restart,
    Continue,
}

/// <summary>A table cell: its grid span, vertical merge, shading and content.</summary>
/// <remarks>ISO/IEC 29500-1 §17.4.66 (<c>w:tc</c>).</remarks>
internal sealed class DocxCell
{
    public List<DocxBlock> Blocks { get; } = [];

    public int Span { get; set; } = 1;

    public DocxMerge Merge { get; set; }

    public PdfColor? Fill { get; set; }

    /// <summary>Gets or sets the first grid column the cell covers, set once the row is read.</summary>
    public int Column { get; set; }
}

/// <summary>Inline content of a paragraph.</summary>
internal abstract class DocxInline;

/// <summary>Text with resolved run properties, an optional link and, for a field's result, the field's name (<c>PAGE</c>).</summary>
internal sealed class DocxText : DocxInline
{
    public required string Text { get; init; }

    public required RunProps Props { get; init; }

    public DocxLink? Link { get; init; }

    public string? Field { get; init; }
}

/// <summary>A hyperlink target: an allowed URI or a bookmark name.</summary>
internal sealed record DocxLink(Uri? Uri, string? Anchor);

/// <summary>A line break.</summary>
internal sealed class DocxLineBreak : DocxInline
{
    public static DocxLineBreak Instance { get; } = new();
}

/// <summary>A page break inside a paragraph.</summary>
internal sealed class DocxPageBreak : DocxInline
{
    public static DocxPageBreak Instance { get; } = new();
}

/// <summary>A picture: encoded bytes, its size in points, alternate text and the decorative flag.</summary>
/// <remarks>ISO/IEC 29500-1 §20.4.2.8 (<c>wp:inline</c>), §20.4.2.5 (<c>wp:docPr</c>).</remarks>
internal sealed class DocxImage : DocxInline
{
    public required byte[] Bytes { get; init; }

    public required double Width { get; init; }

    public required double Height { get; init; }

    public string? Alt { get; init; }

    public bool Decorative { get; init; }
}

/// <summary>A section's page: size, margins, header and footer distances, break type and header and footer references.</summary>
/// <remarks>ISO/IEC 29500-1 §17.6.17 (<c>w:sectPr</c>).</remarks>
internal sealed class DocxSectionProps
{
    public double Width { get; set; } = 612;

    public double Height { get; set; } = 792;

    public double Top { get; set; } = 72;

    public double Right { get; set; } = 72;

    public double Bottom { get; set; } = 72;

    public double Left { get; set; } = 72;

    public double HeaderDistance { get; set; } = 36;

    public double FooterDistance { get; set; } = 36;

    public bool TitlePage { get; set; }

    public string? BreakType { get; set; }

    public Dictionary<string, string> Headers { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Footers { get; } = new(StringComparer.Ordinal);
}

/// <summary>A section: its page properties and its blocks.</summary>
internal sealed class DocxSection
{
    public required DocxSectionProps Props { get; init; }

    public required List<DocxBlock> Blocks { get; init; }
}

/// <summary>The whole document as read: sections, headers and footers by relationship id, properties for the PDF's metadata.</summary>
internal sealed class DocxDocument
{
    public List<DocxSection> Sections { get; } = [];

    public Dictionary<string, List<DocxBlock>> HeaderFooters { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Bookmarks { get; } = new(StringComparer.Ordinal);

    public bool EvenAndOddHeaders { get; set; }

    public string? Title { get; set; }

    public string? Language { get; set; }
}
