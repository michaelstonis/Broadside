namespace Broadside.Layout.Flow;

/// <summary>The kinds of chart <see cref="ChartBuilderExtensions"/> draws.</summary>
/// <remarks>Not a specification concept: each kind is drawn as vector paths and text (ISO 32000-2 §8.5 and §9.4) inside a <c>Figure</c>.</remarks>
public enum ChartKind
{
    /// <summary>Horizontal bars, one group per category and one bar per series, extending from the zero line.</summary>
    Bar,

    /// <summary>Horizontal bars, one per category, with the series stacked: positive values to the right of zero, negative to the left.</summary>
    StackedBar,

    /// <summary>Vertical bars, one group per category and one bar per series, extending from the zero line.</summary>
    Column,

    /// <summary>Vertical bars, one per category, with the series stacked: positive values above zero, negative below.</summary>
    StackedColumn,

    /// <summary>One line per series through its values at the categories, each with its own dash pattern and marker shape.</summary>
    Line,

    /// <summary>The series filled from the zero line and stacked on each other, so no series hides another.</summary>
    Area,

    /// <summary>The first series as slices of a circle, one per category; every value shall be zero or positive, and not all zero.</summary>
    Pie,

    /// <summary>A pie with a hole in the middle; the same rules as <see cref="Pie"/>.</summary>
    Donut,

    /// <summary>Points at (x, y): the first series holds the x values, each later series the y values plotted against them.</summary>
    Scatter,
}
