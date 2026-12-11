extern alias skia;
extern alias webgl;

using System.Diagnostics;
using System.Globalization;
using Broadside;
using Broadside.Benchmarks;
using Broadside.Graphics;
using Broadside.Rendering;

// Where the time of one huge vector page goes (docs/benchmarks/huge-vector-page.md).
//
//   Broadside.Benchmarks [contour-map.pdf] [--runs 5] [--stages]
//   Broadside.Benchmarks --pages file.pdf#index ... [--runs 3] [--backend software|skia|webgl] [--pool 15] [--skip-tiles | --tiles-only] [--image-cache-mib 64]   (text-and-image-pages.md)
//   Broadside.Benchmarks --census file.pdf
//
// Prints Markdown tables: open, display-list build (with allocations), the list's content, a whole-page render, and the viewer's
// 256-pixel tiles at fit, 1x, 4x and 16x (a 1280x900 CSS-pixel viewport at device pixel ratio 2, centered on the page), each tile
// timed through SoftwareRasterizer.Render(list, tile, transform) as SoftwareTileBackend draws it. With --stages, the same tiles
// are replayed through a probe backend that times the stroke stages apart: mapping the points to the device (the flattening
// floor: the contours have no curves), building the outline edges (Stroker into the ScanlineRasterizer), and the sweep.
if (args.Length > 0 && args[0] == "--pages")
{
    // The text- and image-heavy page profile (docs/benchmarks/text-and-image-pages.md).
    return TextImagePages.Run(args[1..]);
}

if (args.Length > 1 && args[0] == "--census")
{
    return TextImagePages.Census(args[1]);
}

string file = "samples/documents/pdf/contour-map.pdf";
int runs = 5;
bool stages = false;
string? hashFile = null;
var backends = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--runs":
            runs = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--stages":
            stages = true;
            break;
        case "--backend":
            // Times the tiles of one backend with path culling off and on and checks that every hashed tile is the same both ways.
            backends.Add(args[++i]);
            break;
        case "--hash":
            // Writes a SHA-256 of every tile's pixels at every zoom, to compare two builds bit for bit.
            hashFile = args[++i];
            break;
        default:
            file = args[i];
            break;
    }
}

const int tileSize = 256;
const int viewportWidth = 2560;
const int viewportHeight = 1800;
byte[] bytes = File.ReadAllBytes(file);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"## {Path.GetFileName(file)}, {bytes.Length / 1048576.0:0.0} MiB, {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} logical processors, median of {runs}"));
Console.WriteLine();

// Open and parse (xref, catalog, the page object).
double open = Median(runs, () =>
{
    using PdfDocument d = PdfDocument.Open(bytes);
    _ = d.Pages[0].MediaBox;
});

// Display-list build: content stream inflate, lex, interpret, path storage. A fresh document each time (no cache).
long allocated = 0;
double build = Median(runs, () =>
{
    using PdfDocument d = PdfDocument.Open(bytes);
    PdfPage p = d.Pages[0];
    long before = GC.GetAllocatedBytesForCurrentThread();
    DisplayList l = p.CreateDisplayList();
    allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    GC.KeepAlive(l);
});

using PdfDocument document = PdfDocument.Open(bytes);
PdfPage page = document.Pages[0];
DisplayList list = page.CreateDisplayList();
if (backends.Count > 0)
{
    int differing = 0;
    foreach (string name in backends)
    {
        using ITileRendererOwner renderer = name switch
        {
            "software" => new SoftwareTiles(list),
            "skia" => new SkiaTiles(list),
            _ => throw new ArgumentException($"Unknown backend '{name}': software or skia (CoreGraphics: bench/Broadside.Rendering.CoreGraphics.Benchmarks --huge-vector-page)."),
        };
        using var oracle = new SoftwareTiles(list);
        differing += HugeVectorTiles.Run(Console.Out, page, runs, renderer, hashFile, name == "software" ? null : oracle);
    }

    Console.WriteLine();
    Console.WriteLine(differing == 0 ? "Every hashed tile is identical with and without culling." : $"{differing} hashed tiles differ with and without culling.");
    return differing == 0 ? 0 : 1;
}
var census = new Census();
list.Replay(census);
Console.WriteLine("| Stage | Time (ms) | Notes |");
Console.WriteLine("|---|---:|---|");
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Open and parse | {open:0.0} | xref, trailer, page tree |"));
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Display-list build | {build:0} | {allocated / 1048576.0:0} MiB allocated; {list.OperationCount:N0} operations; {census.Strokes:N0} strokes with {census.StrokeSubpaths:N0} subpaths and {census.StrokeSegments:N0} segments; {census.Fills:N0} fills; {census.GlyphRuns:N0} glyph runs |"));

// The first region replay computes the bounds of every operation, once per list.
using (var warmTile = new Bitmap(tileSize, tileSize))
using (var warm = new SoftwareRasterizer())
{
    // A transform that puts the whole page far outside the tile: the replay computes the extents and then culls everything.
    long start = Stopwatch.GetTimestamp();
    warm.Render(list, warmTile, Matrix.CreateTranslation(1e6, 1e6));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| First region replay (extents) | {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} | operation bounds, computed once per list (includes first-call JIT) |"));
}

double pageWidth = page.CropBox.Width;
double pageHeight = page.CropBox.Height;
double fit = Math.Min(viewportWidth / pageWidth, viewportHeight / pageHeight);

// A whole page at the fit scale, one bitmap, from the cached list.
using (var rasterizer = new SoftwareRasterizer())
{
    var options = new RenderOptions().WithScale(fit);
    PixelSize size = options.GetPixelSize(page);
    Matrix device = options.GetDeviceTransform(page);
    using var bitmap = new Bitmap(size.Width, size.Height);
    double whole = Median(runs, () => rasterizer.Render(list, bitmap, device));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Whole page at fit ({size.Width}x{size.Height}), one bitmap | {whole:0} | software rasterizer, cached list |"));
}

Console.WriteLine();
Console.WriteLine("| Zoom | Scale (px/pt) | Page (px) | Visible tiles | Viewport total (ms) | Per tile mean / median / max (ms) |");
Console.WriteLine("|---|---:|---:|---:|---:|---|");
(string Name, double Scale)[] zooms = [("placeholder (0.25 px/pt)", 0.25), ("fit", fit), ("1x (100 %)", 96.0 / 72 * 2), ("4x", 4 * 96.0 / 72 * 2), ("16x", 16 * 96.0 / 72 * 2)];
var stageRows = new List<string>();
var webglRows = new List<string>();
foreach ((string name, double scale) in zooms)
{
    // The device transform of an unrotated page, built here because a 16x page is larger than a bitmap may be.
    var size = new PixelSize((int)Math.Ceiling(pageWidth * scale), (int)Math.Ceiling(pageHeight * scale));
    var device = new Matrix(scale, 0, 0, -scale, -page.CropBox.Left * scale, page.CropBox.Top * scale);
    List<(int Column, int Row)> tiles = VisibleTiles(size, viewportWidth, viewportHeight, tileSize);
    using var rasterizer = new SoftwareRasterizer();
    using var tile = new Bitmap(tileSize, tileSize);
    double[] perTile = new double[tiles.Count];
    double total = Median(runs, () =>
    {
        for (int t = 0; t < tiles.Count; t++)
        {
            long start = Stopwatch.GetTimestamp();
            rasterizer.Render(list, tile, TileTransform(device, tiles[t]));
            perTile[t] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    });
    if (hashFile is not null)
    {
        // Every tile of the page grid within a 12 x 12 block around the viewport, page edges included at fit.
        using var hashTile = new Bitmap(tileSize, tileSize);
        var lines = new List<string>();
        int columns = (size.Width + tileSize - 1) / tileSize, rowsCount = (size.Height + tileSize - 1) / tileSize;
        int c0 = Math.Max(0, tiles[0].Column - 2), r0 = Math.Max(0, tiles[0].Row - 2);
        for (int r = r0; r < Math.Min(rowsCount, r0 + 12); r++)
        {
            for (int c = c0; c < Math.Min(columns, c0 + 12); c++)
            {
                hashTile.Pixels.Clear();
                rasterizer.Render(list, hashTile, TileTransform(device, (c, r)));
                lines.Add($"{name} {c} {r} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(hashTile.Pixels))}");
            }
        }

        File.AppendAllLines(hashFile, lines);
    }

    double[] sorted = [.. perTile.Order()];
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {scale:0.00} | {size.Width}x{size.Height} | {tiles.Count} | {total:0} | {perTile.Average():0.0} / {sorted[sorted.Length / 2]:0.0} / {sorted[^1]:0.0} |"));

    if (stages)
    {
        // The WebGL backend's CPU side: the recorder tessellates every paint of the tile into its vertex buffer (no GPU here).
        // Recorded with the recorder's path culling off (before) and on (after).
        var commands = new webgl::Broadside.Rendering.WebGL.CommandList();
        var recorder = new webgl::Broadside.Rendering.WebGL.Recorder(commands, []);
        using var stop = new CancellationTokenSource();
        long vertices = 0;
        string cells = "";
        foreach (bool cull in (ReadOnlySpan<bool>)[false, true])
        {
            recorder.Culler.Enabled = cull;
            double recordMs = Median(runs, () =>
            {
                vertices = 0;
                foreach ((int Column, int Row) t in tiles)
                {
                    recorder.Reset(document, TileTransform(device, t), tileSize, tileSize, stop);
                    list.Replay(recorder, Region(TileTransform(device, t), tileSize, tileSize));
                    vertices += commands.VertexCount;
                }
            });
            cells += string.Create(CultureInfo.InvariantCulture, $" {recordMs / tiles.Count:0.0} | {vertices / tiles.Count:N0} | {vertices / tiles.Count * 16 / 1048576.0:0.0} |");
        }

        webglRows.Add(string.Create(CultureInfo.InvariantCulture, $"| {name} | {tiles.Count} |{cells}"));

        using var probe = new StageProbe(tileSize, tileSize);
        foreach ((int Column, int Row) t in tiles)
        {
            probe.Begin(TileTransform(device, t));
            list.Replay(probe, Region(TileTransform(device, t), tileSize, tileSize));
        }

        probe.Reset();
        foreach ((int Column, int Row) t in tiles)
        {
            probe.Begin(TileTransform(device, t));
            list.Replay(probe, Region(TileTransform(device, t), tileSize, tileSize));
        }

        stageRows.Add(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {tiles.Count} | {probe.Strokes / tiles.Count:N0} | {probe.Subpaths / tiles.Count:N0} | {probe.Segments / tiles.Count:N0} | {100.0 * probe.SubpathsOutside / Math.Max(1, probe.Subpaths):0.0} % | {probe.KeptSegments / tiles.Count:N0} | {probe.MapMs / tiles.Count:0.00} | {probe.CullMs / tiles.Count:0.00} | {probe.OutlineMs / tiles.Count:0.00} | {probe.SweepMs / tiles.Count:0.00} | {probe.OtherMs / tiles.Count:0.00} |"));
    }
}

if (stages)
{
    Console.WriteLine();
    Console.WriteLine("| Zoom | Tiles | Strokes reaching a tile | Their subpaths | Their segments | Subpaths wholly outside the tile | Segments kept by the culler | Map points (ms/tile) | Cull (ms/tile) | Outline edges (ms/tile) | Sweep (ms/tile) | Fills and text (ms/tile) |");
    Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
    foreach (string row in stageRows)
    {
        Console.WriteLine(row);
    }

    Console.WriteLine();
    Console.WriteLine("| Zoom | Tiles | Before: WebGL recording, CPU (ms/tile) | Before: vertices per tile | Before: upload per tile (MiB) | After: recording (ms/tile) | After: vertices per tile | After: upload per tile (MiB) |");
    Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|");
    foreach (string row in webglRows)
    {
        Console.WriteLine(row);
    }
}

return 0;

static Matrix TileTransform(in Matrix device, (int Column, int Row) tile) =>
    device * Matrix.CreateTranslation(-tile.Column * tileSize, -tile.Row * tileSize);

static List<(int Column, int Row)> VisibleTiles(PixelSize page, int viewportWidth, int viewportHeight, int tileSize)
{
    // The viewport centered on the page; every tile of the page grid it meets.
    double left = Math.Max(0, (page.Width - viewportWidth) / 2.0);
    double top = Math.Max(0, (page.Height - viewportHeight) / 2.0);
    double right = Math.Min(page.Width, left + viewportWidth);
    double bottom = Math.Min(page.Height, top + viewportHeight);
    var tiles = new List<(int, int)>();
    for (int row = (int)(top / tileSize); row * tileSize < bottom; row++)
    {
        for (int column = (int)(left / tileSize); column * tileSize < right; column++)
        {
            tiles.Add((column, row));
        }
    }

    return tiles;
}

static PdfRectangle Region(in Matrix device, int width, int height)
{
    device.TryInvert(out Matrix inverse);
    PathPoint a = inverse.Transform(-2, -2);
    PathPoint c = inverse.Transform(width + 2, height + 2);
    return new PdfRectangle(Math.Min(a.X, c.X), Math.Min(a.Y, c.Y), Math.Max(a.X, c.X), Math.Max(a.Y, c.Y));
}

static double Median(int runs, Action action)
{
    action();
    double[] times = new double[runs];
    for (int i = 0; i < runs; i++)
    {
        long start = Stopwatch.GetTimestamp();
        action();
        times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    Array.Sort(times);
    return times[runs / 2];
}

namespace Broadside.Benchmarks
{
    /// <summary>A tile renderer that owns native resources.</summary>
    internal interface ITileRendererOwner : ITileRenderer, IDisposable
    {
    }

    /// <summary>The software rasterizer drawing a tile as <c>SoftwareTileBackend</c> does: <c>Render(list, tile, transform)</c> on a cleared bitmap.</summary>
    internal sealed class SoftwareTiles(DisplayList list) : ITileRendererOwner
    {
        private readonly SoftwareRasterizer _rasterizer = new();
        private readonly Bitmap _tile = new(HugeVectorTiles.TileSize, HugeVectorTiles.TileSize);

        public string Name => "software";

        public bool Cull
        {
            set => _rasterizer.CullPaths = value;
        }

        public ReadOnlySpan<byte> Pixels => _tile.Pixels;

        public void Render(in Matrix tileTransform)
        {
            _tile.Pixels.Fill(255);
            _rasterizer.Render(list, _tile, tileTransform);
        }

        public void Dispose()
        {
            _rasterizer.Dispose();
            _tile.Dispose();
        }
    }

    /// <summary>The Skia backend drawing a tile onto a raster canvas, cleared to white.</summary>
    internal sealed class SkiaTiles : ITileRendererOwner
    {
        private readonly DisplayList _list;
        private readonly skia::Broadside.Rendering.Skia.SkiaBackend _backend = new();
        private readonly SkiaSharp.SKBitmap _bitmap = new(HugeVectorTiles.TileSize, HugeVectorTiles.TileSize, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        private readonly SkiaSharp.SKCanvas _canvas;

        public SkiaTiles(DisplayList list)
        {
            _list = list;
            _canvas = new SkiaSharp.SKCanvas(_bitmap);
        }

        public string Name => "skia";

        public bool Cull
        {
            set => _backend.CullPaths = value;
        }

        public ReadOnlySpan<byte> Pixels => _bitmap.GetPixelSpan();

        public void Render(in Matrix tileTransform)
        {
            _canvas.Clear(SkiaSharp.SKColors.White);
            _backend.Render(_list, _canvas, tileTransform);
        }

        public void Dispose()
        {
            _canvas.Dispose();
            _bitmap.Dispose();
            _backend.Dispose();
        }
    }

    /// <summary>Counts what a display list paints.</summary>
    internal sealed class Census : IRenderingBackend
    {
        public long Strokes;
        public long StrokeSubpaths;
        public long StrokeSegments;
        public long Fills;
        public long GlyphRuns;

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
        {
            Strokes++;
            foreach (PathVerb verb in path.Verbs)
            {
                if (verb == PathVerb.MoveTo)
                {
                    StrokeSubpaths++;
                }
                else if (verb != PathVerb.Close)
                {
                    StrokeSegments++;
                }
            }
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color) => Fills++;

        public void DrawGlyphs(in GlyphRun run) => GlyphRuns++;

        public void SaveState() { }
        public void RestoreState() { }
        public void SetTransform(in Matrix transform) { }
        public void IntersectClip(PathView path, FillRule rule) { }
        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion) { }
        public void DrawShading(in DisplayShading shading) { }
        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading) { }
        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading) { }
        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern) { }
        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern) { }
        public void FillImageMask(DisplayImageMask mask, in DisplayColor color) { }
        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode) { }
        public void SetSoftMask(in DisplaySoftMask mask) { }
        public void DrawGroup(in DisplayGroup group) { }
        public void BeginAnnotation(in DisplayAnnotation annotation) { }
        public void EndAnnotation() { }
        public void SetDeviceParameters(in DisplayDeviceParameters parameters) { }
    }

    /// <summary>Times the stages of the software rasterizer's strokes on the paints a tile's region replay reaches.</summary>
    internal sealed class StageProbe : IRenderingBackend, IDisposable
    {
        private readonly ScanlineRasterizer _scan = new();
        private readonly Stroker _stroker;
        private readonly PathCuller _culler = new();
        private readonly int _width;
        private readonly int _height;
        private Matrix _device;
        private Matrix _toDevice;
        private readonly Stack<Matrix> _states = new();

        public StageProbe(int width, int height)
        {
            _width = width;
            _height = height;
            _stroker = new Stroker(_scan);
            _scan.Rule = CoverageRule.Exact;
        }

        public long Strokes;
        public long Subpaths;
        public long SubpathsOutside;
        public long Segments;
        public double MapMs;
        public double CullMs;
        public long KeptSegments;
        public double OutlineMs;
        public double SweepMs;
        public double OtherMs;
        public double Sink;

        public void Begin(in Matrix device)
        {
            _device = device;
            _toDevice = device;
            _states.Clear();
        }

        public void Reset()
        {
            Strokes = Subpaths = SubpathsOutside = Segments = 0;
            MapMs = CullMs = OutlineMs = SweepMs = OtherMs = 0;
            KeptSegments = 0;
        }

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
        {
            Strokes++;

            // Mapping every point to the device and bounding each subpath: the floor of any flattening (the contours are lines).
            long start = Stopwatch.GetTimestamp();
            ReadOnlySpan<PathVerb> verbs = path.Verbs;
            ReadOnlySpan<PathPoint> points = path.Points;
            double reach = (Math.Abs(style.LineWidth) / 2 * Math.Sqrt((_toDevice.A * _toDevice.A) + (_toDevice.B * _toDevice.B))) + 2;
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            int p = 0;
            bool any = false;
            foreach (PathVerb verb in verbs)
            {
                int n = verb switch { PathVerb.MoveTo or PathVerb.LineTo => 1, PathVerb.QuadTo => 2, PathVerb.CubicTo => 3, _ => 0 };
                if (verb == PathVerb.MoveTo)
                {
                    if (any)
                    {
                        Close(left, top, right, bottom, reach);
                    }

                    (left, top, right, bottom) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
                    any = true;
                    Subpaths++;
                }
                else if (n > 0)
                {
                    Segments++;
                }

                for (int k = 0; k < n; k++)
                {
                    PathPoint d = _toDevice.Transform(points[p++]);
                    left = Math.Min(left, d.X);
                    right = Math.Max(right, d.X);
                    top = Math.Min(top, d.Y);
                    bottom = Math.Max(bottom, d.Y);
                }
            }

            if (any)
            {
                Close(left, top, right, bottom, reach);
            }

            MapMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            // The shared culler (PathCuller), as SoftwareRasterizer applies it, then the outline of what it keeps.
            start = Stopwatch.GetTimestamp();
            PathView kept = _culler.Stroke(path, style, _toDevice, 0, 0, _width, _height);
            KeptSegments += kept.Verbs.Length - CountMoves(kept.Verbs);
            CullMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            start = Stopwatch.GetTimestamp();
            _scan.Reset(_width, _height);
            _stroker.Stroke(kept, style, _toDevice);
            OutlineMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            start = Stopwatch.GetTimestamp();
            var sink = new CountSink();
            _scan.Paint(FillRule.NonZero, ref sink);
            Sink += sink.Total;
            SweepMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        private static int CountMoves(ReadOnlySpan<PathVerb> verbs)
        {
            int moves = 0;
            foreach (PathVerb verb in verbs)
            {
                moves += verb == PathVerb.MoveTo ? 1 : 0;
            }

            return moves;
        }

        private void Close(double left, double top, double right, double bottom, double reach)
        {
            if (right + reach < 0 || left - reach > _width || bottom + reach < 0 || top - reach > _height)
            {
                SubpathsOutside++;
            }
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color)
        {
            long start = Stopwatch.GetTimestamp();
            _scan.Reset(_width, _height);
            ReadOnlySpan<PathPoint> points = path.Points;
            PathPoint first = default, last = default;
            int p = 0;
            foreach (PathVerb verb in path.Verbs)
            {
                switch (verb)
                {
                    case PathVerb.MoveTo:
                        _scan.AddLine(last.X, last.Y, first.X, first.Y);
                        first = last = _toDevice.Transform(points[p++]);
                        break;
                    case PathVerb.LineTo:
                        PathPoint next = _toDevice.Transform(points[p++]);
                        _scan.AddLine(last.X, last.Y, next.X, next.Y);
                        last = next;
                        break;
                    case PathVerb.QuadTo:
                        p += 2;
                        break;
                    case PathVerb.CubicTo:
                        p += 3;
                        break;
                }
            }

            _scan.AddLine(last.X, last.Y, first.X, first.Y);
            var sink = new CountSink();
            _scan.Paint(rule, ref sink);
            Sink += sink.Total;
            OtherMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        public void SaveState() => _states.Push(_toDevice);
        public void RestoreState() => _toDevice = _states.Count > 0 ? _states.Pop() : _device;
        public void SetTransform(in Matrix transform) => _toDevice = transform * _device;
        public void DrawGlyphs(in GlyphRun run) { }
        public void IntersectClip(PathView path, FillRule rule) { }
        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion) { }
        public void DrawShading(in DisplayShading shading) { }
        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading) { }
        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading) { }
        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern) { }
        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern) { }
        public void FillImageMask(DisplayImageMask mask, in DisplayColor color) { }
        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode) { }
        public void SetSoftMask(in DisplaySoftMask mask) { }
        public void DrawGroup(in DisplayGroup group) { }
        public void BeginAnnotation(in DisplayAnnotation annotation) { }
        public void EndAnnotation() { }
        public void SetDeviceParameters(in DisplayDeviceParameters parameters) { }

        public void Dispose() => _scan.Dispose();

        private struct CountSink : ICoverageSink
        {
            public long Total;

            public void Span(int row, int x, int count, int coverage) => Total += count;
        }
    }
}
