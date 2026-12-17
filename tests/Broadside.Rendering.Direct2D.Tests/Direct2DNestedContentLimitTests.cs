using Broadside.TestSupport;

namespace Broadside.Rendering.Direct2D.Tests;

/// <summary>
/// Both page renders of the Direct2D backend build their display list with <see cref="RenderOptions.MaxNestedContentLength"/> (ISO
/// 32000-2 §8.10.1, issue #956): a lower limit runs fewer forms, with one diagnostic, and the default runs them all.
/// </summary>
public sealed class Direct2DNestedContentLimitTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_page_render_runs_no_more_nested_content_than_its_options_allow(bool intoBitmap)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.RepeatedForm());
        using var renderer = new Direct2DBackend(Direct2DDeviceType.Warp);

        using Bitmap bounded = Render(renderer, document.Pages[0], new RenderOptions().WithMaxNestedContentLength(10 * ContentSamples.RepeatedFormRunCost), intoBitmap);
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentNestedLengthExceeded");
        using Bitmap all = Render(renderer, document.Pages[0], new RenderOptions(), intoBitmap);

        Assert.Equal(0xFF000000u, Pixel(bounded, (9 * 4) + 1, 5));
        Assert.Equal(0xFFFFFFFFu, Pixel(bounded, (10 * 4) + 1, 5));
        Assert.Equal(0xFF000000u, Pixel(all, (99 * 4) + 1, 5));
    }

    private static Bitmap Render(Direct2DBackend renderer, PdfPage page, RenderOptions options, bool intoBitmap)
    {
        if (!intoBitmap)
        {
            return renderer.Render(page, options);
        }

        PixelSize size = options.GetPixelSize(page);
        var bitmap = new Bitmap(size.Width, size.Height);
        renderer.Render(page, bitmap, options);
        return bitmap;
    }

    private static uint Pixel(Bitmap bitmap, int x, int y)
    {
        ReadOnlySpan<byte> row = bitmap.GetRow(y);
        int i = x * 4;
        return ((uint)row[i + 3] << 24) | ((uint)row[i + 2] << 16) | ((uint)row[i + 1] << 8) | row[i];
    }
}
