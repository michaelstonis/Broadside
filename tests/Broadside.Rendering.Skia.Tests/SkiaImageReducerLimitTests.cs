using Broadside.Graphics;
using SkiaSharp;

namespace Broadside.Rendering.Skia.Tests;

/// <summary>
/// Issue #617, security review R1: the image reducer's horizontal pass stays within the image budget whatever the file asks for. The
/// pass is banded (issue #432), but one pixel row can still read sample rows far apart.
/// </summary>
public sealed class SkiaImageReducerLimitTests
{
    [Fact]
    public void An_upright_reduction_keeps_its_horizontal_pass_to_bands_of_rows()
    {
        using SKImage source = Column(1024);
        var toDevice = new Matrix(4096, 0, 0, 1.0 / 1024, 0, 0);
        Assert.True(ImageReducer.Applies(1, 1024, toDevice, out SKRectI pixels, out bool upright));
        Assert.True(upright);

        using SKImage? reduced = ImageReducer.Reduce(source, toDevice, pixels, interpolate: false);
        Assert.NotNull(reduced);
        Assert.Equal((4096, 1), (reduced.Width, reduced.Height));
    }

    [Fact]
    public void An_upright_reduction_whose_horizontal_pass_exceeds_the_image_budget_is_left_to_the_platform()
    {
        // 4096 sample rows under one pixel row 4096 pixels wide: the pass would keep 4096 x 2 values for about 3800 rows.
        using SKImage source = Column(4096);
        var toDevice = new Matrix(4096, 0, 0, 1.0 / 4096, 0, 0);
        Assert.True(ImageReducer.Applies(1, 4096, toDevice, out SKRectI pixels, out _));

        Assert.Null(ImageReducer.Reduce(source, toDevice, pixels, interpolate: false));
    }

    private static SKImage Column(int height)
    {
        byte[] samples = new byte[height];
        for (int y = 0; y < height; y++)
        {
            samples[y] = (byte)y;
        }

        return SKImage.FromPixelCopy(new SKImageInfo(1, height, SKColorType.Alpha8, SKAlphaType.Premul), samples, 1);
    }
}
