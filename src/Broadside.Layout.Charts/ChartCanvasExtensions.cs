using System.Diagnostics.CodeAnalysis;
using Broadside.Fonts;
using Broadside.Graphics;

namespace Broadside.Layout.Flow;

/// <summary>
/// Draws a chart on any <see cref="PdfCanvas"/>: a page, a form XObject, a drawing callback or a page template, as
/// <see cref="ChartBuilderExtensions"/> does in the document builder.
/// </summary>
/// <remarks>ISO 32000-2 §8.5 (paths) and §9.4 (text objects); the caller tags the drawing, as a <c>Figure</c> (§14.8.4.8.5) on a tagged page.</remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class ChartCanvasExtensions
{
    /// <summary>Charts on a canvas.</summary>
    /// <param name="canvas">The canvas.</param>
    extension(PdfCanvas canvas)
    {
        /// <summary>
        /// Draws a chart of <paramref name="data"/> into <paramref name="box"/>, as <c>Chart</c> does in the document builder, without tagging
        /// or alternate text: on a tagged page, draw it inside a <c>Figure</c> that describes it.
        /// </summary>
        /// <param name="kind">The kind of chart.</param>
        /// <param name="data">The categories and series.</param>
        /// <param name="box">The box in the canvas's current coordinates.</param>
        /// <param name="style">The style; it shall name a font of the canvas's document with <see cref="ChartStyle.WithFont(PdfCanvasFont)"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> or <paramref name="style"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not defined, or <paramref name="box"/> has no area or is not finite.</exception>
        /// <exception cref="ArgumentException"><paramref name="style"/> names no <see cref="ChartStyle.CanvasFont"/>, or the data cannot be drawn as <paramref name="kind"/>.</exception>
        /// <exception cref="InvalidOperationException">The canvas has a path under construction or a text object open.</exception>
        /// <remarks>
        /// ISO 32000-2 §8.5 (paths), §9.4 (text objects) and §8.4.2 (the drawing is inside <c>q</c> ... <c>Q</c>, so the canvas's state is
        /// unchanged after it).
        /// </remarks>
        public void DrawChart(ChartKind kind, ChartData data, PdfRectangle box, ChartStyle style)
        {
            ArgumentNullException.ThrowIfNull(canvas);
            ArgumentNullException.ThrowIfNull(style);
            if (!(box.Width > 0 && box.Height > 0 && double.IsFinite(box.Width) && double.IsFinite(box.Height)))
            {
                throw new ArgumentOutOfRangeException(nameof(box), box, "The box shall have a positive, finite width and height.");
            }

            ChartSnapshot snapshot = ChartSnapshot.Create(kind, data);
            PdfCanvasFont font = style.CanvasFont
                ?? throw new ArgumentException("A chart on a bare canvas needs a font of the canvas's document: set one with ChartStyle.WithFont(PdfCanvasFont).", nameof(style));
            ChartRenderer.Draw(canvas, box, snapshot, style, font);
        }
    }
}
