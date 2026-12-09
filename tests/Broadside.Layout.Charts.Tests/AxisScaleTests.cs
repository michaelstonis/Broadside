// CA5394: a seeded Random picks the ranges, so a failure repeats.
#pragma warning disable CA5394

using System.Globalization;
using Broadside.Layout.Flow;

namespace Broadside.Layout.Charts.Tests;

/// <summary>The value axis of charts (issue #689): "nice" steps of 1, 2 or 5 times a power of ten, ends on multiples of the step, negative ranges.</summary>
public sealed class AxisScaleTests
{
    [Theory]
    [InlineData(0.07, 0.1)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.11, 0.2)]
    [InlineData(1.9, 2)]
    [InlineData(2.5, 5)]
    [InlineData(5, 5)]
    [InlineData(7, 10)]
    [InlineData(27, 50)]
    [InlineData(1234, 2000)]
    public void A_step_rounds_up_to_one_two_or_five_times_a_power_of_ten(double rough, double expected) =>
        Assert.Equal(expected, AxisScale.NiceStep(rough), 12);

    [Theory]
    [InlineData(0, 100, 6, 0, 100, 20)]
    [InlineData(0, 170, 6, 0, 200, 50)]
    [InlineData(0, 135, 11, 0, 140, 20)]
    [InlineData(12, 87, 6, 0, 100, 20)]
    [InlineData(0.12, 0.87, 6, 0, 1, 0.2)]
    [InlineData(1001, 1009, 5, 1000, 1010, 5)]
    public void An_axis_runs_between_multiples_of_its_step(double low, double high, int ticks, double minimum, double maximum, double step)
    {
        AxisScale scale = AxisScale.Create(low, high, ticks);

        Assert.Equal(minimum, scale.Minimum, 12);
        Assert.Equal(maximum, scale.Maximum, 12);
        Assert.Equal(step, scale.Step, 12);
    }

    [Theory]
    [InlineData(-35, 80, 6, -50, 100, 50)]
    [InlineData(-120, -10, 6, -150, 0, 50)]
    [InlineData(-0.4, 0.3, 8, -0.4, 0.3, 0.1)]
    [InlineData(-1, 1, 3, -1, 1, 1)]
    public void A_negative_range_extends_below_zero_on_the_same_steps(double low, double high, int ticks, double minimum, double maximum, double step)
    {
        AxisScale scale = AxisScale.Create(low, high, ticks);

        Assert.Equal(minimum, scale.Minimum, 12);
        Assert.Equal(maximum, scale.Maximum, 12);
        Assert.Equal(step, scale.Step, 12);
    }

    [Fact]
    public void Every_axis_holds_its_values_in_at_most_the_ticks_asked_for_on_a_nice_step()
    {
        var random = new Random(689);
        for (int trial = 0; trial < 2000; trial++)
        {
            double magnitude = Math.Pow(10, random.Next(-4, 7));
            double a = (random.NextDouble() - 0.3) * magnitude;
            double b = (random.NextDouble() - 0.3) * magnitude;
            int ticks = random.Next(2, 12);
            AxisScale scale = AxisScale.Create(a, b, ticks);

            Assert.True(scale.Minimum <= Math.Min(a, b) + (scale.Step * 1e-9), $"{a}, {b}: minimum {scale.Minimum}");
            Assert.True(scale.Maximum >= Math.Max(a, b) - (scale.Step * 1e-9), $"{a}, {b}: maximum {scale.Maximum}");
            Assert.True(scale.TickCount <= Math.Max(2, ticks), $"{a}, {b}: {scale.TickCount} ticks for {ticks}");
            double mantissa = scale.Step / Math.Pow(10, Math.Floor(Math.Log10(scale.Step) + 1e-9));
            Assert.Contains(Math.Round(mantissa, 9), new[] { 1d, 2d, 5d });
        }
    }

    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(5, 5, 4.5, 5.5)]
    [InlineData(-20, -20, -22, -18)]
    public void Equal_ends_widen_so_the_axis_has_length(double low, double high, double minimum, double maximum)
    {
        AxisScale scale = AxisScale.Create(low, high, 6);

        Assert.True(scale.Minimum <= minimum && scale.Maximum >= maximum, $"{scale}");
        Assert.True(scale.Maximum > scale.Minimum);
    }

    [Fact]
    public void Ticks_print_without_floating_point_noise()
    {
        AxisScale scale = AxisScale.Create(0, 0.7, 8);

        string[] ticks = [.. Enumerable.Range(0, scale.TickCount).Select(index => scale.Tick(index).ToString(CultureInfo.InvariantCulture))];

        Assert.Equal(["0", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7"], ticks);
        Assert.Equal(1, scale.Decimals);
    }

    [Fact]
    public void Values_map_linearly_onto_the_drawn_axis()
    {
        AxisScale scale = AxisScale.Create(-50, 100, 4);

        Assert.Equal(10, scale.Map(-50, 10, 160), 9);
        Assert.Equal(60, scale.Map(0, 10, 160), 9);
        Assert.Equal(160, scale.Map(100, 10, 160), 9);
    }
}
