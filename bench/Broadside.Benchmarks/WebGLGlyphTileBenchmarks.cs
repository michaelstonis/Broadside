extern alias webgl;

using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.TestSupport;
using webgl::Broadside.Rendering.WebGL;

namespace Broadside.Benchmarks;

/// <summary>
/// The WebGL backend's CPU side recording 256-pixel tiles of a text page (the profile of #913, fix 3): 60 lines
/// of body text (one filled run of 90 glyphs each, an embedded TrueType program at 10 pt) that each cross many tiles, at 1 and 4 px/pt,
/// the row of tiles across the middle of the page, each replaying the paints that reach it as the viewer does. The recorder tessellates every glyph it does not
/// cull into the vertex buffer the GPU draws; culling a glyph whose outline misses the tile skips its flattening and tessellation.
/// Runs on the desktop: only the recording is measured, nothing is uploaded. <c>Allocated</c> must read <c>-</c>.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "BenchmarkDotNet releases them in [GlobalCleanup].")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1416", Justification = "The recorder only fills a command list; nothing here calls into the browser.")]
public class WebGLGlyphTileBenchmarks
{
    private const int TileSize = 256;

    private readonly CommandList _commands = new();
    private readonly CancellationTokenSource _stop = new();
    private PdfDocument? _document;
    private DisplayList? _list;
    private Recorder? _recorder;
    private Matrix _device;

    /// <summary>The zoom, in device pixels per point.</summary>
    [Params(1, 4)]
    public int Zoom { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _document = PdfDocument.Open(TextSamples.Page(BodyText()));
        _list = _document.Pages[0].CreateDisplayList();
        _recorder = new Recorder(_commands, []);

        // The row of tiles at the middle of the page (612 x 792 pt), y down.
        double y = (396 * Zoom) - (TileSize / 2.0);
        _device = new Matrix(Zoom, 0, 0, -Zoom, 0, (792 * Zoom) - y);
        RecordTiles();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _stop.Dispose();
        _document?.Dispose();
    }

    /// <summary>Records the row of tiles across the page; returns the vertices recorded.</summary>
    [Benchmark]
    public long RecordTiles()
    {
        long vertices = 0;
        for (int x = 0; x < 612 * Zoom; x += TileSize)
        {
            Matrix tile = _device * Matrix.CreateTranslation(-x, 0);
            _recorder!.Reset(_document!, tile, TileSize, TileSize, _stop);
            _list!.Replay(_recorder, Region(tile));
            vertices += _commands.VertexCount;
        }

        return vertices;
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

    /// <summary>The user-space rectangle a tile shows, two pixels wider each way.</summary>
    private static PdfRectangle Region(in Matrix tile)
    {
        tile.TryInvert(out Matrix inverse);
        PathPoint a = inverse.Transform(-2, -2);
        PathPoint c = inverse.Transform(TileSize + 2, TileSize + 2);
        return new PdfRectangle(Math.Min(a.X, c.X), Math.Min(a.Y, c.Y), Math.Max(a.X, c.X), Math.Max(a.Y, c.Y));
    }
}
