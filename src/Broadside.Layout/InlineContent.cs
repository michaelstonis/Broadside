using Broadside.Images;

namespace Broadside.Layout.Flow;

/// <summary>
/// One piece of a paragraph's content: a <see cref="TextRun"/> or an <see cref="InlineImage"/>. Every piece names the structure
/// element it becomes when the output is tagged.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.7.2 (inline-level structure types: <c>Span</c>, <c>Link</c>) and §14.8.4.8.5 (<c>Figure</c>), §14.9.2
/// (natural language specification): <see cref="StructureType"/> and <see cref="Language"/> are what tagged output writes for it.
/// </remarks>
public abstract class InlineElement
{
    private protected InlineElement()
    {
    }

    /// <summary>The standard structure type of the element when tagged; by default <c>Span</c>, <c>Link</c> for a linked run and <c>Figure</c> for an image.</summary>
    /// <exception cref="ArgumentException">The value is null or empty.</exception>
    public string StructureType
    {
        get => field ?? DefaultStructureType;
        init => field = string.IsNullOrEmpty(value) ? throw new ArgumentException("The structure type shall not be empty.", nameof(value)) : value;
    }

    /// <summary>The natural language of the element as a BCP 47 tag, or null to inherit the paragraph's.</summary>
    public string? Language { get; init; }

    private protected abstract string DefaultStructureType { get; }
}

/// <summary>
/// A run of text in one <see cref="TextStyle"/>, optionally a link. Runs of different fonts and sizes share a line and its baseline;
/// lines break inside and between runs.
/// </summary>
/// <remarks>
/// ISO 32000-2 §9.4.3 (text-showing operators) and §12.5.6.5 (link annotations): a run with a <see cref="Link"/> gets one link
/// annotation with a URI action (§12.6.4.8) over its portion of each line it is on, from the font's descent to its ascent.
/// </remarks>
public sealed class TextRun : InlineElement
{
    /// <summary>Creates a run in the paragraph's text style (<see cref="ParagraphStyle.TextStyle"/>).</summary>
    /// <param name="text">The text.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    public TextRun(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    /// <summary>Creates a run in <paramref name="style"/>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="style">The style.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> or <paramref name="style"/> is null.</exception>
    public TextRun(string text, TextStyle style)
        : this(text)
    {
        ArgumentNullException.ThrowIfNull(style);
        Style = style;
    }

    /// <summary>The text.</summary>
    public string Text { get; }

    /// <summary>The style, or null for the paragraph's.</summary>
    public TextStyle? Style { get; }

    /// <summary>The target of the run as a link, or null when the run is not a link.</summary>
    public Uri? Link { get; init; }

    /// <summary>
    /// Gets the destination the run links to: the <see cref="FlowBlock.Id"/> of a block of the same flow, or a named destination the
    /// document already has; null when the run is not such a link. A run has a <see cref="Link"/> or a destination, not both. A
    /// destination neither names is reported (<c>AnchorNotFound</c>) and the run is drawn as plain text.
    /// </summary>
    /// <exception cref="ArgumentException">The value is empty.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.5.6.5, Table 176 (<c>Dest</c>) and §12.3.2.4: one link annotation over the run's portion of each line, whose
    /// destination is the name (PDF 1.2), tagged <c>Link</c> with the annotation's object reference (§14.8.4.7.2).
    /// </remarks>
    public string? Destination
    {
        get;
        init => field = value is { Length: 0 } ? throw new ArgumentException("A destination name shall not be empty.", nameof(value)) : value;
    }

    /// <summary>
    /// Gets a value indicating whether the run stands upright across one column in a vertical section (tate-chu-yoko, "horizontal in
    /// vertical"): its characters, up to four, are set side by side, squeezed to one em when wider. Horizontal sections ignore it.
    /// </summary>
    /// <exception cref="ArgumentException">The run has more than four characters.</exception>
    /// <remarks>JIS X 4051 縦中横 (not in <c>Specs/</c>); ISO 32000-2 §9.4.4 (the run is shown in the horizontal font, its text matrix turned upright).</remarks>
    public bool Upright
    {
        get;
        init => field = value && Text.EnumerateRunes().Count() > 4
            ? throw new ArgumentException("An upright run (tate-chu-yoko) holds at most four characters.", nameof(value))
            : value;
    }

    /// <summary>The block a run made by the layout links to (a table of contents entry to its heading), or null.</summary>
    internal FlowBlock? Target { get; init; }

    /// <summary>The footnote a run made by the layout is the marker of, or null: the line it lands on reserves room for the note.</summary>
    internal Footnote? Cites { get; init; }

    /// <summary>Gets whether the run links somewhere: a URI, a destination or a block.</summary>
    internal bool IsLink => Link is not null || Destination is not null || Target is not null;

    private protected override string DefaultStructureType => IsLink ? "Link" : "Span";
}

/// <summary>Where an inline image or box sits on its line, relative to the paragraph's text or to the line.</summary>
/// <remarks>CSS 2.1 §10.8 (the <c>vertical-align</c> property: <c>baseline</c>, <c>middle</c>, <c>text-top</c>, <c>text-bottom</c>, <c>top</c>, <c>bottom</c>).</remarks>
public enum InlineAlignment
{
    /// <summary>The element's baseline on the line's baseline: an image's bottom edge, a box's last line of text.</summary>
    Baseline,

    /// <summary>The element's middle half an x-height above the baseline (0.25 em of the paragraph's text).</summary>
    Middle,

    /// <summary>The element's top at the ascent of the paragraph's text.</summary>
    TextTop,

    /// <summary>The element's bottom at the descent of the paragraph's text.</summary>
    TextBottom,

    /// <summary>The element's top at the top of the line.</summary>
    Top,

    /// <summary>The element's bottom at the bottom of the line.</summary>
    Bottom,
}

/// <summary>
/// An image placed in a line of text like a glyph: its bottom edge on the baseline (or where <see cref="Alignment"/> and <see cref="Rise"/>
/// put it), raising the line when taller than the text.
/// </summary>
/// <remarks>ISO 32000-2 §8.9.5 (image XObjects, painted with <c>Do</c> outside the line's text objects) and §14.8.4.8.5 (<c>Figure</c>); CSS 2.1 §10.8 (<c>vertical-align</c>).</remarks>
public sealed class InlineImage : InlineElement
{
    /// <summary>Creates an inline image of <paramref name="width"/> by <paramref name="height"/> points.</summary>
    /// <param name="image">The image; it shall belong to the document the flow renders into.</param>
    /// <param name="width">The width in points.</param>
    /// <param name="height">The height in points.</param>
    /// <exception cref="ArgumentNullException"><paramref name="image"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive and finite.</exception>
    public InlineImage(PdfImage image, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(image);
        Image = image;
        Width = ImageBlock.Positive(width, nameof(width));
        Height = ImageBlock.Positive(height, nameof(height));
    }

    /// <summary>The image.</summary>
    public PdfImage Image { get; }

    /// <summary>The width in points.</summary>
    public double Width { get; }

    /// <summary>The height in points.</summary>
    public double Height { get; }

    /// <summary>The alternate description of the image for tagged output (§14.9.3), or null.</summary>
    public string? AlternateText { get; init; }

    /// <summary>Gets where the image sits on its line; <see cref="InlineAlignment.Baseline"/> by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not defined.</exception>
    public InlineAlignment Alignment
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown inline alignment.");
    }

    /// <summary>Gets how far the image is raised (lowered when negative) from where <see cref="Alignment"/> puts it, in points.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite.</exception>
    public double Rise
    {
        get;
        init => field = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The rise shall be finite.");
    }

    private protected override string DefaultStructureType => "Figure";
}

/// <summary>
/// A box of text placed in a line like a glyph (an inline block): its own runs laid out in lines inside its
/// <see cref="Decoration"/>, as wide as <see cref="Width"/> or its unwrapped content, and placed on the line by its last baseline (or where
/// <see cref="Alignment"/> and <see cref="Rise"/> put it). It is tagged as one inline element (<c>Span</c> by default) holding its runs.
/// </summary>
/// <remarks>
/// CSS 2.1 §9.2.2 (<c>inline-block</c>: an inline-level block container), §10.3.9 (its width shrinks to fit its content), §10.4 (min and
/// max widths), §10.8 (<c>vertical-align</c>; the baseline of an inline block is that of its last line box). ISO 32000-2 §14.8.4.7.2
/// (inline-level structure types) and §14.8.2.2 (the decoration is an artifact). Page references and footnotes are not accepted inside.
/// </remarks>
public sealed class InlineBox : InlineElement
{
    private Paragraph? _inner;
    private WidthCache? _width;

    /// <summary>Creates a box of <paramref name="content"/> laid out in <paramref name="style"/> (its line height, alignment and text style).</summary>
    /// <param name="content">The runs and images, in order.</param>
    /// <param name="style">The style of the box's lines; its space before and after is ignored.</param>
    /// <exception cref="ArgumentNullException"><paramref name="content"/>, one of its elements, or <paramref name="style"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="content"/> holds a page reference or a footnote.</exception>
    public InlineBox(IEnumerable<InlineElement> content, ParagraphStyle style)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(style);
        InlineElement[] elements = [.. content];
        foreach (InlineElement element in elements)
        {
            ArgumentNullException.ThrowIfNull(element, nameof(content));
            if (element is PageReference or Footnote)
            {
                throw new ArgumentException("An inline box holds no page reference or footnote.", nameof(content));
            }
        }

        Content = elements;
        Style = style.WithSpaceBefore(0).WithSpaceAfter(0);
    }

    /// <summary>The runs and images of the box, in order.</summary>
    public IReadOnlyList<InlineElement> Content { get; }

    /// <summary>The style of the box's lines.</summary>
    public ParagraphStyle Style { get; }

    /// <summary>Gets the border, background and padding drawn around the content, or null for none.</summary>
    public BoxDecoration? Decoration { get; init; }

    /// <summary>Gets the width of the border box in points, or null to fit the unwrapped content.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive and finite.</exception>
    public double? Width
    {
        get;
        init => field = value is { } width ? ImageBlock.Positive(width, nameof(value)) : null;
    }

    /// <summary>Gets the least width of the border box in points; it wins over <see cref="MaxWidth"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double MinWidth
    {
        get;
        init => field = ImageBlock.NotNegative(value, nameof(value));
    }

    /// <summary>Gets the greatest width of the border box in points; infinity (the default) for none.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or NaN.</exception>
    public double MaxWidth
    {
        get;
        init => field = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The width shall not be negative.");
    } = double.PositiveInfinity;

    /// <summary>Gets where the box sits on its line; <see cref="InlineAlignment.Baseline"/> by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not defined.</exception>
    public InlineAlignment Alignment
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown inline alignment.");
    }

    /// <summary>Gets how far the box is raised (lowered when negative) from where <see cref="Alignment"/> puts it, in points.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not finite.</exception>
    public double Rise
    {
        get;
        init => field = double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The rise shall be finite.");
    }

    /// <summary>The paragraph the box lays its content out as, tagged as the box's structure type.</summary>
    internal Paragraph Inner
    {
        get
        {
            if (_inner is null)
            {
                _ = Interlocked.CompareExchange(ref _inner, new Paragraph(Content, Style) { StructureType = StructureType, Language = Language }, null);
            }

            return _inner!;
        }
    }

    /// <summary>The width of the border box when measured with <paramref name="shaper"/>: the set width or the unwrapped content, then the min and max widths.</summary>
    internal double WidthWith(ITextShaper shaper)
    {
        if (_width is { } cached && ReferenceEquals(cached.Shaper, shaper))
        {
            return cached.Width;
        }

        BoxDecoration decoration = Decoration ?? BoxDecoration.None;
        double insets = decoration.InsetLeft + decoration.InsetRight;
        double width = Width ?? (Inner.MeasureWidths(FlowServices.Default with { Shaper = shaper }).Max + insets);
        width = Math.Max(Math.Max(Math.Min(width, MaxWidth), MinWidth), insets + 1);
        _width = new WidthCache(shaper, width);
        return width;
    }

    /// <summary>
    /// Lays the content out without drawing, <paramref name="width"/> wide: the border box's height and the distance from its top to the
    /// baseline of its last line (its bottom when it has no line).
    /// </summary>
    internal (double Height, double Baseline) Measure(FlowContext context, double width)
    {
        BoxDecoration decoration = Decoration ?? BoxDecoration.None;
        using var region = new FlowContext(context, 0, Math.Max(1, width - decoration.InsetLeft - decoration.InsetRight), 0, [1e9], -1, horizontal: true);
        Inner.LayOut(region);
        double content = region.Top - region.ContentBottom;
        double height = decoration.InsetTop + content + decoration.InsetBottom;
        double baseline = double.IsNaN(region.LastBaseline) ? height : decoration.InsetTop - region.LastBaseline;
        return (height, baseline);
    }

    /// <summary>Paints the decoration and draws the content of the box from <paramref name="x"/>, <paramref name="top"/> down.</summary>
    internal void Draw(FlowContext context, double x, double top, double width, double height)
    {
        BoxDecoration decoration = Decoration ?? BoxDecoration.None;
        decoration.Paint(context, x, top, width, height, false, false);
        double left = x + decoration.InsetLeft;
        using var region = new FlowContext(context, left, Math.Max(left + 1, x + width - decoration.InsetRight), top - decoration.InsetTop, [1e9], 0, horizontal: true);
        Inner.LayOut(region);
    }

    private protected override string DefaultStructureType => "Span";

    /// <summary>A width measured with one shaper.</summary>
    private sealed record WidthCache(ITextShaper Shaper, double Width);
}
