using Broadside.Graphics;
using Broadside.Structure;

namespace Broadside.Layout.Flow;

/// <summary>
/// A horizontal line across the content area between blocks, such as a separator above a total. Decoration, not content: tagged output
/// marks it as a layout artifact and adds no structure element. A rule that does not fit below the cursor starts a page.
/// </summary>
/// <remarks>ISO 32000-2 §8.5.3.2 (stroking a path, <c>S</c>, at the line width <c>w</c>), §8.4.3.6 (the dash pattern of a dashed or dotted rule) and §14.8.2.2.2 (a <c>Layout</c> artifact).</remarks>
public sealed class Rule : FlowBlock
{
    /// <summary>Creates a black rule half a point thick, with 6 points of space above and below.</summary>
    public Rule()
        : base("Artifact")
    {
    }

    /// <summary>The thickness of the line in points; 0.5 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive and finite.</exception>
    public double Thickness
    {
        get;
        init => field = ImageBlock.Positive(value, nameof(value));
    } = 0.5;

    /// <summary>The colour of the line, or null (the default) for black.</summary>
    public PdfColor? Color { get; init; }

    /// <summary>How the line is drawn; <see cref="BorderLineStyle.Solid"/> by default. A double rule thinner than 1.5 points is drawn solid.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined style.</exception>
    /// <remarks>CSS 2.1 §8.5.3 (the border styles an HTML <c>hr</c> draws its top border in).</remarks>
    public BorderLineStyle LineStyle
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown line style.");
    }

    /// <summary>The space above in points, dropped at the top of a page; 6 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double SpaceBefore
    {
        get;
        init => field = ImageBlock.NotNegative(value, nameof(value));
    } = 6;

    /// <summary>The space below in points; 6 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public double SpaceAfter
    {
        get;
        init => field = ImageBlock.NotNegative(value, nameof(value));
    } = 6;

    private static void Line(PdfCanvas canvas, FlowContext context, double y)
    {
        canvas.MoveTo(context.Left, y);
        canvas.LineTo(context.Right, y);
        canvas.Stroke();
    }

    internal override void Validate(int index)
    {
    }

    internal override ContentWidths MeasureWidths(FlowServices services) => default;

    internal override void LayOut(FlowContext context)
    {
        context.AddSpace(SpaceBefore);
        context.EnsureRoom(Thickness);
        if (context.Drawing)
        {
            context.BeginPart(new FlowPart("Artifact", PdfArtifactType.Layout, null));
            PdfCanvas canvas = context.Canvas;
            double y = context.CursorY - (Thickness / 2);
            canvas.SaveState();
            canvas.SetStrokeColor(Color ?? PdfColor.FromGray(0));
            if (LineStyle == BorderLineStyle.DoubleLine && Thickness >= 1.5)
            {
                // Two lines each a third of the thickness, a third apart (CSS 2.1 §8.5.3, double).
                double third = Thickness / 3;
                canvas.SetLineWidth(third);
                Line(canvas, context, context.CursorY - (third / 2));
                Line(canvas, context, context.CursorY - Thickness + (third / 2));
            }
            else
            {
                canvas.SetLineWidth(Thickness);
                if (LineStyle == BorderLineStyle.Dotted)
                {
                    // Round caps on zero-length dashes draw dots one thickness across (ISO 32000-2 §8.4.3.6).
                    canvas.SetLineCap(LineCap.Round);
                    canvas.SetDashPattern([0, Thickness * 2], 0);
                }
                else if (LineStyle == BorderLineStyle.Dashed)
                {
                    canvas.SetDashPattern([Thickness * 3, Thickness * 2], 0);
                }

                Line(canvas, context, y);
            }

            canvas.RestoreState();
            context.EndPart();
        }

        context.Advance(Thickness);
        context.AddSpace(SpaceAfter);
    }
}
