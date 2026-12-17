using Broadside.TestSupport;
using SkiaSharp;

namespace Broadside.Rendering.Skia.Tests;

/// <summary>
/// The Skia backend's page render builds its display list with <see cref="RenderOptions.MaxNestedContentLength"/> (ISO 32000-2
/// §8.10.1, issue #956): a lower limit runs fewer forms, with one diagnostic, and the default runs them all.
/// </summary>
public sealed class SkiaNestedContentLimitTests
{
    [Fact]
    public void A_page_render_runs_no_more_nested_content_than_its_options_allow()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.RepeatedForm());
        using var backend = new SkiaBackend();

        using SKBitmap bounded = backend.Render(document.Pages[0], new RenderOptions().WithMaxNestedContentLength(10 * ContentSamples.RepeatedFormRunCost));
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentNestedLengthExceeded");
        using SKBitmap all = backend.Render(document.Pages[0], new RenderOptions());

        Assert.Equal(SKColors.Black, bounded.GetPixel((9 * 4) + 1, 5));
        Assert.Equal(SKColors.White, bounded.GetPixel((10 * 4) + 1, 5));
        Assert.Equal(SKColors.Black, all.GetPixel((99 * 4) + 1, 5));
    }
}
