namespace Broadside.Layout.Flow;

/// <summary>
/// The numbers a chart shows: a list of categories (the bars of a column chart, the points of a line, the slices of a pie) and one or more
/// named series holding one value per category. A scatter chart reads the first series as the x values and plots each later series against
/// them, with the categories naming the points.
/// </summary>
/// <remarks>
/// <para>
/// Not a specification concept: the data a <c>Figure</c> (ISO 32000-2 §14.8.4.8.5) is drawn from, also written into its alternate
/// description (§14.9.3) and, on request, into a <c>Table</c> (§14.8.4.8.3).
/// </para>
/// <para>
/// Series are added before the chart is built; a chart copies the data it is given, so adding a series afterwards does not change it.
/// </para>
/// </remarks>
public sealed class ChartData
{
    private readonly string[] _categories;
    private readonly List<ChartSeries> _series = [];

    /// <summary>Creates chart data over <paramref name="categories"/>, with no series yet.</summary>
    /// <param name="categories">The categories, in order: the labels of the category axis, the slices of a pie, the names of scatter points.</param>
    /// <exception cref="ArgumentNullException"><paramref name="categories"/> or one of them is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="categories"/> is empty.</exception>
    public ChartData(IReadOnlyList<string> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        if (categories.Count == 0)
        {
            throw new ArgumentException("A chart needs at least one category.", nameof(categories));
        }

        _categories = new string[categories.Count];
        for (int index = 0; index < _categories.Length; index++)
        {
            _categories[index] = categories[index] ?? throw new ArgumentNullException(nameof(categories), $"Category {index} is null.");
        }
    }

    /// <summary>Gets the categories, in order.</summary>
    public IReadOnlyList<string> Categories => _categories;

    /// <summary>Gets the series, in the order they were added: the order of the legend, of grouped bars and of stacked segments from the axis out.</summary>
    public IReadOnlyList<ChartSeries> Series => _series;

    /// <summary>
    /// Gets the heading of the category column in the data table a chart can add below itself; <c>Category</c> by default.
    /// </summary>
    /// <exception cref="ArgumentException">The value is null, empty or white space.</exception>
    public string CategoryTitle
    {
        get;
        init
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    } = "Category";

    /// <summary>Adds a series with one value per category.</summary>
    /// <param name="name">The name of the series, shown in the legend, the alternate text and the data table.</param>
    /// <param name="values">The values, one per category, in category order; copied.</param>
    /// <returns>This data, to chain further series.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="name"/> is null, empty or white space; the number of values differs from the number of categories; or a value is
    /// NaN or infinite.
    /// </exception>
    public ChartData AddSeries(string name, IReadOnlyList<double> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count != _categories.Length)
        {
            throw new ArgumentException($"The series {name} has {values.Count} values for {_categories.Length} categories; a series needs one value per category.", nameof(values));
        }

        double[] copy = new double[values.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            double value = values[index];
            if (!double.IsFinite(value))
            {
                throw new ArgumentException($"The value of the series {name} for {_categories[index]} is {value}; chart values shall be finite.", nameof(values));
            }

            copy[index] = value;
        }

        _series.Add(new ChartSeries(name, copy));
        return this;
    }
}

/// <summary>A named series of a chart: one value per category of its <see cref="ChartData"/>.</summary>
/// <param name="Name">The name of the series.</param>
/// <param name="Values">The values, in category order.</param>
/// <remarks>Not a specification concept: values a chart draws and lists in its alternate description (ISO 32000-2 §14.9.3); see <see cref="ChartData"/>.</remarks>
public sealed record ChartSeries(string Name, IReadOnlyList<double> Values);
