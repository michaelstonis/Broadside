using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.TestSupport;

namespace Broadside.Benchmarks;

/// <summary>
/// The software rasterizer drawing one 256-pixel tile of a contour-like page (docs/benchmarks/huge-vector-page.md): 40 strokes,
/// each one path of 8 open polylines of 400 segments with round joins and caps, that span the whole page, so the per-paint culling of
/// <c>DisplayList.Replay</c> rejects none of them. <c>Cull</c> switches the path culler (<c>PathCuller</c>; ISO 32000-2 §8.5.3) that
/// drops the subpaths and runs of segments whose outline cannot reach the tile: with it on, a tile at 4x costs a fraction of one
/// with it off, and the pixels are the same. <c>Allocated</c> must read <c>-</c> for every case: the culler's buffers are kept per
/// rasterizer. <c>Broadside.Rendering.Tests.PathCullerAllocationTests</c> fails the build if that regresses.
/// </summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "BenchmarkDotNet releases them in [GlobalCleanup].")]
public class ContourTileBenchmarks
{
    private const int TileSize = 256;

    private PdfDocument? _document;
    private DisplayList? _list;
    private Bitmap? _tile;
    private SoftwareRasterizer? _rasterizer;
    private Matrix _transform;

    /// <summary>The zoom, in device pixels per point.</summary>
    [Params(1, 4)]
    public int Zoom { get; set; }

    /// <summary>Whether the rasterizer culls path pieces outside the tile.</summary>
    [Params(false, true)]
    public bool Cull { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _document = PdfDocument.Open(ContentSamples.OnePage(Contours()));
        _list = _document.Pages[0].CreateDisplayList();
        _tile = new Bitmap(TileSize, TileSize);
        _rasterizer = new SoftwareRasterizer { CullPaths = Cull };

        // The tile at the middle of the page (612 x 792 pt) drawn at the zoom, y down.
        double x = (306 * Zoom) - (TileSize / 2.0);
        double y = (396 * Zoom) - (TileSize / 2.0);
        _transform = new Matrix(Zoom, 0, 0, -Zoom, -x, (792 * Zoom) - y);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _rasterizer?.Dispose();
        _tile?.Dispose();
        _document?.Dispose();
    }

    [Benchmark]
    public int Tile()
    {
        _tile!.Pixels.Clear();
        _rasterizer!.Render(_list!, _tile, _transform);
        return _tile.Pixels[(TileSize / 2 * _tile.Stride) + 2];
    }

    /// <summary>40 contour levels, each one stroke of 8 wavy polylines across the page (128,000 segments in all).</summary>
    private static byte[] Contours()
    {
        var content = new StringBuilder("1 j 1 J 0 0 1 RG ");
        for (int level = 0; level < 40; level++)
        {
            content.Append(level % 2 == 0 ? "0.3 w " : "0.7 w ");
            for (int line = 0; line < 8; line++)
            {
                double baseline = 10 + (line * 96) + (level * 2.4);
                for (int point = 0; point <= 400; point++)
                {
                    double x = point * 612.0 / 400;
                    double y = baseline + (6 * Math.Sin((x / 23) + level + line));
                    content.Append(CultureInfo.InvariantCulture, $"{x:0.##} {y:0.##} {(point == 0 ? "m" : "l")} ");
                }
            }

            content.Append("S ");
        }

        return Encoding.Latin1.GetBytes(content.ToString());
    }
}
