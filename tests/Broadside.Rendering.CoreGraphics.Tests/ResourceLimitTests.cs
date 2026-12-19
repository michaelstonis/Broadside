using Broadside.Graphics;

namespace Broadside.Rendering.CoreGraphics.Tests;

/// <summary>
/// Issue #617, security review R1 and R2: the image reducer's horizontal pass and the shading textures the backend rasterizes in
/// shading space stay within the image budget whatever the file asks for.
/// </summary>
public sealed class ResourceLimitTests
{
    [Fact]
    public void An_upright_reduction_keeps_its_horizontal_pass_to_bands_of_rows()
    {
        // One column of 1024 samples drawn into a strip 4096 pixels wide and one high: the pass keeps the rows that one pixel row reads.
        using PixelImage source = PixelImage.Copy(Column(1024), 1, 1024, 1);
        var toDevice = new Matrix(4096, 0, 0, 1.0 / 1024, 0, 0);
        Assert.True(ImageReducer.Applies(1, 1024, toDevice, out PixelRect pixels, out bool upright));
        Assert.True(upright);

        using PixelImage? reduced = ImageReducer.Reduce(source, toDevice, pixels, interpolate: false);
        Assert.NotNull(reduced);
        Assert.Equal((4096, 1), (reduced.Width, reduced.Height));
    }

    [Fact]
    public void An_upright_reduction_whose_horizontal_pass_exceeds_the_image_budget_is_left_to_the_platform()
    {
        // 4096 sample rows under one pixel row 4096 pixels wide: the pass would keep 4096 x 2 values for about 3800 rows (security
        // review R1). The reducer declines, and the image is drawn through CoreGraphics' own sampling.
        using PixelImage source = PixelImage.Copy(Column(4096), 1, 4096, 1);
        var toDevice = new Matrix(4096, 0, 0, 1.0 / 4096, 0, 0);
        Assert.True(ImageReducer.Applies(1, 4096, toDevice, out PixelRect pixels, out _));

        Assert.Null(ImageReducer.Reduce(source, toDevice, pixels, interpolate: false));
    }

    [Theory]
    [InlineData(5e8, 1e-6)]
    [InlineData(1e-6, 5e8)]
    [InlineData(1e6, 1e6)]
    [InlineData(612, 792)]
    public void A_shading_texture_is_held_to_the_image_budget_and_the_largest_side(double width, double height)
    {
        // Security review R2: a BBox of [0 0 5e8 1e-6] has a tiny area, so the area limit alone let its long side reach 2 GB.
        double scale = MeshRasterizer.TextureScale(4, width, height, out int pixelWidth, out int pixelHeight);
        Assert.InRange(pixelWidth, 1, MeshRasterizer.MaxTextureSide);
        Assert.InRange(pixelHeight, 1, MeshRasterizer.MaxTextureSide);
        Assert.InRange((long)pixelWidth * pixelHeight, 1, MeshRasterizer.MaxPixels + (2L * MeshRasterizer.MaxTextureSide) + 1);
        Assert.True(scale > 0 && scale <= 4);
    }

    [Fact]
    public void A_shading_texture_within_the_limits_keeps_the_device_scale()
    {
        double scale = MeshRasterizer.TextureScale(2, 100, 50, out int pixelWidth, out int pixelHeight);
        Assert.Equal(2, scale);
        Assert.Equal((200, 100), (pixelWidth, pixelHeight));
    }

    private static byte[] Column(int height)
    {
        byte[] samples = new byte[height];
        for (int y = 0; y < height; y++)
        {
            samples[y] = (byte)y;
        }

        return samples;
    }
}
