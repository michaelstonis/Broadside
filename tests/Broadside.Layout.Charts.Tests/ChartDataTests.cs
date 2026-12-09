using Broadside.Graphics;
using Broadside.Layout.Flow;

namespace Broadside.Layout.Charts.Tests;

/// <summary>Chart data and styles (issue #689): what is refused, what is copied, and the alternate text generated from the data.</summary>
public sealed class ChartDataTests
{
    private static readonly string[] Quarters = ["Q1", "Q2", "Q3", "Q4"];

    [Fact]
    public void Data_without_categories_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new ChartData([]));
        Assert.Throws<ArgumentNullException>(() => new ChartData(null!));
        Assert.Throws<ArgumentNullException>(() => new ChartData(["a", null!]));
    }

    [Fact]
    public void A_series_needs_one_finite_value_per_category()
    {
        var data = new ChartData(Quarters);

        Assert.Contains("one value per category", Assert.Throws<ArgumentException>(() => data.AddSeries("Revenue", [1, 2, 3])).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => data.AddSeries("Revenue", [1, 2, 3, double.NaN]));
        Assert.Throws<ArgumentException>(() => data.AddSeries("Revenue", [1, 2, double.PositiveInfinity, 4]));
        Assert.Throws<ArgumentException>(() => data.AddSeries(" ", [1, 2, 3, 4]));
        Assert.Empty(data.Series);
    }

    [Fact]
    public void A_series_copies_its_values()
    {
        double[] values = [1, 2, 3, 4];
        var data = new ChartData(Quarters).AddSeries("Revenue", values);
        values[0] = 99;

        Assert.Equal([1d, 2, 3, 4], data.Series[0].Values);
    }

    [Theory]
    [InlineData(ChartKind.Column)]
    [InlineData(ChartKind.Pie)]
    [InlineData(ChartKind.Scatter)]
    public void Data_without_series_is_refused_by_every_kind(ChartKind kind) =>
        Assert.Contains("no series", Assert.Throws<ArgumentException>(() => ChartSnapshot.Create(kind, new ChartData(Quarters))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData(ChartKind.Pie)]
    [InlineData(ChartKind.Donut)]
    public void A_pie_refuses_negative_values_all_zeros_and_a_second_series(ChartKind kind)
    {
        Assert.Contains("negative", Assert.Throws<ArgumentException>(() => ChartSnapshot.Create(kind, new ChartData(Quarters).AddSeries("Share", [1, -2, 3, 4]))).Message, StringComparison.Ordinal);
        Assert.Contains("zero", Assert.Throws<ArgumentException>(() => ChartSnapshot.Create(kind, new ChartData(Quarters).AddSeries("Share", [0, 0, 0, 0]))).Message, StringComparison.Ordinal);
        Assert.Contains("one series", Assert.Throws<ArgumentException>(() => ChartSnapshot.Create(kind, new ChartData(Quarters).AddSeries("A", [1, 2, 3, 4]).AddSeries("B", [1, 2, 3, 4]))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Negative_values_are_allowed_outside_pies()
    {
        var data = new ChartData(Quarters).AddSeries("Profit", [10, -5, 3, -8]);

        foreach (ChartKind kind in Enum.GetValues<ChartKind>().Where(static kind => kind is not ChartKind.Pie and not ChartKind.Donut and not ChartKind.Scatter))
        {
            Assert.Equal(kind, ChartSnapshot.Create(kind, data).Kind);
        }
    }

    [Fact]
    public void A_scatter_chart_needs_x_and_y_series()
    {
        var data = new ChartData(["a", "b"]).AddSeries("Weight", [1, 2]);

        Assert.Contains("two series", Assert.Throws<ArgumentException>(() => ChartSnapshot.Create(ChartKind.Scatter, data)).Message, StringComparison.Ordinal);
        Assert.Equal(2, ChartSnapshot.Create(ChartKind.Scatter, data.AddSeries("Height", [3, 4])).Series.Length);
    }

    [Fact]
    public void An_unknown_kind_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ChartSnapshot.Create((ChartKind)99, new ChartData(Quarters).AddSeries("A", [1, 2, 3, 4])));

    [Fact]
    public void A_chart_keeps_the_data_it_was_given()
    {
        var data = new ChartData(Quarters).AddSeries("Revenue", [120, 135, 150, 170]);
        ChartSnapshot snapshot = ChartSnapshot.Create(ChartKind.Column, data);
        data.AddSeries("Costs", [1, 2, 3, 4]);

        Assert.Single(snapshot.Series);
    }

    [Fact]
    public void One_series_is_described_by_kind_title_and_values()
    {
        var data = new ChartData(Quarters).AddSeries("Revenue", [120, 135, 150, 170.5]);

        Assert.Equal(
            "Column chart, Revenue by quarter: Q1 120, Q2 135, Q3 150, Q4 170.5.",
            ChartSnapshot.Create(ChartKind.Column, data).Describe("Revenue by quarter", new ChartStyle()));
    }

    [Fact]
    public void Several_series_are_described_one_after_another()
    {
        var data = new ChartData(["2025", "2026"]).AddSeries("North", [1200, 1350]).AddSeries("South", [-40, 980]);

        Assert.Equal(
            "Stacked bar chart, Sales by region: North: 2025 1,200, 2026 1,350; South: 2025 -40, 2026 980.",
            ChartSnapshot.Create(ChartKind.StackedBar, data).Describe("Sales by region", new ChartStyle()));
    }

    [Fact]
    public void A_pie_is_described_with_each_share()
    {
        var data = new ChartData(["Rent", "Staff", "Other"]).AddSeries("Costs", [500, 1450, 50]);

        Assert.Equal(
            "Donut chart, Costs: Rent 500 (25%), Staff 1,450 (73%), Other 50 (2.5%).",
            ChartSnapshot.Create(ChartKind.Donut, data).Describe("Costs", new ChartStyle()));
    }

    [Fact]
    public void A_scatter_chart_is_described_by_its_points()
    {
        var data = new ChartData(["Ann", "Bo"]).AddSeries("Height", [160, 182]).AddSeries("Weight", [55, 80]);

        Assert.Equal(
            "Scatter chart, Players, Weight against Height: Ann (160, 55), Bo (182, 80).",
            ChartSnapshot.Create(ChartKind.Scatter, data).Describe("Players", new ChartStyle()));
    }

    [Fact]
    public void The_number_format_and_culture_reach_the_description()
    {
        var data = new ChartData(["Jan"]).AddSeries("Revenue", [1234.5]);
        var german = new System.Globalization.NumberFormatInfo { NumberDecimalSeparator = ",", NumberGroupSeparator = "." };
        ChartStyle style = new ChartStyle().WithNumberFormat("N1", german);

        Assert.Equal("Line chart, Revenue: Jan 1.234,5.", ChartSnapshot.Create(ChartKind.Line, data).Describe("Revenue", style));
    }

    [Fact]
    public void A_long_description_counts_the_values_it_leaves_out()
    {
        string[] days = [.. Enumerable.Range(1, 365).Select(static day => $"Day {day}")];
        var data = new ChartData(days).AddSeries("Visits", [.. Enumerable.Range(1, 365).Select(static day => (double)(day * 13))]);

        string description = ChartSnapshot.Create(ChartKind.Line, data).Describe("Visits per day", new ChartStyle());

        Assert.StartsWith("Line chart, Visits per day: Day 1 13, Day 2 26, ", description, StringComparison.Ordinal);
        Assert.Matches(@", and \d+ more values\.$", description);
        Assert.InRange(description.Length, 500, ChartSnapshot.MaxDescriptionLength + 30);
    }

    [Fact]
    public void A_style_refuses_what_it_cannot_draw()
    {
        var style = new ChartStyle();

        Assert.Throws<ArgumentException>(() => style.WithPalette());
        Assert.Throws<ArgumentOutOfRangeException>(() => style.WithFontSize(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => style.WithFontSize(double.NaN));
        Assert.Throws<ArgumentException>(() => style.WithNumberFormat(" "));
        Assert.Throws<ArgumentNullException>(() => style.WithFont((FontFamily)null!));
    }

    [Fact]
    public void A_style_is_immutable()
    {
        var style = new ChartStyle();
        ChartStyle changed = style.WithLegend(false).WithValues(true).WithPalette(PdfColor.FromGray(0)).WithFontSize(10).WithNumberFormat("C0");

        Assert.True(style.ShowLegend);
        Assert.False(style.ShowValues);
        Assert.Equal(ChartStyle.DefaultPalette, style.Palette);
        Assert.Equal(8, style.FontSize);
        Assert.Null(style.NumberFormat);
        Assert.False(changed.ShowLegend);
        Assert.True(changed.ShowValues);
        Assert.Single(changed.Palette);
        Assert.Equal(10, changed.FontSize);
        Assert.Equal("C0", changed.NumberFormat);
    }
}
