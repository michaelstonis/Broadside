using Broadside.GoldenImages;
using Broadside.TestSupport;

namespace Broadside.Rendering.CoreGraphics.Tests;

/// <summary>
/// The CoreGraphics backend's page render builds its display list with <see cref="RenderOptions.MaxNestedContentLength"/> (ISO 32000-2
/// §8.10.1, issue #956): a lower limit runs fewer forms, with one diagnostic, and the default runs them all.
/// </summary>
public sealed class CoreGraphicsNestedContentLimitTests
{
    [Fact]
    public void A_page_render_runs_no_more_nested_content_than_its_options_allow()
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.RepeatedForm());

        GoldenImage bounded = BitmapRendering.Render(document.Pages[0], new RenderOptions().WithMaxNestedContentLength(10 * ContentSamples.RepeatedFormRunCost));
        Assert.Single(document.Diagnostics, static diagnostic => diagnostic.Code == "ContentNestedLengthExceeded");
        GoldenImage all = BitmapRendering.Render(document.Pages[0], new RenderOptions());

        Assert.Equal(((byte)0, (byte)0, (byte)0), bounded[(9 * 4) + 1, 5]);
        Assert.Equal(((byte)255, (byte)255, (byte)255), bounded[(10 * 4) + 1, 5]);
        Assert.Equal(((byte)0, (byte)0, (byte)0), all[(99 * 4) + 1, 5]);
    }
}
