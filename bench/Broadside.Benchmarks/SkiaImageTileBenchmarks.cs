using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.Skia;
using Broadside.TestSupport;
using SkiaSharp;

namespace Broadside.Benchmarks;

/// <summary>
/// The Skia backend redrawing a viewport of 256-pixel tiles over three photographs side by side whose resamplings fit the image
/// budget but not beside the converted images (the profile of #913, fix 1; the catalogue page at 4x). Three
/// 512 x 512 RGB images (1 MiB each as Skia pixels) drawn 360 pixels square at 2 px/pt, so each tile draws a 506 KiB resampling,
/// under a 3 MiB budget: every row of tiles reaches all three. Releasing whole images least recently used converted and resampled
/// each again for every row of every pass; releasing the converted pixels first and keeping the resamplings, a warm pass converts
/// nothing. <c>Share</c> draws through the viewer's shared cache (<see cref="SkiaBackend.ShareConvertedImages"/>) or the backend's own.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "BenchmarkDotNet releases them in [GlobalCleanup].")]
public class SkiaImageTileBenchmarks
{
    private const int TileSize = 256;
    private const int Zoom = 2;

    private PdfDocument? _document;
    private DisplayList? _list;
    private SkiaBackend? _backend;
    private SKBitmap? _tile;
    private SKCanvas? _canvas;
    private Matrix _device;

    /// <summary>Whether the backend draws through the shared converted-image cache.</summary>
    [Params(false, true)]
    public bool Share { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _document = PdfDocument.Open(SideBySide(count: 3, size: 512), new PdfOptions().WithImageCacheBudget(3L << 20));
        _list = _document.Pages[0].CreateDisplayList();
        _device = new Matrix(Zoom, 0, 0, -Zoom, 0, 792 * Zoom);
        _backend = new SkiaBackend { ShareConvertedImages = Share };
        _tile = new SKBitmap(new SKImageInfo(TileSize, TileSize, SKColorType.Bgra8888, SKAlphaType.Premul));
        _canvas = new SKCanvas(_tile);
        WarmViewport();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _canvas?.Dispose();
        _tile?.Dispose();
        _backend?.Dispose();
        _document?.Dispose();
    }

    /// <summary>Redraws the ten tiles over the images (device rows 24 to 384, the page's 1224 pixels across).</summary>
    [Benchmark]
    public int WarmViewport()
    {
        SKCanvas canvas = _canvas!;
        for (int y = 0; y < 512; y += TileSize)
        {
            for (int x = 0; x < 1224; x += TileSize)
            {
                canvas.Clear(SKColors.White);
                _backend!.Render(_list!, canvas, _device * Matrix.CreateTranslation(-x, -y));
            }
        }

        return _backend!.ImagesCreated;
    }

    private static byte[] SideBySide(int count, int size)
    {
        var content = new StringBuilder();
        var names = new StringBuilder();
        string[] objects = new string[count];
        for (int i = 0; i < count; i++)
        {
            content.Append(CultureInfo.InvariantCulture, $"q 180 0 0 180 {20 + (i * 195)} 600 cm /Im{i} Do Q ");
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
