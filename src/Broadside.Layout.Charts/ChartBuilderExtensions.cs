using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Broadside.Fonts;
using Broadside.Graphics;

namespace Broadside.Layout.Flow;

/// <summary>
/// Business charts for the document builder and for any <see cref="PdfCanvas"/>: bar, column, line, area, pie, donut and scatter charts
/// drawn as vectors, so they print sharp at any resolution, and described for assistive technology from their data.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>), §14.9.3 (alternate descriptions) and §14.8.4.8.3 (<c>Table</c>, <c>TH</c>, <c>TD</c>);
/// ISO 14289-2 §8.2. In tagged output a chart is a <c>Figure</c> whose alternate text names its kind and title and lists its values, and
/// its data can follow it as a table with header cells, which a screen reader navigates cell by cell.
/// </para>
/// <para>
/// Value axes take "nice" ticks (1, 2 or 5 times a power of ten) and include zero for bars, columns and areas. Category labels too wide
/// for their column are turned 45 degrees, and shortened with an ellipsis past a third of the box. Invalid data throws when the chart is
/// added: empty data, NaN or infinite values, series of different lengths, a pie or donut with negative values, all zeros or more than
/// one series, and a scatter chart with fewer than two series.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class ChartBuilderExtensions
{
    private static readonly ChartStyle DefaultStyle = new();

    private static readonly ConditionalWeakTable<PdfDocument, ConcurrentDictionary<FontFamily, PdfCanvasFont>> Fonts = [];

    /// <summary>Charts in the document builder.</summary>
    /// <param name="container">The container the chart is added to.</param>
    extension(ContainerBuilder container)
    {
        /// <summary>
        /// Adds a chart (<c>Figure</c>) of <paramref name="width"/> by <paramref name="height"/> whose alternate text is generated from
        /// <paramref name="title"/> and the data, such as <c>Column chart, Revenue by quarter: Q1 120, Q2 135.</c> (values past 600
        /// characters are counted instead of listed). With <paramref name="includeDataTable"/>, a table of the data follows it, captioned with
        /// <paramref name="title"/>: a header row of the category title and the series names, then one row per category headed by its name.
        /// </summary>
        /// <param name="kind">The kind of chart.</param>
        /// <param name="data">The categories and series; copied, so later changes do not reach the chart.</param>
        /// <param name="width">The width of the chart.</param>
        /// <param name="height">The height of the chart.</param>
        /// <param name="title">What the chart shows, such as <c>Revenue by quarter</c>: the start of its alternate text and the data table's caption.</param>
        /// <param name="style">The colors, legend, value labels, number format and font; null for the defaults in the theme's body font.</param>
        /// <param name="includeDataTable">Whether a table of the data follows the chart.</param>
        /// <returns>The chart's builder: give it a visible caption with <see cref="DrawingElement.Caption"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not defined, or <paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
        /// <exception cref="ArgumentException"><paramref name="title"/> is null, empty or white space, or the data cannot be drawn as <paramref name="kind"/>.</exception>
        /// <remarks>
        /// ISO 32000-2 §14.8.4.8.5, §14.9.3 and §14.8.4.8.3; ISO 14289-2 §8.2. The chart is laid out like a drawing (scaled down to fit the
        /// space it is in, starting a page when it does not fit below the content before it) and kept on the page of the table that follows.
        /// Its text is set in <see cref="ChartStyle.CanvasFont"/>, else <see cref="ChartStyle.Font"/>, else the theme's body font.
        /// </remarks>
        public DrawingElement Chart(ChartKind kind, ChartData data, Length width, Length height, string title, ChartStyle? style = null, bool includeDataTable = false)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(title);
            ChartSnapshot snapshot = ChartSnapshot.Create(kind, data);
            ChartStyle drawn = style ?? DefaultStyle;
            PdfDocument document = container.Document;
            FontFamily family = drawn.Font ?? container.Theme.BodyFont;
            PdfCanvasFont? font = drawn.CanvasFont;
            DrawingElement chart = container.Drawing(
                width,
                height,
                snapshot.Describe(title, drawn),
                (canvas, box) => ChartRenderer.Draw(canvas, box, snapshot, drawn, font ?? FontOf(document, family)));
            if (includeDataTable)
            {
                chart.KeepWithNext();
                AddTable(container, snapshot, title.Trim(), drawn);
            }

            return chart;
        }
    }

    /// <summary>The regular face of <paramref name="family"/> in <paramref name="document"/>, embedded once per document however many charts use it.</summary>
    private static PdfCanvasFont FontOf(PdfDocument document, FontFamily family) =>
        Fonts.GetValue(document, static _ => new ConcurrentDictionary<FontFamily, PdfCanvasFont>()).GetOrAdd(family, static (key, owner) => key.Embed(owner), document);

    /// <remarks>
    /// The table is captioned with the chart's title. The caption is bound to the table it is declared on, so it becomes the table's
    /// <c>Caption</c> and never a second one of a captioned chart before it (ISO 32000-2 §14.8.4.4, Table 368).
    /// </remarks>
    private static void AddTable(ContainerBuilder container, ChartSnapshot snapshot, string title, ChartStyle style)
    {
        container.Table(table =>
        {
            table.Header(row =>
            {
                row.HeaderCell(snapshot.CategoryTitle);
                foreach (ChartSeries series in snapshot.Series)
                {
                    row.HeaderCell(series.Name).AlignRight();
                }
            });
            for (int c = 0; c < snapshot.Categories.Length; c++)
            {
                table.Row((snapshot, c, style), static (row, state) =>
                {
                    row.HeaderCell(state.snapshot.Categories[state.c]);
                    foreach (ChartSeries series in state.snapshot.Series)
                    {
                        row.Cell(state.style.Format(series.Values[state.c])).AlignRight();
                    }
                });
            }
        }).Caption(title);
    }
}
