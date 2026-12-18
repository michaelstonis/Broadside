namespace Broadside.Html.Css;

/// <summary>The computed <c>display</c> of an element, reduced to the boxes the layout mapping builds.</summary>
/// <remarks>CSS 2.1 §9.2.4 and §17.2.</remarks>
internal enum CssDisplay : byte
{
    /// <summary>An inline box.</summary>
    Inline,

    /// <summary>A block box.</summary>
    Block,

    /// <summary>A block box with a list marker.</summary>
    ListItem,

    /// <summary>An inline-level block container: a box in the line.</summary>
    InlineBlock,

    /// <summary>No box at all.</summary>
    None,

    /// <summary>A table.</summary>
    Table,

    /// <summary>A group of body rows.</summary>
    TableRowGroup,

    /// <summary>A group of header rows.</summary>
    TableHeaderGroup,

    /// <summary>A group of footer rows.</summary>
    TableFooterGroup,

    /// <summary>A table row.</summary>
    TableRow,

    /// <summary>A table cell.</summary>
    TableCell,

    /// <summary>A table caption.</summary>
    TableCaption,

    /// <summary>A table column or column group.</summary>
    TableColumn,
}

/// <summary>How white space is handled.</summary>
/// <remarks>CSS 2.1 §16.6.</remarks>
internal enum CssWhiteSpace : byte
{
    /// <summary>Collapse white space; wrap lines.</summary>
    Normal,

    /// <summary>Collapse white space; do not wrap.</summary>
    NoWrap,

    /// <summary>Preserve white space and line feeds; do not wrap.</summary>
    Pre,

    /// <summary>Preserve white space and line feeds; wrap.</summary>
    PreWrap,

    /// <summary>Collapse spaces, preserve line feeds; wrap.</summary>
    PreLine,
}

/// <summary>Text alignment.</summary>
/// <remarks>CSS 2.1 §16.2.</remarks>
internal enum CssTextAlign : byte
{
    /// <summary>The start edge (left for left-to-right text).</summary>
    Start,

    /// <summary>Left.</summary>
    Left,

    /// <summary>Right.</summary>
    Right,

    /// <summary>Centered.</summary>
    Center,

    /// <summary>Justified.</summary>
    Justify,
}

/// <summary>Case transformation.</summary>
/// <remarks>CSS 2.1 §16.5.</remarks>
internal enum CssTextTransform : byte
{
    /// <summary>None.</summary>
    None,

    /// <summary>Uppercase.</summary>
    Uppercase,

    /// <summary>Lowercase.</summary>
    Lowercase,

    /// <summary>The first letter of each word uppercase.</summary>
    Capitalize,
}

/// <summary>A page break request.</summary>
/// <remarks>CSS 2.1 §13.3.1.</remarks>
internal enum CssBreak : byte
{
    /// <summary>Neither forced nor forbidden.</summary>
    Auto,

    /// <summary>Forced.</summary>
    Page,

    /// <summary>Avoided.</summary>
    Avoid,
}

/// <summary>The keyword of <c>vertical-align</c>; a length or percentage computes to <see cref="Length"/> with its rise.</summary>
/// <remarks>CSS 2.1 §10.8.</remarks>
internal enum CssVerticalAlign : byte
{
    /// <summary>The baseline.</summary>
    Baseline,

    /// <summary>Lowered for subscripts.</summary>
    Sub,

    /// <summary>Raised for superscripts.</summary>
    Super,

    /// <summary>The top of the parent's font.</summary>
    TextTop,

    /// <summary>The bottom of the parent's font.</summary>
    TextBottom,

    /// <summary>Half the x-height above the baseline.</summary>
    Middle,

    /// <summary>The top of the line box.</summary>
    Top,

    /// <summary>The bottom of the line box.</summary>
    Bottom,

    /// <summary>Raised by a length (<see cref="ComputedStyle.VerticalAlignLength"/>).</summary>
    Length,
}

/// <summary>A width that is a length in points or a percentage of the containing block, or neither (NaN in both: auto or none).</summary>
/// <remarks>CSS 2.1 §10.2 and §10.4.</remarks>
internal readonly record struct CssSize(double Points, double Percent)
{
    /// <summary>Neither a length nor a percentage.</summary>
    public static CssSize None { get; } = new(double.NaN, double.NaN);

    /// <summary>Gets whether the size is set.</summary>
    public bool IsSet => !double.IsNaN(Points) || !double.IsNaN(Percent);

    /// <summary>The size in points against a containing block <paramref name="basis"/> wide, or NaN when unset.</summary>
    public double Resolve(double basis) => !double.IsNaN(Points) ? Points : !double.IsNaN(Percent) ? Percent * basis / 100 : double.NaN;
}

/// <summary>
/// The computed style of an element: the values of the supported properties after the cascade, inheritance and value computation,
/// lengths in points.
/// </summary>
/// <remarks>CSS 2.1 §6.1 (specified, computed and actual values) and §6.2 (inheritance).</remarks>
internal sealed class ComputedStyle
{
    // Inherited properties.

    /// <summary>Gets or sets the font family list, generic families lowercase.</summary>
    public string[] FontFamilies { get; set; } = ["serif"];

    /// <summary>Gets or sets the font size in points.</summary>
    public double FontSize { get; set; } = 12;

    /// <summary>Gets or sets the font weight, 1 to 1000.</summary>
    public int FontWeight { get; set; } = 400;

    /// <summary>Gets or sets a value indicating whether the font is italic or oblique.</summary>
    public bool Italic { get; set; }

    /// <summary>Gets or sets the text color.</summary>
    public CssColor Color { get; set; } = CssColor.Black;

    /// <summary>Gets or sets the line height as a multiple of the font size; 0 for <c>normal</c>.</summary>
    public double LineHeight { get; set; }

    /// <summary>Gets or sets the alignment.</summary>
    public CssTextAlign TextAlign { get; set; }

    /// <summary>Gets or sets the first-line indent in points.</summary>
    public double TextIndent { get; set; }

    /// <summary>Gets or sets the case transformation.</summary>
    public CssTextTransform TextTransform { get; set; }

    /// <summary>Gets or sets the white-space handling.</summary>
    public CssWhiteSpace WhiteSpace { get; set; }

    /// <summary>Gets or sets the list marker type, lowercase.</summary>
    public string ListStyleType { get; set; } = "disc";

    /// <summary>Gets or sets a value indicating whether the text is underlined (decorations propagate to descendants).</summary>
    public bool Underline { get; set; }

    /// <summary>Gets or sets a value indicating whether the text is struck through.</summary>
    public bool LineThrough { get; set; }

    /// <summary>Gets or sets the color the underline is drawn in: that of the element that declared it (CSS 2.1 §16.3.1), or null.</summary>
    public CssColor? UnderlineColor { get; set; }

    /// <summary>Gets or sets the color the line through the text is drawn in: that of the element that declared it, or null.</summary>
    public CssColor? LineThroughColor { get; set; }

    /// <summary>Gets or sets the quotation marks, opening and closing pairs by nesting level; null for the converter's (CSS 2.1 §12.3.1).</summary>
    public string[]? Quotes { get; set; }

    /// <summary>Gets or sets the language from the nearest <c>lang</c> attribute, or null.</summary>
    public string? Language { get; set; }

    /// <summary>Gets or sets the custom properties in effect, or null for none.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<CssComponent>>? Custom { get; set; }

    // Properties that are not inherited.

    /// <summary>Gets or sets the display.</summary>
    public CssDisplay Display { get; set; }

    /// <summary>Gets or sets the original <c>display</c> keyword when it was laid out as another (flex, grid), or null.</summary>
    public string? DisplayFallback { get; set; }

    /// <summary>Gets the margins in points: top, right, bottom, left.</summary>
    public double[] Margin { get; } = new double[4];

    /// <summary>Gets the paddings in points: top, right, bottom, left.</summary>
    public double[] Padding { get; } = new double[4];

    /// <summary>Gets the border widths in points: top, right, bottom, left (0 when the style is none).</summary>
    public double[] BorderWidth { get; } = [3 * 0.75, 3 * 0.75, 3 * 0.75, 3 * 0.75];

    /// <summary>Gets the border styles: top, right, bottom, left, lowercase.</summary>
    public string[] BorderStyle { get; } = ["none", "none", "none", "none"];

    /// <summary>Gets the border colors: top, right, bottom, left; null for the text color.</summary>
    public CssColor?[] BorderColor { get; } = new CssColor?[4];

    /// <summary>Gets or sets the background color.</summary>
    public CssColor Background { get; set; } = new(0, 0, 0, 0);

    /// <summary>Gets or sets the URI of the background image, or null for none (CSS 2.1 §14.2.1, <c>background-image</c>).</summary>
    public string? BackgroundImage { get; set; }

    /// <summary>Gets or sets how the background image repeats: <c>repeat</c>, <c>repeat-x</c>, <c>repeat-y</c> or <c>no-repeat</c> (CSS 2.1 §14.2.1).</summary>
    public string BackgroundRepeat { get; set; } = "repeat";

    /// <summary>Gets or sets the fewest lines of a paragraph left at the bottom of a page (CSS 2.1 §13.3.2, <c>orphans</c>); inherited, 2 by default.</summary>
    public int Orphans { get; set; } = 2;

    /// <summary>Gets or sets the fewest lines of a paragraph carried to the top of a page (CSS 2.1 §13.3.2, <c>widows</c>); inherited, 2 by default.</summary>
    public int Widows { get; set; } = 2;

    /// <summary>Gets or sets the page type name the element asks for, or null for <c>auto</c> (CSS Paged Media Module Level 3 §8.1, <c>page</c>); not inherited.</summary>
    public string? Page { get; set; }

    /// <summary>Gets or sets whether a table's borders collapse (CSS 2.1 §17.6, <c>border-collapse</c>); inherited, false (separate) by default.</summary>
    public bool BorderCollapse { get; set; }

    /// <summary>Gets or sets the width in points, or NaN for auto (see <see cref="WidthPercent"/>).</summary>
    public double Width { get; set; } = double.NaN;

    /// <summary>Gets or sets the width as a percentage of the containing block, or NaN.</summary>
    public double WidthPercent { get; set; } = double.NaN;

    /// <summary>Gets or sets the height in points, or NaN for auto.</summary>
    public double Height { get; set; } = double.NaN;

    /// <summary>Gets or sets the least width; unset for 0.</summary>
    public CssSize MinWidth { get; set; } = CssSize.None;

    /// <summary>Gets or sets the greatest width; unset for none.</summary>
    public CssSize MaxWidth { get; set; } = CssSize.None;

    /// <summary>Gets or sets the least height in points, or NaN for 0 (a percentage of an auto-height containing block computes to 0).</summary>
    public double MinHeight { get; set; } = double.NaN;

    /// <summary>Gets or sets the greatest height in points, or NaN for none.</summary>
    public double MaxHeight { get; set; } = double.NaN;

    /// <summary>Gets or sets a value indicating whether <c>width</c> and <c>height</c> size the border box (<c>box-sizing: border-box</c>).</summary>
    public bool BorderBox { get; set; }

    /// <summary>Gets the corner radii in points: top-left, top-right, bottom-right, bottom-left.</summary>
    public double[] BorderRadius { get; } = new double[4];

    /// <summary>Gets or sets the vertical alignment in the line.</summary>
    public CssVerticalAlign VerticalAlign { get; set; }

    /// <summary>Gets or sets how far a <see cref="CssVerticalAlign.Length"/> alignment raises the box, in points.</summary>
    public double VerticalAlignLength { get; set; }

    /// <summary>Gets or sets a <see cref="CssVerticalAlign.Length"/> alignment given as a percentage of the line height, or NaN.</summary>
    public double VerticalAlignPercent { get; set; } = double.NaN;

    /// <summary>Gets or sets the break before the box.</summary>
    public CssBreak BreakBefore { get; set; }

    /// <summary>Gets or sets the break after the box.</summary>
    public CssBreak BreakAfter { get; set; }

    /// <summary>Gets or sets a value indicating whether breaks inside the box are avoided.</summary>
    public bool AvoidBreakInside { get; set; }

    /// <summary>Gets or sets the <c>content</c> of a pseudo-element or a page-margin box as specified, or null for <c>normal</c>.</summary>
    public IReadOnlyList<CssComponent>? Content { get; set; }

    /// <summary>Gets or sets the counters <c>counter-reset</c> resets, in order, with their values; null for none (CSS 2.1 §12.4).</summary>
    public IReadOnlyList<(string Name, int Value)>? CounterReset { get; set; }

    /// <summary>Gets or sets the counters <c>counter-increment</c> increments, in order, with their steps; null for none.</summary>
    public IReadOnlyList<(string Name, int Value)>? CounterIncrement { get; set; }

    /// <summary>Gets or sets the style of the element's <c>::before</c> pseudo-element when one is generated, or null (CSS 2.1 §12.1).</summary>
    public ComputedStyle? Before { get; set; }

    /// <summary>Gets or sets the style of the element's <c>::after</c> pseudo-element when one is generated, or null.</summary>
    public ComputedStyle? After { get; set; }

    /// <summary>
    /// Gets a value indicating whether a pseudo-element with this style is generated: its <c>content</c> is neither <c>normal</c> nor
    /// <c>none</c> (CSS 2.1 §12.2) and its <c>display</c> is not <c>none</c>.
    /// </summary>
    public bool Generates => Display != CssDisplay.None && Content is { Count: > 0 } content
        && !(content.Count == 1 && (content[0].Token.IsIdent("none") || content[0].Token.IsIdent("normal")) && !content[0].IsFunction);

    /// <summary>Gets a value indicating whether the face is bold (weight 600 or more).</summary>
    public bool Bold => FontWeight >= 600;

    /// <summary>Gets the used border width of side <paramref name="side"/>: 0 when its style is none or hidden.</summary>
    public double UsedBorder(int side) => BorderStyle[side] is "none" or "hidden" ? 0 : BorderWidth[side];

    /// <summary>Creates the style a child starts from: the inherited properties of this one, the others initial.</summary>
    public ComputedStyle Inherit() => new()
    {
        FontFamilies = FontFamilies,
        FontSize = FontSize,
        FontWeight = FontWeight,
        Italic = Italic,
        Color = Color,
        LineHeight = LineHeight,
        TextAlign = TextAlign,
        TextIndent = TextIndent,
        TextTransform = TextTransform,
        WhiteSpace = WhiteSpace,
        ListStyleType = ListStyleType,
        Underline = Underline,
        LineThrough = LineThrough,
        UnderlineColor = UnderlineColor,
        LineThroughColor = LineThroughColor,
        Quotes = Quotes,
        BorderCollapse = BorderCollapse,
        Orphans = Orphans,
        Widows = Widows,
        Language = Language,
        Custom = Custom,
    };
}
