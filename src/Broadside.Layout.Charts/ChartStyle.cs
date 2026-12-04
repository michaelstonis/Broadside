using System.Globalization;
using Broadside.Fonts;
using Broadside.Graphics;

namespace Broadside.Layout.Flow;

/// <summary>
/// How a chart looks: the series colors, the legend, value labels, the number format and the font of its text. Immutable: each
/// <c>With*</c> returns a new instance, so one style serves many charts and threads.
/// </summary>
/// <remarks>
/// <para>
/// Colors are DeviceRGB (ISO 32000-2 §8.6.4.3). The <see cref="DefaultPalette"/> keeps at least 3:1 contrast against white for every
/// color (WCAG 2.2 success criterion 1.4.11, non-text contrast), and its colors stay apart under simulated protanopia, deuteranopia and
/// tritanopia. Color is never the only difference: filled series also differ by hatching, and lines and points by dash pattern and
/// marker shape.
/// </para>
/// </remarks>
public sealed class ChartStyle
{
    private PdfColor[] _palette;

    /// <summary>Creates the default style: the <see cref="DefaultPalette"/>, a legend, no value labels, 8-point text in the document's body font.</summary>
    public ChartStyle()
    {
        _palette = [.. DefaultPalette];
    }

    /// <summary>
    /// Gets the default series colors: blue <c>#0072B2</c>, vermilion <c>#D55E00</c>, green <c>#00785A</c>, reddish purple <c>#A6427C</c>
    /// and dark gray <c>#404040</c>, after the Okabe-Ito palette, darkened where needed to keep 3:1 contrast against white.
    /// </summary>
    public static IReadOnlyList<PdfColor> DefaultPalette { get; } =
    [
        PdfColor.FromHex("#0072B2"),
        PdfColor.FromHex("#D55E00"),
        PdfColor.FromHex("#00785A"),
        PdfColor.FromHex("#A6427C"),
        PdfColor.FromHex("#404040"),
    ];

    /// <summary>Gets the series colors, used in order and repeated when there are more series (the hatching then still tells them apart).</summary>
    public IReadOnlyList<PdfColor> Palette => _palette;

    /// <summary>Gets a value indicating whether the chart has a legend below it; true by default. A pie or donut lists its categories.</summary>
    public bool ShowLegend { get; private set; } = true;

    /// <summary>Gets a value indicating whether each value is written next to its bar, point or slice; false by default.</summary>
    public bool ShowValues { get; private set; }

    /// <summary>
    /// Gets the .NET numeric format string of values in labels, the alternate text and the data table, or null (the default) for
    /// <c>#,##0.##</c>. Axis ticks use it too when set.
    /// </summary>
    public string? NumberFormat { get; private set; }

    /// <summary>Gets the culture numbers are formatted in; the invariant culture by default.</summary>
    public IFormatProvider FormatProvider { get; private set; } = CultureInfo.InvariantCulture;

    /// <summary>Gets the font family of the chart's text in the document builder, or null (the default) for the theme's body font.</summary>
    public FontFamily? Font { get; private set; }

    /// <summary>
    /// Gets the font of the chart's text when drawing on a bare canvas with <c>DrawChart</c>, or null (the default). The document builder
    /// uses it before <see cref="Font"/> when set.
    /// </summary>
    public PdfCanvasFont? CanvasFont { get; private set; }

    /// <summary>Gets the size of the chart's text in points; 8 by default.</summary>
    public double FontSize { get; private set; } = 8;

    /// <summary>Returns a style with <paramref name="colors"/> as the series colors.</summary>
    /// <param name="colors">The colors, in series order.</param>
    /// <returns>The new style.</returns>
    /// <exception cref="ArgumentException"><paramref name="colors"/> is empty.</exception>
    public ChartStyle WithPalette(params ReadOnlySpan<PdfColor> colors)
    {
        if (colors.IsEmpty)
        {
            throw new ArgumentException("A palette needs at least one color.", nameof(colors));
        }

        ChartStyle copy = Copy();
        copy._palette = colors.ToArray();
        return copy;
    }

    /// <summary>Returns a style that shows or hides the legend.</summary>
    /// <param name="show">Whether to show it.</param>
    /// <returns>The new style.</returns>
    public ChartStyle WithLegend(bool show)
    {
        ChartStyle copy = Copy();
        copy.ShowLegend = show;
        return copy;
    }

    /// <summary>Returns a style that writes or omits each value next to its mark.</summary>
    /// <param name="show">Whether to write them.</param>
    /// <returns>The new style.</returns>
    public ChartStyle WithValues(bool show)
    {
        ChartStyle copy = Copy();
        copy.ShowValues = show;
        return copy;
    }

    /// <summary>Returns a style that formats numbers with <paramref name="format"/>, such as <c>C0</c>, <c>0.0'%'</c> or <c>#,##0</c>.</summary>
    /// <param name="format">A .NET standard or custom numeric format string.</param>
    /// <param name="provider">The culture to format in, or null for the invariant culture.</param>
    /// <returns>The new style.</returns>
    /// <exception cref="ArgumentException"><paramref name="format"/> is null, empty or white space, or is not a numeric format string.</exception>
    public ChartStyle WithNumberFormat(string format, IFormatProvider? provider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        provider ??= CultureInfo.InvariantCulture;
        try
        {
            _ = 1234.5.ToString(format, provider);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException($"{format} is not a numeric format string.", nameof(format), exception);
        }

        ChartStyle copy = Copy();
        copy.NumberFormat = format;
        copy.FormatProvider = provider;
        return copy;
    }

    /// <summary>Returns a style whose text is set in <paramref name="family"/> by the document builder.</summary>
    /// <param name="family">The font family; its regular face is used.</param>
    /// <returns>The new style.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="family"/> is null.</exception>
    public ChartStyle WithFont(FontFamily family)
    {
        ArgumentNullException.ThrowIfNull(family);
        ChartStyle copy = Copy();
        copy.Font = family;
        return copy;
    }

    /// <summary>Returns a style whose text is set in <paramref name="font"/>, a font of the document drawn on; a bare canvas needs one.</summary>
    /// <param name="font">The font, such as one from <see cref="PdfDocument.EmbedFont(ReadOnlyMemory{byte})"/> or <see cref="FontFamily.Embed(PdfDocument)"/>.</param>
    /// <returns>The new style.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="font"/> is null.</exception>
    public ChartStyle WithFont(PdfCanvasFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        ChartStyle copy = Copy();
        copy.CanvasFont = font;
        return copy;
    }

    /// <summary>Returns a style whose text is <paramref name="size"/> points.</summary>
    /// <param name="size">The size in points.</param>
    /// <returns>The new style.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is not positive and finite.</exception>
    public ChartStyle WithFontSize(double size)
    {
        if (!(size > 0 && double.IsFinite(size)))
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "The font size shall be positive and finite.");
        }

        ChartStyle copy = Copy();
        copy.FontSize = size;
        return copy;
    }

    /// <summary>Formats a value as the style says.</summary>
    internal string Format(double value) => (value == 0 ? 0 : value).ToString(NumberFormat ?? "#,##0.##", FormatProvider);

    private ChartStyle Copy() => (ChartStyle)MemberwiseClone();
}
