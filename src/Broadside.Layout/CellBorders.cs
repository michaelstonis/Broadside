namespace Broadside.Layout.Flow;

/// <summary>
/// The four sides of a table cell's border, each with its own width, color and line style. In the collapsing border model (the
/// default, <see cref="TableStyle.CollapseBorders"/>) each side is centered on the grid line it lies on; in the separated model it lies
/// inside the cell's box. A side of width 0 draws nothing.
/// </summary>
/// <remarks>CSS 2.1 §17.6 (borders of table cells: §17.6.1 the separated model, §17.6.2 the collapsing model, §17.6.3 border styles); ISO 32000-2 §14.8.5.4.2 (the <c>BorderThickness</c>, <c>BorderColor</c> and <c>BorderStyle</c> layout attributes).</remarks>
public readonly record struct CellBorders
{
    /// <summary>Borders of the four sides given.</summary>
    /// <param name="top">The top side.</param>
    /// <param name="right">The right side.</param>
    /// <param name="bottom">The bottom side.</param>
    /// <param name="left">The left side.</param>
    public CellBorders(BorderSide top, BorderSide right, BorderSide bottom, BorderSide left)
    {
        Top = top;
        Right = right;
        Bottom = bottom;
        Left = left;
    }

    /// <summary>Gets the top side.</summary>
    public BorderSide Top { get; }

    /// <summary>Gets the right side.</summary>
    public BorderSide Right { get; }

    /// <summary>Gets the bottom side.</summary>
    public BorderSide Bottom { get; }

    /// <summary>Gets the left side.</summary>
    public BorderSide Left { get; }

    /// <summary>Borders whose four sides are <paramref name="side"/>.</summary>
    /// <param name="side">The side.</param>
    /// <returns>The borders.</returns>
    public static CellBorders All(BorderSide side) => new(side, side, side, side);

    /// <summary>Gets whether any side has a width.</summary>
    internal bool IsVisible => Top.Width > 0 || Right.Width > 0 || Bottom.Width > 0 || Left.Width > 0;
}
