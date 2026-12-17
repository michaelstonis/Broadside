using Broadside.Graphics;
using Broadside.Structure;

namespace Broadside.Layout.Flow;

/// <summary>How the line of one side of a box border is drawn.</summary>
/// <remarks>CSS 2.1 §8.5.3 (<c>border-style</c>: <c>solid</c>, <c>dashed</c>, <c>dotted</c>, <c>double</c>); ISO 32000-2 §8.4.3.6 (the dash pattern).</remarks>
public enum BorderLineStyle
{
    /// <summary>A single solid line.</summary>
    Solid,

    /// <summary>A series of dashes, each three times the width long, with gaps twice the width.</summary>
    Dashed,

    /// <summary>A series of round dots one width across.</summary>
    Dotted,

    /// <summary>Two solid lines, each a third of the width, with a third between them.</summary>
    DoubleLine,
}

/// <summary>One side of a box border: its width, color and line style. A width of 0 draws nothing.</summary>
/// <remarks>CSS 2.1 §8.5.1, §8.5.2 and §8.5.3; ISO 32000-2 §14.8.5.4.2 (the <c>BorderThickness</c>, <c>BorderColor</c> and <c>BorderStyle</c> layout attributes).</remarks>
public readonly record struct BorderSide
{
    /// <summary>A side <paramref name="width"/> points wide in <paramref name="color"/> (null for black), drawn as <paramref name="style"/>.</summary>
    /// <param name="width">The width in points.</param>
    /// <param name="color">The color, or null for black.</param>
    /// <param name="style">The line style.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative or not finite, or <paramref name="style"/> is not defined.</exception>
    /// <exception cref="ArgumentException"><paramref name="color"/> is a pattern.</exception>
    public BorderSide(double width, PdfColor? color, BorderLineStyle style)
    {
        Width = ImageBlock.NotNegative(width, nameof(width));
        Color = color is { Pattern: not null } ? throw new ArgumentException("A border color shall not be a pattern.", nameof(color)) : color;
        Style = Enum.IsDefined(style) ? style : throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown border line style.");
    }

    /// <summary>A side that draws nothing (the default value).</summary>
    public static BorderSide None => default;

    /// <summary>The width in points.</summary>
    public double Width { get; }

    /// <summary>The color, or null for black.</summary>
    public PdfColor? Color { get; }

    /// <summary>The line style.</summary>
    public BorderLineStyle Style { get; }
}

/// <summary>
/// What is drawn around and behind a box: a border per side, a background color, the padding between the border and the content, and
/// an optional corner radius. The decoration is drawn as a layout artifact, so it adds nothing to the structure tree. Immutable.
/// </summary>
/// <remarks>
/// <para>
/// CSS 2.1 §8.1 (the box model: content, padding, border), §8.4 (padding), §8.5 (borders) and §14.2 (the background, painted under the
/// border box); CSS Backgrounds and Borders Level 3 §5 (<c>border-radius</c>, one radius for every corner here). ISO 32000-2 §8.5.2 and
/// §8.5.3 (path construction and painting) and §14.8.2.2 (artifacts).
/// </para>
/// <para>
/// A box that breaks across pages is sliced: its top border and padding are drawn on its first page only, its bottom border and padding
/// on its last page only, and the left and right sides on every page (CSS Fragmentation Level 3, <c>box-decoration-break: slice</c>).
/// Rounded corners round the background; the border follows them when its four sides are alike, and is drawn square otherwise.
/// </para>
/// </remarks>
public sealed record BoxDecoration
{
    /// <summary>A decoration that draws nothing and adds no padding.</summary>
    public static BoxDecoration None { get; } = new();

    /// <summary>Gets the top side of the border.</summary>
    public BorderSide Top { get; init; }

    /// <summary>Gets the right side of the border.</summary>
    public BorderSide Right { get; init; }

    /// <summary>Gets the bottom side of the border.</summary>
    public BorderSide Bottom { get; init; }

    /// <summary>Gets the left side of the border.</summary>
    public BorderSide Left { get; init; }

    /// <summary>Gets the background color filling the border box, or null for none.</summary>
    /// <exception cref="ArgumentException">The color is a pattern.</exception>
    public PdfColor? Background
    {
        get;
        init => field = value is { Pattern: not null } ? throw new ArgumentException("A background color shall not be a pattern.", nameof(value)) : value;
    }

    /// <summary>Gets the space between the border and the content, per side.</summary>
    public CellPadding Padding { get; init; }

    /// <summary>Gets the radius of the corners in points; 0 (the default) for square corners.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double CornerRadius
    {
        get;
        init => field = ImageBlock.NotNegative(value, nameof(value));
    }

    /// <summary>Returns a copy whose four border sides are <paramref name="side"/>.</summary>
    /// <param name="side">The side.</param>
    /// <returns>The decoration.</returns>
    public BoxDecoration WithBorder(BorderSide side) => this with { Top = side, Right = side, Bottom = side, Left = side };

    /// <summary>The space the border and padding take above the content.</summary>
    internal double InsetTop => Top.Width + Padding.Top;

    /// <summary>The space the border and padding take right of the content.</summary>
    internal double InsetRight => Right.Width + Padding.Right;

    /// <summary>The space the border and padding take below the content.</summary>
    internal double InsetBottom => Bottom.Width + Padding.Bottom;

    /// <summary>The space the border and padding take left of the content.</summary>
    internal double InsetLeft => Left.Width + Padding.Left;

    /// <summary>Gets whether anything is drawn: a background or a border side with a width.</summary>
    internal bool IsVisible => Background is not null || Top.Width > 0 || Right.Width > 0 || Bottom.Width > 0 || Left.Width > 0;

    /// <summary>
    /// Paints the background and the border of the box from <paramref name="x"/>, <paramref name="top"/> down <paramref name="height"/>,
    /// <paramref name="width"/> wide, as one layout artifact. A fragment of a sliced box leaves out its top (<paramref name="openTop"/>)
    /// or bottom (<paramref name="openBottom"/>) side.
    /// </summary>
    internal void Paint(FlowContext context, double x, double top, double width, double height, bool openTop, bool openBottom)
    {
        if (!context.Drawing || !IsVisible || width <= 0 || height <= 0)
        {
            return;
        }

        context.BeginPart(new FlowPart("Artifact", PdfArtifactType.Layout, null));
        PdfCanvas canvas = context.Canvas;
        canvas.SaveState();
        var outer = new Edges(x, top, x + width, top - height);
        double t = openTop ? 0 : Top.Width;
        double b = openBottom ? 0 : Bottom.Width;
        double radius = Math.Min(CornerRadius, Math.Min(width, height) / 2);
        if (Background is { } background)
        {
            canvas.SetFillColor(background);
            RoundedPath(canvas, outer, radius, openTop, openBottom);
            canvas.Fill();
        }

        if (radius > 0 && Uniform(openTop, openBottom) is { } side)
        {
            StrokeRounded(canvas, outer, side, radius, openTop, openBottom);
        }
        else
        {
            var widths = new Edges(Left.Width, t, Right.Width, b);
            if (t > 0)
            {
                PaintSide(canvas, Top, outer, widths, 0);
            }

            if (Right.Width > 0)
            {
                PaintSide(canvas, Right, outer, widths, 1);
            }

            if (b > 0)
            {
                PaintSide(canvas, Bottom, outer, widths, 2);
            }

            if (Left.Width > 0)
            {
                PaintSide(canvas, Left, outer, widths, 3);
            }
        }

        canvas.RestoreState();
        context.EndPart();
    }

    /// <summary>The side every drawn side matches (width, color and style), or null when they differ or none is drawn.</summary>
    private BorderSide? Uniform(bool openTop, bool openBottom)
    {
        BorderSide? found = null;
        foreach ((BorderSide side, bool drawn) in (ReadOnlySpan<(BorderSide, bool)>)[(Top, !openTop), (Right, true), (Bottom, !openBottom), (Left, true)])
        {
            if (!drawn)
            {
                continue;
            }

            if (found is null)
            {
                found = side;
            }
            else if (found.Value != side)
            {
                return null;
            }
        }

        return found is { Width: > 0 } ? found : null;
    }

    /// <summary>A rectangle's edges: left, top, right and bottom (also used for the four widths of a border).</summary>
    private readonly record struct Edges(double Left, double Top, double Right, double Bottom)
    {
        /// <summary>This rectangle moved in by <paramref name="fraction"/> of <paramref name="widths"/> on each side.</summary>
        public Edges Inset(Edges widths, double fraction) =>
            new(Left + (widths.Left * fraction), Top - (widths.Top * fraction), Right - (widths.Right * fraction), Bottom + (widths.Bottom * fraction));
    }

    /// <summary>Paints side <paramref name="index"/> (0 top, 1 right, 2 bottom, 3 left) of the border, its corners mitered to its neighbors.</summary>
    private static void PaintSide(PdfCanvas canvas, BorderSide side, Edges outer, Edges widths, int index)
    {
        PdfColor color = side.Color ?? PdfColor.FromGray(0);
        switch (side.Style)
        {
            case BorderLineStyle.DoubleLine when side.Width >= 1.5:
                canvas.SetFillColor(color);
                Band(canvas, outer.Inset(widths, 0), outer.Inset(widths, 1.0 / 3), index);
                Band(canvas, outer.Inset(widths, 2.0 / 3), outer.Inset(widths, 1), index);
                canvas.Fill();
                break;
            case BorderLineStyle.Dashed or BorderLineStyle.Dotted:
                {
                    Edges middle = outer.Inset(widths, 0.5);
                    (double x1, double y1, double x2, double y2) = index switch
                    {
                        0 => (middle.Left, middle.Top, middle.Right, middle.Top),
                        1 => (middle.Right, middle.Top, middle.Right, middle.Bottom),
                        2 => (middle.Left, middle.Bottom, middle.Right, middle.Bottom),
                        _ => (middle.Left, middle.Top, middle.Left, middle.Bottom),
                    };
                    SetDash(canvas, side);
                    canvas.MoveTo(x1, y1);
                    canvas.LineTo(x2, y2);
                    canvas.Stroke();
                    break;
                }

            default:
                canvas.SetFillColor(color);
                Band(canvas, outer, outer.Inset(widths, 1), index);
                canvas.Fill();
                break;
        }
    }

    /// <summary>Adds the trapezoid of side <paramref name="index"/> between the rectangles <paramref name="outer"/> and <paramref name="inner"/>.</summary>
    private static void Band(PdfCanvas canvas, Edges outer, Edges inner, int index)
    {
        switch (index)
        {
            case 0:
                canvas.MoveTo(outer.Left, outer.Top);
                canvas.LineTo(outer.Right, outer.Top);
                canvas.LineTo(inner.Right, inner.Top);
                canvas.LineTo(inner.Left, inner.Top);
                break;
            case 1:
                canvas.MoveTo(outer.Right, outer.Top);
                canvas.LineTo(outer.Right, outer.Bottom);
                canvas.LineTo(inner.Right, inner.Bottom);
                canvas.LineTo(inner.Right, inner.Top);
                break;
            case 2:
                canvas.MoveTo(outer.Left, outer.Bottom);
                canvas.LineTo(inner.Left, inner.Bottom);
                canvas.LineTo(inner.Right, inner.Bottom);
                canvas.LineTo(outer.Right, outer.Bottom);
                break;
            default:
                canvas.MoveTo(outer.Left, outer.Top);
                canvas.LineTo(inner.Left, inner.Top);
                canvas.LineTo(inner.Left, inner.Bottom);
                canvas.LineTo(outer.Left, outer.Bottom);
                break;
        }

        canvas.ClosePath();
    }

    /// <summary>Sets the stroke of a side: its width and color, and the dash pattern of a dashed or dotted side.</summary>
    private static void SetDash(PdfCanvas canvas, BorderSide side)
    {
        canvas.SetLineWidth(side.Width);
        canvas.SetStrokeColor(side.Color ?? PdfColor.FromGray(0));
        if (side.Style == BorderLineStyle.Dotted)
        {
            // Round caps on zero-length dashes draw dots one width across (ISO 32000-2 §8.4.3.6).
            canvas.SetLineCap(LineCap.Round);
            canvas.SetDashPattern([0, side.Width * 2], 0);
        }
        else if (side.Style == BorderLineStyle.Dashed)
        {
            canvas.SetLineCap(LineCap.Butt);
            canvas.SetDashPattern([side.Width * 3, side.Width * 2], 0);
        }
        else
        {
            canvas.SetLineCap(LineCap.Butt);
            canvas.SetDashPattern([], 0);
        }
    }

    /// <summary>Strokes a border whose drawn sides are all <paramref name="side"/> along the rounded outline, inset by half its width.</summary>
    private static void StrokeRounded(PdfCanvas canvas, Edges outer, BorderSide side, double radius, bool openTop, bool openBottom)
    {
        if (side.Style == BorderLineStyle.DoubleLine && side.Width >= 1.5)
        {
            double third = side.Width / 3;
            var thin = new BorderSide(third, side.Color, BorderLineStyle.Solid);
            SetDash(canvas, thin);
            OutlinePath(canvas, Inset(outer, third / 2, openTop, openBottom), Math.Max(0, radius - (third / 2)), openTop, openBottom);
            canvas.Stroke();
            OutlinePath(canvas, Inset(outer, side.Width - (third / 2), openTop, openBottom), Math.Max(0, radius - side.Width + (third / 2)), openTop, openBottom);
            canvas.Stroke();
            return;
        }

        SetDash(canvas, side);
        OutlinePath(canvas, Inset(outer, side.Width / 2, openTop, openBottom), Math.Max(0, radius - (side.Width / 2)), openTop, openBottom);
        canvas.Stroke();
    }

    /// <summary><paramref name="edges"/> moved in by <paramref name="amount"/>, except at an open top or bottom.</summary>
    private static Edges Inset(Edges edges, double amount, bool openTop, bool openBottom) =>
        new(edges.Left + amount, openTop ? edges.Top : edges.Top - amount, edges.Right - amount, openBottom ? edges.Bottom : edges.Bottom + amount);

    /// <summary>The control-point distance of a quarter circle drawn as one cubic Bézier curve, as a fraction of its radius.</summary>
    private const double Kappa = 0.5522847498;

    /// <summary>Adds the closed outline of <paramref name="edges"/> with rounded corners, square where the box is open.</summary>
    private static void RoundedPath(PdfCanvas canvas, Edges edges, double radius, bool openTop, bool openBottom)
    {
        if (radius <= 0)
        {
            canvas.Rectangle(edges.Left, edges.Bottom, edges.Right - edges.Left, edges.Top - edges.Bottom);
            return;
        }

        double top = openTop ? 0 : radius;
        double bottom = openBottom ? 0 : radius;
        canvas.MoveTo(edges.Left + top, edges.Top);
        canvas.LineTo(edges.Right - top, edges.Top);
        Corner(canvas, edges.Right - top, edges.Top, edges.Right, edges.Top - top, top, horizontalFirst: true);
        canvas.LineTo(edges.Right, edges.Bottom + bottom);
        Corner(canvas, edges.Right, edges.Bottom + bottom, edges.Right - bottom, edges.Bottom, bottom, horizontalFirst: false);
        canvas.LineTo(edges.Left + bottom, edges.Bottom);
        Corner(canvas, edges.Left + bottom, edges.Bottom, edges.Left, edges.Bottom + bottom, bottom, horizontalFirst: true);
        canvas.LineTo(edges.Left, edges.Top - top);
        Corner(canvas, edges.Left, edges.Top - top, edges.Left + top, edges.Top, top, horizontalFirst: false);
        canvas.ClosePath();
    }

    /// <summary>
    /// Adds the outline a rounded border is stroked along: closed when the box has both a top and a bottom, else the open sides left out
    /// (two lines down the sides for a middle fragment).
    /// </summary>
    private static void OutlinePath(PdfCanvas canvas, Edges edges, double radius, bool openTop, bool openBottom)
    {
        if (!openTop && !openBottom)
        {
            RoundedPath(canvas, edges, radius, false, false);
            return;
        }

        double top = openTop ? 0 : radius;
        double bottom = openBottom ? 0 : radius;
        if (openTop && openBottom)
        {
            canvas.MoveTo(edges.Left, edges.Top);
            canvas.LineTo(edges.Left, edges.Bottom);
            canvas.MoveTo(edges.Right, edges.Top);
            canvas.LineTo(edges.Right, edges.Bottom);
            return;
        }

        if (openTop)
        {
            // Down the left side, along the bottom, up the right side.
            canvas.MoveTo(edges.Left, edges.Top);
            canvas.LineTo(edges.Left, edges.Bottom + bottom);
            Corner(canvas, edges.Left, edges.Bottom + bottom, edges.Left + bottom, edges.Bottom, bottom, horizontalFirst: false);
            canvas.LineTo(edges.Right - bottom, edges.Bottom);
            Corner(canvas, edges.Right - bottom, edges.Bottom, edges.Right, edges.Bottom + bottom, bottom, horizontalFirst: true);
            canvas.LineTo(edges.Right, edges.Top);
            return;
        }

        // Up the left side, along the top, down the right side.
        canvas.MoveTo(edges.Left, edges.Bottom);
        canvas.LineTo(edges.Left, edges.Top - top);
        Corner(canvas, edges.Left, edges.Top - top, edges.Left + top, edges.Top, top, horizontalFirst: false);
        canvas.LineTo(edges.Right - top, edges.Top);
        Corner(canvas, edges.Right - top, edges.Top, edges.Right, edges.Top - top, top, horizontalFirst: true);
        canvas.LineTo(edges.Right, edges.Bottom);
    }

    /// <summary>
    /// Adds a quarter circle of <paramref name="radius"/> from (<paramref name="x1"/>, <paramref name="y1"/>) to (<paramref name="x2"/>,
    /// <paramref name="y2"/>), leaving the start along the horizontal tangent when <paramref name="horizontalFirst"/>, else the vertical one.
    /// </summary>
    private static void Corner(PdfCanvas canvas, double x1, double y1, double x2, double y2, double radius, bool horizontalFirst)
    {
        if (radius <= 0)
        {
            canvas.LineTo(x2, y2);
            return;
        }

        double k = radius * Kappa;
        double dx = Math.Sign(x2 - x1);
        double dy = Math.Sign(y2 - y1);
        if (horizontalFirst)
        {
            canvas.CurveTo(x1 + (dx * k), y1, x2, y2 - (dy * k), x2, y2);
        }
        else
        {
            canvas.CurveTo(x1, y1 + (dy * k), x2 - (dx * k), y2, x2, y2);
        }
    }
}
