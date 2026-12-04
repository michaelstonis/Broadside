namespace Broadside.Layout.Flow;

/// <summary>
/// A linear value axis with "nice" ticks: the step is 1, 2 or 5 times a power of ten, and the axis runs from a multiple of the step at or
/// below the smallest value to one at or above the largest.
/// </summary>
internal readonly record struct AxisScale(double Minimum, double Maximum, double Step)
{
    /// <summary>Gets the number of ticks, both ends included.</summary>
    public int TickCount => (int)Math.Round((Maximum - Minimum) / Step) + 1;

    /// <summary>Gets the number of decimals a tick needs to be written exactly.</summary>
    public int Decimals => Math.Max(0, -(int)Math.Floor(Math.Log10(Step) + 1e-9));

    /// <summary>
    /// Returns the scale for values from <paramref name="low"/> to <paramref name="high"/> with at most about <paramref name="maxTicks"/>
    /// ticks. Equal ends widen around the value (to 0 to 1 for zero), so the axis always has length.
    /// </summary>
    public static AxisScale Create(double low, double high, int maxTicks)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high))
        {
            throw new ArgumentOutOfRangeException(nameof(low), "The axis ends shall be finite.");
        }

        if (low > high)
        {
            (low, high) = (high, low);
        }

        if (low == high)
        {
            if (low == 0)
            {
                high = 1;
            }
            else
            {
                double pad = Math.Abs(low) * 0.1;
                low -= pad;
                high += pad;
            }
        }

        int intervals = Math.Max(1, maxTicks - 1);
        double step = NiceStep((high - low) / intervals);

        // A rounded step can still give one interval too many once the ends snap outwards: widen until they fit.
        while (true)
        {
            double minimum = Math.Floor((low / step) + 1e-9) * step;
            double maximum = Math.Ceiling((high / step) - 1e-9) * step;
            if ((maximum - minimum) / step <= intervals + 1e-9 || step >= double.MaxValue / 10)
            {
                return new AxisScale(Clean(minimum, step), Clean(maximum, step), step);
            }

            step = NiceStep(step * 1.0001);
        }
    }

    /// <summary>Returns tick <paramref name="index"/>, rounded to the step so it prints without floating-point noise.</summary>
    public double Tick(int index) => Clean(Minimum + (index * Step), Step);

    /// <summary>Returns the position of <paramref name="value"/> on an axis drawn from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public double Map(double value, double from, double to) => from + ((value - Minimum) / (Maximum - Minimum) * (to - from));

    /// <summary>Returns the smallest 1, 2 or 5 times a power of ten at or above <paramref name="rough"/>.</summary>
    internal static double NiceStep(double rough)
    {
        if (!(rough > 0))
        {
            return 1;
        }

        double power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        double fraction = rough / power;
        double nice = fraction <= 1 + 1e-9 ? 1 : fraction <= 2 + 1e-9 ? 2 : fraction <= 5 + 1e-9 ? 5 : 10;
        return nice * power;
    }

    private static double Clean(double value, double step)
    {
        int decimals = Math.Clamp(-(int)Math.Floor(Math.Log10(step) + 1e-9) + 1, 0, 15);
        double rounded = Math.Round(value, decimals);
        return rounded == 0 ? 0 : rounded;
    }
}
