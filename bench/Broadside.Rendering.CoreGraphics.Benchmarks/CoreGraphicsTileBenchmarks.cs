using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.CoreGraphics;
using Broadside.TestSupport;
using CoreGraphics;

namespace Broadside.Benchmarks;

/// <summary>
/// The CoreGraphics backend redrawing a row of 256-pixel tiles (the profile of #913, fixes 1 and 2). <c>text</c>:
/// 60 lines of body text (one filled run of 90 glyphs each, an embedded TrueType program at 10 pt) at 1 and 4 px/pt, the row across
/// the middle of the page; every run crosses the row's tiles, and a glyph wholly outside the tile is skipped. <c>images</c>: three 512 x 512 RGB images (1 MiB each as pixels) side by side, drawn 360 pixels
/// square at 2 px/pt, under a 3 MiB image budget that holds their resamplings but not the images beside them; the tiles share one
/// resampling per image (moved by whole pixels) and the converted images are released before the resamplings, so a warm pass
/// converts nothing. Neither allocates per glyph or per image.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "BenchmarkDotNet releases them in [GlobalCleanup].")]
public class CoreGraphicsTileBenchmarks
{
    private const int TileSize = 256;

    private PdfDocument? _document;
    private DisplayList? _list;
    private CGBitmapContext? _context;
    private CoreGraphicsBackend? _renderer;
    private Matrix _device;
    private int _width;
    private int _top;
    private int _bottom;

    /// <summary>The page and zoom: text at 1 or 4 px/pt, or the images at 2 px/pt.</summary>
    [Params("text-1x", "text-4x", "images-2x")]
    public string Case { get; set; } = "text-1x";

    [GlobalSetup]
    public void Setup()
    {
        int zoom;
        if (Case.StartsWith("text", StringComparison.Ordinal))
        {
            zoom = Case == "text-4x" ? 4 : 1;
            _document = PdfDocument.Open(TextSamples.Page(BodyText()));
            _top = ((396 * zoom) - (TileSize / 2)) / TileSize * TileSize;
            _bottom = _top + TileSize;
        }
        else
        {
            zoom = 2;
            _document = PdfDocument.Open(SideBySide(count: 3, size: 512), new PdfOptions().WithImageCacheBudget(3L << 20));
            _top = 0;
            _bottom = 512;
        }

        _list = _document.Pages[0].CreateDisplayList();
        _device = new Matrix(zoom, 0, 0, -zoom, 0, 792 * zoom);
        _width = 612 * zoom;
        using CGColorSpace space = CGColorSpace.CreateSrgb()!;
        _context = new CGBitmapContext(null, TileSize, TileSize, 8, TileSize * 4, space, CGBitmapFlags.PremultipliedFirst | CGBitmapFlags.ByteOrder32Little);
        _context.ConcatCTM(new CGAffineTransform(1, 0, 0, -1, 0, TileSize));
        _renderer = new CoreGraphicsBackend();
        RedrawTiles();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _renderer?.Dispose();
        _context?.Dispose();
        _document?.Dispose();
    }

    /// <summary>Redraws the tiles; returns the images converted so far.</summary>
    [Benchmark]
    public int RedrawTiles()
    {
        for (int y = _top; y < _bottom; y += TileSize)
        {
            for (int x = 0; x < _width; x += TileSize)
            {
                _renderer!.Render(_list!, _context!, _device * Matrix.CreateTranslation(-x, -y));
            }
        }

        return _renderer!.ImagesCreated;
    }

    private static byte[] BodyText()
    {
        var content = new StringBuilder();
        for (int line = 0; line < 60; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 10 Tf 36 {756 - (line * 12)} Td (Hello, Broadside text show. Hello, Broadside text show. Hello, Broadside text show. Hello,) Tj ET\n");
        }

        return Encoding.ASCII.GetBytes(content.ToString());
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
