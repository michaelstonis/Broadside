using System.Globalization;
using System.Text;

namespace Broadside.Layout.Flow;

/// <summary>The data of one chart, copied and checked against its kind when the chart is added, so later changes to the data do not reach it.</summary>
internal sealed class ChartSnapshot
{
    /// <summary>The longest alternate text before the remaining values are summarized.</summary>
    internal const int MaxDescriptionLength = 600;

    private ChartSnapshot(ChartKind kind, string[] categories, ChartSeries[] series, string categoryTitle)
    {
        Kind = kind;
        Categories = categories;
        Series = series;
        CategoryTitle = categoryTitle;
    }

    public ChartKind Kind { get; }

    public string[] Categories { get; }

    public ChartSeries[] Series { get; }

    public string CategoryTitle { get; }

    /// <summary>True for the kinds drawn with a pie.</summary>
    public bool IsPie => Kind is ChartKind.Pie or ChartKind.Donut;

    /// <summary>Copies <paramref name="data"/> and checks it can be drawn as <paramref name="kind"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a defined value.</exception>
    /// <exception cref="ArgumentException">The data cannot be drawn as that kind.</exception>
    public static ChartSnapshot Create(ChartKind kind, ChartData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown chart kind.");
        }

        ChartSeries[] series = [.. data.Series];
        if (series.Length == 0)
        {
            throw new ArgumentException("The chart data has no series; add one with AddSeries.", nameof(data));
        }

        if (kind is ChartKind.Pie or ChartKind.Donut)
        {
            if (series.Length != 1)
            {
                throw new ArgumentException($"A {Name(kind)} shows one series; the data has {series.Length}.", nameof(data));
            }

            double total = 0;
            for (int index = 0; index < series[0].Values.Count; index++)
            {
                double value = series[0].Values[index];
                if (value < 0)
                {
                    throw new ArgumentException($"A {Name(kind)} cannot show the negative value {value.ToString(CultureInfo.InvariantCulture)} of {data.Categories[index]}.", nameof(data));
                }

                total += value;
            }

            if (!(total > 0))
            {
                throw new ArgumentException($"A {Name(kind)} needs at least one value above zero; every value of {series[0].Name} is zero.", nameof(data));
            }

            if (double.IsInfinity(total))
            {
                throw new ArgumentException($"The values of {series[0].Name} add up to more than a double holds.", nameof(data));
            }
        }

        if (kind == ChartKind.Scatter && series.Length < 2)
        {
            throw new ArgumentException("A scatter chart needs two series at least: the x values first, then the y values plotted against them.", nameof(data));
        }

        return new ChartSnapshot(kind, [.. data.Categories], series, data.CategoryTitle);
    }

    /// <summary>The name of a kind in running text, such as <c>stacked column chart</c>.</summary>
    public static string Name(ChartKind kind) => kind switch
    {
        ChartKind.Bar => "bar chart",
        ChartKind.StackedBar => "stacked bar chart",
        ChartKind.Column => "column chart",
        ChartKind.StackedColumn => "stacked column chart",
        ChartKind.Line => "line chart",
        ChartKind.Area => "area chart",
        ChartKind.Pie => "pie chart",
        ChartKind.Donut => "donut chart",
        _ => "scatter chart",
    };

    /// <summary>
    /// The alternate text of the chart: its kind and title, then its values, such as
    /// <c>Column chart, Revenue by quarter: Q1 120, Q2 135.</c>; values past <see cref="MaxDescriptionLength"/> characters are counted
    /// instead of listed.
    /// </summary>
    public string Describe(string title, ChartStyle style)
    {
        string name = Name(Kind);
        var text = new StringBuilder();
        text.Append(char.ToUpperInvariant(name[0])).Append(name, 1, name.Length - 1).Append(", ").Append(title.Trim());
        var entries = new List<string>();
        if (IsPie)
        {
            IReadOnlyList<double> values = Series[0].Values;
            double total = values.Sum();
            for (int index = 0; index < Categories.Length; index++)
            {
                entries.Add($"{Categories[index]} {style.Format(values[index])} ({Percent(values[index], total)})");
            }

            text.Append(": ");
        }
        else if (Kind == ChartKind.Scatter)
        {
            ChartSeries x = Series[0];
            text.Append(", ").AppendJoin(", ", Series.Skip(1).Select(static series => series.Name)).Append(" against ").Append(x.Name).Append(": ");
            for (int s = 1; s < Series.Length; s++)
            {
                for (int index = 0; index < Categories.Length; index++)
                {
                    string prefix = Series.Length > 2 && index == 0 ? $"{Series[s].Name}: " : string.Empty;
                    entries.Add($"{prefix}{Categories[index]} ({style.Format(x.Values[index])}, {style.Format(Series[s].Values[index])})");
                }
            }
        }
        else
        {
            text.Append(": ");
            for (int s = 0; s < Series.Length; s++)
            {
                for (int index = 0; index < Categories.Length; index++)
                {
                    string prefix = Series.Length > 1 && index == 0 ? $"{Series[s].Name}: " : string.Empty;
                    entries.Add($"{prefix}{Categories[index]} {style.Format(Series[s].Values[index])}");
                }
            }
        }

        int perSeries = IsPie || Kind == ChartKind.Scatter && Series.Length == 2 ? entries.Count : Categories.Length;
        int written = 0;
        for (; written < entries.Count; written++)
        {
            if (written > 0 && text.Length + entries[written].Length + 2 > MaxDescriptionLength)
            {
                break;
            }

            if (written > 0)
            {
                // A new series begins with its name after a semicolon; values within a series are separated by commas.
                text.Append(written % perSeries == 0 && !IsPie ? "; " : ", ");
            }

            text.Append(entries[written]);
        }

        if (written < entries.Count)
        {
            int left = entries.Count - written;
            text.Append(CultureInfo.InvariantCulture, $", and {left} more {(left == 1 ? "value" : "values")}");
        }

        return text.Append('.').ToString();
    }

    /// <summary>A share of a total as a whole percentage, or with one decimal below 10 percent.</summary>
    public static string Percent(double value, double total)
    {
        double percent = value / total * 100;
        return percent is > 0 and < 10 && Math.Round(percent) != percent
            ? percent.ToString("0.#", CultureInfo.InvariantCulture) + "%"
            : percent.ToString("0", CultureInfo.InvariantCulture) + "%";
    }
}
