using Broadside.Fonts;
using Broadside.Graphics;

namespace Broadside.Layout.Flow;

/// <summary>Draws one chart into a box of a canvas as paths and text.</summary>
internal sealed class ChartRenderer
{
    /// <summary>The number of hatch patterns, the first being none.</summary>
    internal const int HatchCount = 6;

    /// <summary>The number of dash patterns and marker shapes of line and scatter series.</summary>
    internal const int ShapeCount = 6;

    private const double Gap = 4;
    private const double Sqrt2 = 1.4142135623730951;

    private static readonly PdfColor TextColor = PdfColor.FromHex("#333333");
    private static readonly PdfColor GridColor = PdfColor.FromHex("#D9D9D9");
    private static readonly PdfColor AxisColor = PdfColor.FromHex("#595959");
    private static readonly PdfColor White = PdfColor.FromGray(1);

    private static readonly double[][] Dashes = [[], [6, 3], [1.5, 2.5], [8, 3, 1.5, 3], [12, 4], [3, 2, 3, 6]];

    private readonly PdfCanvas _canvas;
    private readonly ChartSnapshot _data;
    private readonly ChartStyle _style;
    private readonly PdfCanvasFont _font;
    private readonly double _size;
    private readonly double _ascent;
    private readonly double _descent;
    private readonly double _line;
    private readonly string _ellipsis;
    private readonly List<PdfRectangle> _labels = [];
    private PdfColor? _fill;
    private PdfRectangle _area;

    private ChartRenderer(PdfCanvas canvas, PdfRectangle box, ChartSnapshot data, ChartStyle style, PdfCanvasFont font)
    {
        _canvas = canvas;
        _data = data;
        _style = style;
        _font = font;
        _size = style.FontSize;
        _ascent = font.Ascent * _size / 1000;
        _descent = Math.Min(0, font.Descent * _size / 1000);
        _line = _size * 1.2;
        _ellipsis = font.CanEncode("…") ? "…" : "...";
        _area = new PdfRectangle(box.Left + 2, box.Bottom + 2, box.Right - 2, box.Top - 2);
    }

    /// <summary>Draws <paramref name="data"/> into <paramref name="box"/> inside a saved graphics state.</summary>
    public static void Draw(PdfCanvas canvas, PdfRectangle box, ChartSnapshot data, ChartStyle style, PdfCanvasFont font)
    {
        canvas.SaveState();
        new ChartRenderer(canvas, box, data, style, font).Render();
        canvas.RestoreState();
    }

    private void Render()
    {
        // The canvas may come with a dash pattern of its own; everything but series lines is solid.
        _canvas.SetDashPattern([], 0);
        if (_style.ShowLegend)
        {
            DrawLegend();
        }

        if (_area.Width <= _size || _area.Height <= _line)
        {
            // No room left for the plot: the legend (or nothing) is all that fits.
            return;
        }

        switch (_data.Kind)
        {
            case ChartKind.Pie:
            case ChartKind.Donut:
                DrawPie();
                break;
            case ChartKind.Bar:
            case ChartKind.StackedBar:
                DrawHorizontalBars();
                break;
            case ChartKind.Scatter:
                DrawScatter();
                break;
            default:
                DrawVertical();
                break;
        }
    }

    // ---- Legend ----

    private void DrawLegend()
    {
        bool pie = _data.IsPie;
        bool lines = _data.Kind is ChartKind.Line or ChartKind.Scatter;
        int first = _data.Kind == ChartKind.Scatter ? 1 : 0;
        string[] labels = pie ? _data.Categories : [.. _data.Series.Skip(first).Select(static series => series.Name)];
        if (!pie && labels.Length < 2 && _data.Kind != ChartKind.Scatter)
        {
            // One series needs no key: the title says what it is.
            return;
        }

        double swatch = _data.Kind == ChartKind.Line ? 16 : _size;
        double maxText = Math.Max(_size, _area.Width - swatch - 3);
        var rows = new List<List<(string Text, int Index, double Width)>> { new() };
        double rowWidth = 0;
        for (int index = 0; index < labels.Length; index++)
        {
            string text = Fit(labels[index], maxText);
            double width = swatch + 3 + Measure(text);
            if (rows[^1].Count > 0 && rowWidth + 10 + width > _area.Width)
            {
                rows.Add([]);
                rowWidth = 0;
            }

            rowWidth += (rows[^1].Count > 0 ? 10 : 0) + width;
            rows[^1].Add((text, index + first, width));
        }

        double height = (rows.Count * _line) + Gap;
        if (height > _area.Height / 2)
        {
            // A legend that would take more than half the box is left out; the alternate text and data table still name every series.
            return;
        }

        double y = _area.Bottom + height - Gap - (_line / 2);
        foreach (List<(string Text, int Index, double Width)> row in rows)
        {
            double total = row.Sum(static entry => entry.Width) + (10 * (row.Count - 1));
            double x = _area.Left + ((_area.Width - total) / 2);
            foreach ((string text, int index, double width) in row)
            {
                if (lines)
                {
                    if (_data.Kind == ChartKind.Line)
                    {
                        StrokeSeriesLine(index, [(x, y), (x + swatch, y)]);
                    }

                    DrawMarker(index, x + (swatch / 2), y);
                }
                else
                {
                    var square = new PdfRectangle(x, y - (_size / 2), x + swatch, y + (_size / 2));
                    FillSeries(index, square, () => _canvas.Rectangle(square.Left, square.Bottom, square.Width, square.Height));
                }

                DrawText(text, x + swatch + 3, y, 0, VerticalAnchor.Middle);
                x += width + 10;
            }

            y -= _line;
        }

        _area = new PdfRectangle(_area.Left, _area.Bottom + height, _area.Right, _area.Top);
    }

    // ---- Columns, lines and areas ----

    private void DrawVertical()
    {
        ChartKind kind = _data.Kind;
        int count = _data.Categories.Length;
        (double low, double high) = ValueRange();
        double top = _area.Top - (_ascent / 2) - (_style.ShowValues ? _line : 0);
        double tickWidth = 0;
        AxisScale scale = default;
        double plotLeft = 0;
        double band = 0;
        LabelLayout labels = default;
        double bottom = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            plotLeft = _area.Left + tickWidth + (tickWidth > 0 ? Gap : 0);
            band = (_area.Right - plotLeft) / count;
            labels = LayOutCategoryLabels(band, _area.Height * 0.35);
            bottom = _area.Bottom + labels.Height + Gap;
            scale = AxisScale.Create(low, high, TickBudget(top - bottom));
            double needed = TickLabels(scale).Max(Measure);
            if (needed <= tickWidth)
            {
                break;
            }

            tickWidth = needed;
        }

        if (top - bottom < _line || band <= 0)
        {
            return;
        }

        DrawValueGrid(scale, vertical: true, plotLeft, _area.Right, bottom, top);
        double Y(double value) => scale.Map(value, bottom, top);
        double X(int index) => plotLeft + (band * (index + 0.5));
        double zero = Y(Math.Clamp(0, scale.Minimum, scale.Maximum));

        if (kind is ChartKind.Column or ChartKind.StackedColumn)
        {
            bool stacked = kind == ChartKind.StackedColumn;
            int seriesCount = _data.Series.Length;
            double group = band * (stacked ? 0.6 : 0.75);
            double width = stacked ? group : group / seriesCount;
            double inset = Math.Min(0.75, width * 0.08);
            double[] positive = new double[count];
            double[] negative = new double[count];
            for (int s = 0; s < seriesCount; s++)
            {
                for (int c = 0; c < count; c++)
                {
                    double value = _data.Series[s].Values[c];
                    double left = plotLeft + (band * c) + ((band - group) / 2) + (stacked ? 0 : width * s) + inset;
                    (double from, double to) = Segment(stacked, value, ref positive[c], ref negative[c]);
                    if (from != to)
                    {
                        var bar = new PdfRectangle(left, Math.Min(Y(from), Y(to)), left + width - (2 * inset), Math.Max(Y(from), Y(to)));
                        FillSeries(s, bar, () => _canvas.Rectangle(bar.Left, bar.Bottom, bar.Width, bar.Height));
                    }

                    if (_style.ShowValues && !stacked)
                    {
                        string text = _style.Format(value);
                        if (seriesCount == 1 || Measure(text) <= width + 2)
                        {
                            double end = Y(value);
                            DrawValueLabel(text, left + (width / 2) - inset, value < 0 ? end - 2 : end + 2, 0.5, value < 0 ? VerticalAnchor.Top : VerticalAnchor.Bottom);
                        }
                    }
                }
            }

            if (_style.ShowValues && stacked)
            {
                for (int c = 0; c < count; c++)
                {
                    double total = _data.Series.Sum(series => series.Values[c]);
                    bool below = positive[c] == 0 && negative[c] < 0;
                    double end = below ? Y(negative[c]) : Y(positive[c]);
                    DrawValueLabel(_style.Format(total), X(c), below ? end - 2 : end + 2, 0.5, below ? VerticalAnchor.Top : VerticalAnchor.Bottom);
                }
            }
        }
        else if (kind == ChartKind.Area)
        {
            double[] positive = new double[count];
            double[] negative = new double[count];
            double leftEdge = count == 1 ? plotLeft + (band * 0.2) : X(0);
            double rightEdge = count == 1 ? _area.Right - (band * 0.2) : X(count - 1);
            for (int s = 0; s < _data.Series.Length; s++)
            {
                var upper = new (double X, double Y)[count];
                var lower = new (double X, double Y)[count];
                for (int c = 0; c < count; c++)
                {
                    (double from, double to) = Segment(stacked: true, _data.Series[s].Values[c], ref positive[c], ref negative[c]);
                    double x = count == 1 ? leftEdge : X(c);
                    upper[c] = (x, Y(Math.Max(from, to)));
                    lower[c] = (x, Y(Math.Min(from, to)));
                }

                if (count == 1)
                {
                    upper = [(leftEdge, upper[0].Y), (rightEdge, upper[0].Y)];
                    lower = [(leftEdge, lower[0].Y), (rightEdge, lower[0].Y)];
                }

                var bounds = new PdfRectangle(leftEdge, lower.Min(static p => p.Y), rightEdge, upper.Max(static p => p.Y));
                if (bounds.Height > 0)
                {
                    FillSeries(s, bounds, () =>
                    {
                        _canvas.MoveTo(upper[0].X, upper[0].Y);
                        for (int i = 1; i < upper.Length; i++)
                        {
                            _canvas.LineTo(upper[i].X, upper[i].Y);
                        }

                        for (int i = lower.Length - 1; i >= 0; i--)
                        {
                            _canvas.LineTo(lower[i].X, lower[i].Y);
                        }

                        _canvas.ClosePath();
                    });
                }
            }

            if (_style.ShowValues)
            {
                for (int c = 0; c < count; c++)
                {
                    double total = _data.Series.Sum(series => series.Values[c]);
                    DrawValueLabel(_style.Format(total), X(c), Y(Math.Max(positive[c], 0)) + 2, 0.5, VerticalAnchor.Bottom);
                }
            }
        }
        else
        {
            for (int s = 0; s < _data.Series.Length; s++)
            {
                var points = new (double X, double Y)[count];
                for (int c = 0; c < count; c++)
                {
                    points[c] = (X(c), Y(_data.Series[s].Values[c]));
                }

                if (count > 1)
                {
                    StrokeSeriesLine(s, points);
                }

                foreach ((double x, double y) in points)
                {
                    DrawMarker(s, x, y);
                }

                if (_style.ShowValues)
                {
                    for (int c = 0; c < count; c++)
                    {
                        double value = _data.Series[s].Values[c];
                        bool below = value < 0;
                        DrawValueLabel(_style.Format(value), points[c].X, below ? points[c].Y - MarkerRadius - 2 : points[c].Y + MarkerRadius + 2, 0.5, below ? VerticalAnchor.Top : VerticalAnchor.Bottom);
                    }
                }
            }
        }

        DrawBaseline(plotLeft, _area.Right, zero, horizontal: true);
        DrawCategoryLabels(labels, plotLeft, band, bottom - Gap);
    }

    // ---- Horizontal bars ----

    private void DrawHorizontalBars()
    {
        bool stacked = _data.Kind == ChartKind.StackedBar;
        int count = _data.Categories.Length;
        int seriesCount = _data.Series.Length;
        (double low, double high) = ValueRange();
        double labelWidth = Math.Min(_data.Categories.Max(Measure), _area.Width * 0.35);
        double plotLeft = _area.Left + labelWidth + Gap;
        double bottom = _area.Bottom + _line + 2;
        double top = _area.Top;
        double valueRoom = _style.ShowValues ? ValueLabels().Max(Measure) + 3 : 0;
        double right = _area.Right - valueRoom;
        AxisScale scale = HorizontalScale(low, high, plotLeft, ref right, valueRoom);
        if (right - plotLeft < _size || top - bottom < _line)
        {
            return;
        }

        double band = (top - bottom) / count;
        DrawValueGrid(scale, vertical: false, bottom, top, plotLeft, right);
        double X(double value) => scale.Map(value, plotLeft, right);
        double group = band * (stacked ? 0.6 : 0.75);
        double thickness = stacked ? group : group / seriesCount;
        double inset = Math.Min(0.75, thickness * 0.08);
        double[] positive = new double[count];
        double[] negative = new double[count];
        for (int s = 0; s < seriesCount; s++)
        {
            for (int c = 0; c < count; c++)
            {
                double value = _data.Series[s].Values[c];
                double upper = top - (band * c) - ((band - group) / 2) - (stacked ? 0 : thickness * s) - inset;
                (double from, double to) = Segment(stacked, value, ref positive[c], ref negative[c]);
                if (from != to)
                {
                    var bar = new PdfRectangle(Math.Min(X(from), X(to)), upper - thickness + (2 * inset), Math.Max(X(from), X(to)), upper);
                    FillSeries(s, bar, () => _canvas.Rectangle(bar.Left, bar.Bottom, bar.Width, bar.Height));
                }

                if (_style.ShowValues && !stacked && (seriesCount == 1 || thickness >= _size * 0.8))
                {
                    double end = X(value);
                    double middle = upper - (thickness / 2) + inset;
                    DrawValueLabel(_style.Format(value), value < 0 ? end - 2 : end + 2, middle, value < 0 ? 1 : 0, VerticalAnchor.Middle);
                }
            }
        }

        if (_style.ShowValues && stacked)
        {
            for (int c = 0; c < count; c++)
            {
                double total = _data.Series.Sum(series => series.Values[c]);
                bool left = positive[c] == 0 && negative[c] < 0;
                double end = left ? X(negative[c]) : X(positive[c]);
                DrawValueLabel(_style.Format(total), left ? end - 2 : end + 2, top - (band * (c + 0.5)), left ? 1 : 0, VerticalAnchor.Middle);
            }
        }

        DrawBaseline(bottom, top, X(Math.Clamp(0, scale.Minimum, scale.Maximum)), horizontal: false);

        // Category labels right-aligned beside their bars, every few when the bands are thinner than a line.
        int every = Math.Max(1, (int)Math.Ceiling(_line / band));
        for (int c = 0; c < count; c += every)
        {
            DrawText(Fit(_data.Categories[c], labelWidth), plotLeft - Gap, top - (band * (c + 0.5)), 1, VerticalAnchor.Middle);
        }
    }

    // ---- Scatter ----

    private void DrawScatter()
    {
        IReadOnlyList<double> xs = _data.Series[0].Values;
        double[] ys = [.. _data.Series.Skip(1).SelectMany(static series => series.Values)];
        double top = _area.Top - (_ascent / 2);
        double drop = 2 + (_ascent / 2);
        double bottom = _area.Bottom + _line + drop;
        double tickWidth = 0;
        AxisScale yScale = default;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            yScale = AxisScale.Create(ys.Min(), ys.Max(), TickBudget(top - bottom));
            double needed = TickLabels(yScale).Max(Measure);
            if (needed <= tickWidth)
            {
                break;
            }

            tickWidth = needed;
        }

        double plotLeft = _area.Left + tickWidth + Gap;
        double reserved = _style.ShowValues ? _data.Categories.Max(Measure) + MarkerRadius + 2 : 0;
        double right = _area.Right - reserved;
        AxisScale xScale = HorizontalScale(xs.Min(), xs.Max(), plotLeft, ref right, reserved);
        if (right - plotLeft < _size || top - bottom < _line)
        {
            return;
        }

        DrawValueGrid(yScale, vertical: true, plotLeft, right, bottom, top);
        DrawValueGrid(xScale, vertical: false, bottom, top, plotLeft, right, drop);
        DrawBaseline(plotLeft, right, bottom, horizontal: true);
        DrawBaseline(bottom, top, plotLeft, horizontal: false);
        for (int s = 1; s < _data.Series.Length; s++)
        {
            for (int c = 0; c < xs.Count; c++)
            {
                double x = xScale.Map(xs[c], plotLeft, right);
                double y = yScale.Map(_data.Series[s].Values[c], bottom, top);
                DrawMarker(s, x, y);
                if (_style.ShowValues)
                {
                    DrawValueLabel(_data.Categories[c], x + MarkerRadius + 2, y, 0, VerticalAnchor.Middle);
                }
            }
        }
    }

    // ---- Pie and donut ----

    private void DrawPie()
    {
        IReadOnlyList<double> values = _data.Series[0].Values;
        double total = values.Sum();
        string[] labels = new string[values.Count];
        for (int c = 0; c < labels.Length; c++)
        {
            string share = ChartSnapshot.Percent(values[c], total);
            labels[c] = _style.ShowValues ? $"{_style.Format(values[c])} ({share})" : share;
        }

        double room = labels.Max(Measure) + Gap + 2;
        double radius = Math.Min((_area.Width / 2) - room, (_area.Height / 2) - _line);
        if (radius < _size)
        {
            return;
        }

        double cx = _area.Left + (_area.Width / 2);
        double cy = _area.Bottom + (_area.Height / 2);
        double hole = _data.Kind == ChartKind.Donut ? radius * 0.55 : 0;
        var square = new PdfRectangle(cx - radius, cy - radius, cx + radius, cy + radius);

        // Slices run clockwise from twelve o'clock, each outlined in white so neighbors stay apart.
        double start = Math.PI / 2;
        for (int c = 0; c < values.Count; c++)
        {
            if (values[c] == 0)
            {
                continue;
            }

            double sweep = values[c] / total * 2 * Math.PI;
            double end = start - sweep;
            double from = start;
            void Slice()
            {
                if (sweep >= (2 * Math.PI) - 1e-9)
                {
                    Circle(cx, cy, radius);
                    if (hole > 0)
                    {
                        Circle(cx, cy, hole);
                    }

                    return;
                }

                if (hole > 0)
                {
                    _canvas.MoveTo(cx + (hole * Math.Cos(from)), cy + (hole * Math.Sin(from)));
                    _canvas.LineTo(cx + (radius * Math.Cos(from)), cy + (radius * Math.Sin(from)));
                    Arc(cx, cy, radius, from, end);
                    _canvas.LineTo(cx + (hole * Math.Cos(end)), cy + (hole * Math.Sin(end)));
                    Arc(cx, cy, hole, end, from);
                }
                else
                {
                    _canvas.MoveTo(cx, cy);
                    _canvas.LineTo(cx + (radius * Math.Cos(from)), cy + (radius * Math.Sin(from)));
                    Arc(cx, cy, radius, from, end);
                }

                _canvas.ClosePath();
            }

            FillSeries(c, square, Slice, evenOdd: hole > 0);
            _canvas.SetStrokeColor(White);
            _canvas.SetLineWidth(1);
            Slice();
            _canvas.Stroke();

            double middle = start - (sweep / 2);
            if (values[c] / total >= 0.02)
            {
                double lx = cx + ((radius + Gap) * Math.Cos(middle));
                double ly = cy + ((radius + Gap) * Math.Sin(middle));
                bool right = Math.Cos(middle) >= 0;
                DrawValueLabel(labels[c], lx, ly, right ? 0 : 1, VerticalAnchor.Middle);
            }

            start = end;
        }
    }

    // ---- Shared pieces ----

    /// <summary>The smallest and largest values the value axis shows: stacked kinds by their sums, bars and areas with zero.</summary>
    private (double Low, double High) ValueRange()
    {
        ChartKind kind = _data.Kind;
        if (kind is ChartKind.StackedBar or ChartKind.StackedColumn or ChartKind.Area)
        {
            double low = 0;
            double high = 0;
            for (int c = 0; c < _data.Categories.Length; c++)
            {
                double positive = 0;
                double negative = 0;
                foreach (ChartSeries series in _data.Series)
                {
                    double value = series.Values[c];
                    if (value >= 0)
                    {
                        positive += value;
                    }
                    else
                    {
                        negative += value;
                    }
                }

                low = Math.Min(low, negative);
                high = Math.Max(high, positive);
            }

            return (low, high);
        }

        double min = _data.Series.Min(static series => series.Values.Min());
        double max = _data.Series.Max(static series => series.Values.Max());
        return kind == ChartKind.Line ? (min, max) : (Math.Min(0, min), Math.Max(0, max));
    }

    /// <summary>The ends of one bar or band: from zero, or from the stack's edge on the value's side when stacked.</summary>
    private static (double From, double To) Segment(bool stacked, double value, ref double positive, ref double negative)
    {
        if (!stacked)
        {
            return (0, value);
        }

        if (value >= 0)
        {
            double from = positive;
            positive += value;
            return (from, positive);
        }

        double top = negative;
        negative += value;
        return (top, negative);
    }

    /// <summary>
    /// A horizontal value axis from <paramref name="left"/> to <paramref name="right"/>: as many ticks as fit with their labels a few
    /// spaces apart, and the right end pulled in so the last label (or a value label) stays inside the box.
    /// </summary>
    private AxisScale HorizontalScale(double low, double high, double left, ref double right, double reserved)
    {
        AxisScale scale = AxisScale.Create(low, high, Math.Max(2, (int)((right - left) / (_size * 6)) + 1));
        for (int attempt = 0; attempt < 4; attempt++)
        {
            while (scale.TickCount > 2 && (right - left) / (scale.TickCount - 1) < TickLabels(scale).Max(Measure) + _size)
            {
                scale = AxisScale.Create(low, high, scale.TickCount - 1);
            }

            double next = _area.Right - Math.Max(Measure(TickLabels(scale)[^1]) / 2, reserved);
            if (Math.Abs(next - right) < 0.01)
            {
                break;
            }

            right = next;
        }

        return scale;
    }

    /// <summary>The number of ticks a value axis of <paramref name="length"/> points can carry: one about every two and a half lines.</summary>
    private int TickBudget(double length) => Math.Clamp((int)(length / (_line * 2.5)) + 1, 2, 11);

    private string[] TickLabels(AxisScale scale)
    {
        string format = _style.NumberFormat ?? (scale.Decimals == 0 ? "#,##0" : "#,##0." + new string('0', scale.Decimals));
        string[] labels = new string[scale.TickCount];
        for (int index = 0; index < labels.Length; index++)
        {
            labels[index] = scale.Tick(index).ToString(format, _style.FormatProvider);
        }

        return labels;
    }

    private IEnumerable<string> ValueLabels() => _data.Kind is ChartKind.StackedBar or ChartKind.StackedColumn or ChartKind.Area
        ? Enumerable.Range(0, _data.Categories.Length).Select(c => _style.Format(_data.Series.Sum(series => series.Values[c])))
        : _data.Series.SelectMany(static series => series.Values).Select(_style.Format);

    /// <summary>Grid lines and tick labels of a value axis: horizontal lines labelled on the left, or vertical lines labelled below.</summary>
    private void DrawValueGrid(AxisScale scale, bool vertical, double from, double to, double low, double high, double drop = 2)
    {
        string[] labels = TickLabels(scale);
        _canvas.SetStrokeColor(GridColor);
        _canvas.SetLineWidth(0.5);
        for (int index = 0; index < labels.Length; index++)
        {
            double at = scale.Map(scale.Tick(index), low, high);
            if (vertical)
            {
                _canvas.MoveTo(from, at);
                _canvas.LineTo(to, at);
            }
            else
            {
                _canvas.MoveTo(at, from);
                _canvas.LineTo(at, to);
            }
        }

        _canvas.Stroke();
        for (int index = 0; index < labels.Length; index++)
        {
            double at = scale.Map(scale.Tick(index), low, high);
            if (vertical)
            {
                DrawText(labels[index], from - Gap, at, 1, VerticalAnchor.Middle);
            }
            else
            {
                DrawText(labels[index], at, from - drop, 0.5, VerticalAnchor.Top);
            }
        }
    }

    private void DrawBaseline(double from, double to, double at, bool horizontal)
    {
        _canvas.SetStrokeColor(AxisColor);
        _canvas.SetLineWidth(0.75);
        if (horizontal)
        {
            _canvas.MoveTo(from, at);
            _canvas.LineTo(to, at);
        }
        else
        {
            _canvas.MoveTo(at, from);
            _canvas.LineTo(at, to);
        }

        _canvas.Stroke();
    }

    /// <summary>How category labels sit under columns: level, or turned 45 degrees when one is wider than its band; every <c>Every</c>th is drawn.</summary>
    private readonly record struct LabelLayout(bool Turned, double Height, double MaxWidth, int Every);

    private LabelLayout LayOutCategoryLabels(double band, double maxHeight)
    {
        double widest = _data.Categories.Max(Measure);
        if (widest <= band - 2)
        {
            return new LabelLayout(false, _line, band, 1);
        }

        // Turned labels: a label's extent below the axis is (width + line height) / sqrt 2, capped so the plot keeps most of the box.
        double height = Math.Min((widest + _line) / Sqrt2, Math.Max(_line, maxHeight));
        double maxWidth = Math.Max(_size, (height * Sqrt2) - _line);
        int every = Math.Max(1, (int)Math.Ceiling(_line * Sqrt2 / band));
        return new LabelLayout(true, height, maxWidth, every);
    }

    private void DrawCategoryLabels(LabelLayout layout, double left, double band, double top)
    {
        for (int c = 0; c < _data.Categories.Length; c += layout.Every)
        {
            double x = left + (band * (c + 0.5));
            if (layout.Turned)
            {
                // A turned label runs down to the left from its column: no longer than reaches the box's left edge.
                double room = Math.Max(_size, ((x - _area.Left) * Sqrt2) - (_line / 2));
                DrawText(Fit(_data.Categories[c], Math.Min(layout.MaxWidth, room)), x, top, 1, VerticalAnchor.Middle, 45);
            }
            else
            {
                DrawText(Fit(_data.Categories[c], layout.MaxWidth), x, top, 0.5, VerticalAnchor.Top);
            }
        }
    }

    /// <summary>Fills a series' shape in its color, then hatches it in white with the series' pattern, so series differ by more than color.</summary>
    private void FillSeries(int index, PdfRectangle bounds, Action path, bool evenOdd = false)
    {
        FillRule rule = evenOdd ? FillRule.EvenOdd : FillRule.NonZero;
        SetFill(_style.Palette[index % _style.Palette.Count]);
        path();
        _canvas.Fill(rule);
        int pattern = index % HatchCount;
        if (pattern == 0 || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        _canvas.SaveState();
        path();
        _canvas.Clip(rule);
        _canvas.EndPath();
        _canvas.SetStrokeColor(White);
        _canvas.SetLineWidth(0.6);
        const double spacing = 3.5;
        double span = bounds.Width + bounds.Height;
        switch (pattern)
        {
            case 1:
                Hatch(bounds, spacing * Sqrt2, span, rising: true);
                break;
            case 2:
                for (double y = bounds.Bottom + (spacing / 2); y < bounds.Top; y += spacing)
                {
                    _canvas.MoveTo(bounds.Left, y);
                    _canvas.LineTo(bounds.Right, y);
                }

                break;
            case 3:
                Hatch(bounds, spacing * Sqrt2, span, rising: false);
                break;
            case 4:
                for (double x = bounds.Left + (spacing / 2); x < bounds.Right; x += spacing)
                {
                    _canvas.MoveTo(x, bounds.Bottom);
                    _canvas.LineTo(x, bounds.Top);
                }

                break;
            default:
                Hatch(bounds, spacing * Sqrt2 * 1.5, span, rising: true);
                Hatch(bounds, spacing * Sqrt2 * 1.5, span, rising: false);
                break;
        }

        _canvas.Stroke();
        _canvas.RestoreState();
    }

    /// <summary>Diagonal lines across <paramref name="bounds"/>, <paramref name="step"/> apart along the edges.</summary>
    private void Hatch(PdfRectangle bounds, double step, double span, bool rising)
    {
        for (double offset = step / 2; offset < span; offset += step)
        {
            if (rising)
            {
                _canvas.MoveTo(bounds.Left + offset - bounds.Height, bounds.Bottom);
                _canvas.LineTo(bounds.Left + offset, bounds.Top);
            }
            else
            {
                _canvas.MoveTo(bounds.Left + offset - bounds.Height, bounds.Top);
                _canvas.LineTo(bounds.Left + offset, bounds.Bottom);
            }
        }
    }

    private void StrokeSeriesLine(int index, (double X, double Y)[] points)
    {
        _canvas.SetStrokeColor(_style.Palette[index % _style.Palette.Count]);
        _canvas.SetLineWidth(1.5);
        _canvas.SetLineJoin(LineJoin.Round);
        _canvas.SetDashPattern(Dashes[index % ShapeCount], 0);
        _canvas.MoveTo(points[0].X, points[0].Y);
        for (int i = 1; i < points.Length; i++)
        {
            _canvas.LineTo(points[i].X, points[i].Y);
        }

        _canvas.Stroke();
        _canvas.SetDashPattern([], 0);
    }

    /// <summary>Sets the fill color unless it is already set: nothing changes it inside a saved state the renderer later restores.</summary>
    private void SetFill(PdfColor color)
    {
        if (_fill != color)
        {
            _canvas.SetFillColor(color);
            _fill = color;
        }
    }

    private double MarkerRadius => Math.Max(2.5, _size * 0.35);

    /// <summary>A filled marker outlined in white: circle, square, triangle, diamond, inverted triangle or cross, by series.</summary>
    private void DrawMarker(int index, double x, double y)
    {
        double r = MarkerRadius;
        SetFill(_style.Palette[index % _style.Palette.Count]);
        _canvas.SetStrokeColor(White);
        _canvas.SetLineWidth(0.5);
        switch (index % ShapeCount)
        {
            case 0:
                Circle(x, y, r);
                break;
            case 1:
                _canvas.Rectangle(x - (r * 0.85), y - (r * 0.85), r * 1.7, r * 1.7);
                break;
            case 2:
                Polygon(x, y, [(0, 1.15), (1.05, -0.7), (-1.05, -0.7)], r);
                break;
            case 3:
                Polygon(x, y, [(0, 1.2), (1.2, 0), (0, -1.2), (-1.2, 0)], r);
                break;
            case 4:
                Polygon(x, y, [(0, -1.15), (1.05, 0.7), (-1.05, 0.7)], r);
                break;
            default:
                const double t = 0.38;
                Polygon(x, y, [(-t, 1), (t, 1), (t, t), (1, t), (1, -t), (t, -t), (t, -1), (-t, -1), (-t, -t), (-1, -t), (-1, t), (-t, t)], r * 1.1);
                break;
        }

        _canvas.FillAndStroke();
    }

    private void Polygon(double x, double y, ReadOnlySpan<(double X, double Y)> points, double scale)
    {
        _canvas.MoveTo(x + (points[0].X * scale), y + (points[0].Y * scale));
        for (int i = 1; i < points.Length; i++)
        {
            _canvas.LineTo(x + (points[i].X * scale), y + (points[i].Y * scale));
        }

        _canvas.ClosePath();
    }

    private void Circle(double x, double y, double r)
    {
        _canvas.MoveTo(x + r, y);
        Arc(x, y, r, 0, Math.PI / 2);
        Arc(x, y, r, Math.PI / 2, Math.PI);
        Arc(x, y, r, Math.PI, 1.5 * Math.PI);
        Arc(x, y, r, 1.5 * Math.PI, 2 * Math.PI);
        _canvas.ClosePath();
    }

    /// <summary>Appends an arc from angle <paramref name="from"/> to <paramref name="to"/> (radians, either direction) as Bézier curves of at most a quarter turn each.</summary>
    private void Arc(double cx, double cy, double r, double from, double to)
    {
        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) / (Math.PI / 2) - 1e-9));
        double delta = (to - from) / segments;
        double k = 4.0 / 3.0 * Math.Tan(delta / 4);
        for (int i = 0; i < segments; i++)
        {
            double a = from + (delta * i);
            double b = a + delta;
            (double sa, double ca) = Math.SinCos(a);
            (double sb, double cb) = Math.SinCos(b);
            _canvas.CurveTo(
                cx + (r * (ca - (k * sa))),
                cy + (r * (sa + (k * ca))),
                cx + (r * (cb + (k * sb))),
                cy + (r * (sb - (k * cb))),
                cx + (r * cb),
                cy + (r * sb));
        }
    }

    // ---- Text ----

    private enum VerticalAnchor
    {
        Top,
        Middle,
        Bottom,
    }

    private double Measure(string text) => _font.MeasureWidth(text, _size);

    /// <summary>The text, shortened with an ellipsis when wider than <paramref name="width"/>.</summary>
    private string Fit(string text, double width)
    {
        if (Measure(text) <= width)
        {
            return text;
        }

        int length = text.Length;
        while (length > 1 && Measure(string.Concat(text.AsSpan(0, length).TrimEnd(), _ellipsis)) > width)
        {
            length--;
        }

        return string.Concat(text.AsSpan(0, length).TrimEnd(), _ellipsis);
    }

    /// <summary>
    /// Writes a value label as <see cref="DrawText"/> does, unless it would overlap one written before: the alternate text and the data
    /// table still carry every value.
    /// </summary>
    private void DrawValueLabel(string text, double x, double y, double horizontal, VerticalAnchor vertical)
    {
        double width = Measure(text);
        double baseline = y - Across(vertical);
        var box = new PdfRectangle(x - (horizontal * width) - 0.5, baseline + _descent, x + ((1 - horizontal) * width) + 0.5, baseline + _ascent);
        foreach (PdfRectangle placed in _labels)
        {
            if (box.Left < placed.Right && placed.Left < box.Right && box.Bottom < placed.Top && placed.Bottom < box.Top)
            {
                return;
            }
        }

        _labels.Add(box);
        DrawText(text, x, y, horizontal, vertical);
    }

    private double Across(VerticalAnchor vertical) => vertical switch
    {
        VerticalAnchor.Top => _ascent,
        VerticalAnchor.Bottom => _descent,
        _ => (_ascent + _descent) / 2,
    };

    /// <summary>
    /// Writes <paramref name="text"/> with the point <paramref name="horizontal"/> of the way along its baseline (0 start, 1 end) and its
    /// vertical anchor at (<paramref name="x"/>, <paramref name="y"/>), turned <paramref name="degrees"/> counterclockwise.
    /// </summary>
    private void DrawText(string text, double x, double y, double horizontal, VerticalAnchor vertical, double degrees = 0)
    {
        if (text.Length == 0)
        {
            return;
        }

        double width = Measure(text);
        double along = horizontal * width;
        double across = Across(vertical);

        (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
        SetFill(TextColor);
        _canvas.BeginText();
        _canvas.SetFont(_font, _size);
        _canvas.SetTextMatrix(new Matrix(cos, sin, -sin, cos, x - ((along * cos) - (across * sin)), y - ((along * sin) + (across * cos))));
        _canvas.ShowText(text);
        _canvas.EndText();
    }
}
