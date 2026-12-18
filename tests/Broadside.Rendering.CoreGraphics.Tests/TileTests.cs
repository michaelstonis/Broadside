using System.Globalization;
using System.Text;
using Broadside.Graphics;
using Broadside.TestSupport;
using CoreGraphics;

namespace Broadside.Rendering.CoreGraphics.Tests;

/// <summary>
/// Tiles of one display list on the CoreGraphics backend (spec #33 story 14; the profile of #913, fixes 1 and 2):
/// glyphs wholly outside a tile are skipped without changing its pixels, and images whose resamplings fit the image budget where
/// the images and their resamplings together do not are converted once, however many passes draw the tiles.
/// </summary>
public sealed class TileTests
{
    private const int TileSize = 64;

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void Culling_glyphs_per_tile_changes_no_pixel(double scale, bool forceOutlines)
    {
        // About 2,000 glyphs of an embedded TrueType program in modes 0 to 2: filled runs are culled glyph by glyph, stroked ones not.
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(ContentSamples.TextHeavy(2000)));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        RenderOptions options = new RenderOptions().WithScale(scale);
        Matrix device = options.GetDeviceTransform(page);
        PixelSize size = options.GetPixelSize(page);
        using var culled = new CoreGraphicsBackend();
        using var whole = new CoreGraphicsBackend { CullPaths = false };

        // A band of tiles across the text, every column.
        int top = Math.Min(size.Height - TileSize, (int)(100 * scale)) / TileSize * TileSize;
        Assert.Equal(RenderTiles(whole, list, device, size.Width, top, top + (3 * TileSize), forceOutlines), RenderTiles(culled, list, device, size.Width, top, top + (3 * TileSize), forceOutlines));
    }

    /// <remarks>
    /// Three 128 x 128 images (64 KiB each as pixels) side by side, each drawn 90 pixels square, so its tiles draw a 32 KiB resampling.
    /// Under a 160 KiB budget the images and their resamplings do not fit together, but the resamplings do: every row of tiles reaches
    /// all three images, and releasing whole images least recently used converted each one again for every row and every pass, while
    /// each tile past the fourth was resampled by CoreGraphics, as its slots were taken by the exact transforms of the first four.
    /// </remarks>
    [Fact]
    public void Tiles_of_images_that_fit_only_as_resamplings_convert_nothing_again()
    {
        const long budget = 160 * 1024;
        byte[] file = SideBySide(count: 3, size: 128);
        (List<byte[]> expected, _, _) = RenderImageTiles(file, long.MaxValue / 4, passes: 1);
        (List<byte[]> pixels, int[] created, long kept) = RenderImageTiles(file, budget, passes: 3);

        Assert.Equal(3, created[0]);
        Assert.Equal(created[0], created[1]);
        Assert.Equal(created[0], created[2]);
        Assert.InRange(kept, 1, budget);
        Assert.Equal(expected, pixels);
    }

    private static (List<byte[]> Tiles, int[] Created, long Kept) RenderImageTiles(byte[] file, long budget, int passes)
    {
        using PdfDocument document = PdfDocument.Open(file, new PdfOptions().WithImageCacheBudget(budget));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        Matrix device = new RenderOptions().GetDeviceTransform(page);
        using var renderer = new CoreGraphicsBackend();
        int[] created = new int[passes];
        List<byte[]> tiles = [];
        for (int pass = 0; pass < passes; pass++)
        {
            // The images lie in device rows 102 to 192.
            tiles = RenderTiles(renderer, list, device, 612, 64, 256);
            created[pass] = renderer.ImagesCreated;
        }

        return (tiles, created, renderer.CachedImageBytes);
    }

    private static List<byte[]> RenderTiles(CoreGraphicsBackend renderer, DisplayList list, in Matrix device, int width, int top, int bottom, bool forceOutlines = false)
    {
        var tiles = new List<byte[]>();
        using CGBitmapContext context = BitmapRendering.CreateContext(TileSize, TileSize, out byte[] pixels, out _);
        context.ConcatCTM(new CGAffineTransform(1, 0, 0, -1, 0, TileSize));
        for (int y = top; y < bottom; y += TileSize)
        {
            for (int x = 0; x < width; x += TileSize)
            {
                Array.Clear(pixels);
                renderer.Render(list, context, device * Matrix.CreateTranslation(-x, -y), forceOutlines);
                context.Flush();
                tiles.Add([.. pixels]);
            }
        }

        return tiles;
    }

    private static byte[] SideBySide(int count, int size)
    {
        var content = new StringBuilder();
        var names = new StringBuilder();
        string[] objects = new string[count];
        for (int i = 0; i < count; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"q 90 0 0 90 {10 + (i * 95)} 600 cm /Im{i} Do Q ");
            names.Append(CultureInfo.InvariantCulture, $"/Im{i} {5 + i} 0 R ");
            var data = new StringBuilder(size * size * 3);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    data.Append((char)((x * 255 / size) & 0xFF)).Append((char)((y * 255 / size) & 0xFF)).Append((char)((i * 80) & 0xFF));
                }
            }

            objects[i] = ContentSamples.Stream(data.ToString(), string.Create(CultureInfo.InvariantCulture, $"/Type /XObject /Subtype /Image /Width {size} /Height {size} /ColorSpace /DeviceRGB /BitsPerComponent 8"));
        }

        return ContentSamples.OnePage(Encoding.Latin1.GetBytes(content.ToString()), $"/XObject << {names}>>", objects);
    }
}
