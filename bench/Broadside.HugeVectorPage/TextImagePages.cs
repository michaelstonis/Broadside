extern alias skia;
extern alias webgl;

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Broadside.Graphics;
using Broadside.Rendering;

namespace Broadside.Benchmarks;

/// <summary>
/// Where the time of text- and image-heavy pages goes, per stage and per tile (docs/benchmarks/text-and-image-pages.md):
///
///   Broadside.Benchmarks --pages file.pdf#index ... [--runs 3] [--backend software|skia] [--pool 15] [--skip-tiles]
///
/// For each page it prints the page's content and display-list build, the glyph work a viewport needs at each zoom (glyph paints,
/// distinct glyph masks, masks too large to cache, the flattening and sweep those masks cost, and the masks a pool of rasterizers
/// builds), every image's decoded size against the size it is drawn at, its decode and conversion times, and the tile set of each
/// backend timed stage by stage (<see cref="PageTileRun"/>). <c>--census file.pdf</c> lists every page's content, to choose pages.
/// </summary>
internal static class TextImagePages
{
    private const int TileSize = HugeVectorTiles.TileSize;

    public static int Run(string[] args)
    {
        int runs = 3;
        int pool = Math.Max(1, Environment.ProcessorCount - 1);
        bool tiles = true;
        bool tilesOnly = false;
        var backends = new List<string>();
        var pages = new List<PageSpec>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--runs":
                    runs = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--backend":
                    backends.Add(args[++i]);
                    break;
                case "--pool":
                    pool = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--skip-tiles":
                    tiles = false;
                    break;
                case "--tiles-only":
                    tilesOnly = true;
                    break;
                case "--image-cache-mib":
                    PageTileRun.Options = new PdfOptions().WithImageCacheBudget(long.Parse(args[++i], CultureInfo.InvariantCulture) << 20);
                    break;
                default:
                    pages.Add(PageSpec.Parse(args[i]));
                    break;
            }
        }

        if (backends.Count == 0)
        {
            backends.AddRange(["software", "skia", "webgl"]);
        }

        TextWriter output = Console.Out;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"## Text- and image-heavy pages: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} logical processors, {runs} runs, pool of {pool}"));
        if (!tilesOnly)
        {
            output.WriteLine();
            output.WriteLine("### Content and display-list build");
            output.WriteLine();
            output.WriteLine("| Page | Size (pt) | Operations | Glyph runs | Glyphs | Font programs | Images (decoded at build / deferred) | Image samples (MP) | Image masks | Shadings | Groups | Open (ms) | Build, fresh document (ms) | Allocated (MiB) |");
            output.WriteLine("|---|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|");
            foreach (PageSpec spec in pages)
            {
                Content(output, spec, runs);
            }

            output.WriteLine();
            output.WriteLine("### Glyphs per viewport (software rasterizer's glyph cache, quantized positions)");
            output.WriteLine();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Page | Zoom | Tiles | Glyph paints | Distinct masks | Paints per mask | Glyphs filled in place (over 512 px) | Masks built by {pool} rasterizers, round robin | Flatten and edges for the distinct masks (ms) | Sweep (ms) | In place, flatten and sweep, all tiles (ms) | Mask runs (KiB) |"));
            output.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
            foreach (PageSpec spec in pages)
            {
                Glyphs(output, spec, pool);
            }

            output.WriteLine();
            output.WriteLine("### Images per viewport: decoded against drawn (k = 2 samples per device pixel)");
            output.WriteLine();
            output.WriteLine("| Page | Image | Source | Samples | Color space | Zoom | Drawn (px) | Reduction | Decoded (px) | Decoded samples per drawn pixel | Tiles reached |");
            output.WriteLine("|---|---:|---|---|---|---|---|---:|---|---:|---:|");
            var decodes = new List<string>();
            foreach (PageSpec spec in pages)
            {
                Images(output, spec, runs, decodes);
            }

            output.WriteLine();
            output.WriteLine("### Image decode and conversion, once per image and reduction (fresh document each run)");
            output.WriteLine();
            output.WriteLine("| Page | Image | Reduction | Decode (ms) | Decoded (MiB) | Converter, first use (ms) | Convert to BGRA (ms) | Converted (MiB) |");
            output.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|");
            foreach (string row in decodes)
            {
                output.WriteLine(row);
            }

            output.WriteLine();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"### Glyph masks built by a pool: one software rasterizer against {pool} (round robin), zoom-in order"));
            output.WriteLine();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| Page | Zoom | One rasterizer: viewport (ms) | Glyph misses | {pool} rasterizers: viewport (ms) | Glyph misses |"));
            output.WriteLine("|---|---|---:|---:|---:|---:|");
            foreach (PageSpec spec in pages)
            {
                Pool(output, spec, pool);
            }
        }

        if (!tiles)
        {
            return 0;
        }

        output.WriteLine();
        output.WriteLine("### Tiles per zoom and backend");
        output.WriteLine();
        output.WriteLine("Open: a freshly opened document, its list built (not timed) and a new backend, then the viewport. Zoom-in: one document and backend through every zoom from the placeholder to 16x, the first viewport at each. Redraw: the viewport again, everything cached. Stage times include everything the backend does in that call (a group's content is under groups).");
        output.WriteLine();
        PageTileRun.WriteHeader(output);
        foreach (PageSpec spec in pages)
        {
            foreach (string backend in backends)
            {
                PageTileRun.Run(output, spec, runs, list => backend switch
                {
                    "software" => new SoftwarePageTiles(list),
                    "skia" => new SkiaPageTiles(list),
                    "webgl" => new WebGLPageTiles(list),
                    _ => throw new ArgumentException($"Unknown backend '{backend}': software, skia or webgl (CoreGraphics: bench/Broadside.Rendering.CoreGraphics.Benchmarks --text-image-pages)."),
                });
            }
        }

        return 0;
    }

    /// <summary>Prints one row per page of <paramref name="path"/>: what each page holds, to choose the pages to profile.</summary>
    public static int Census(string path)
    {
        using PdfDocument document = PdfDocument.Open(File.ReadAllBytes(path));
        Console.WriteLine("| Page | Glyphs | Images | Image samples (MP) | Image masks | Shadings | Groups | Fills | Strokes |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        for (int i = 0; i < document.Pages.Count; i++)
        {
            var census = new PageCensus();
            document.Pages[i].CreateDisplayList().Replay(census);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {Path.GetFileName(path)}#{i} | {census.Glyphs:N0} | {census.ImageSet.Count} | {census.ImageSet.Sum(image => (long)image.Geometry.Width * image.Geometry.Height) / 1e6:0.00} | {census.Masks} | {census.Shadings} | {census.Groups} | {census.Fills} | {census.Strokes} |"));
        }

        return 0;
    }

    private static void Content(TextWriter output, PageSpec spec, int runs)
    {
        byte[] bytes = File.ReadAllBytes(spec.Path);
        double open = HugeVectorTiles.Median(runs, () =>
        {
            using PdfDocument d = PdfDocument.Open(bytes);
            _ = d.Pages[spec.Index].MediaBox;
        });
        long allocated = 0;
        double build = HugeVectorTiles.Median(runs, () =>
        {
            using PdfDocument d = PdfDocument.Open(bytes);
            PdfPage p = d.Pages[spec.Index];
            long before = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(p.CreateDisplayList());
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        });
        using PdfDocument document = PdfDocument.Open(bytes);
        PdfPage page = document.Pages[spec.Index];
        DisplayList list = page.CreateDisplayList();
        var census = new PageCensus();
        list.Replay(census);
        int atBuild = census.ImageSet.Count(image => ImageOrigin(image) == "decoded at build");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {spec} | {page.CropBox.Width:0} x {page.CropBox.Height:0} | {list.OperationCount:N0} | {census.Runs:N0} | {census.Glyphs:N0} | {census.Programs.Count} | {census.ImageSet.Count} ({atBuild} / {census.ImageSet.Count - atBuild}) | {census.ImageSet.Sum(image => (long)image.Geometry.Width * image.Geometry.Height) / 1e6:0.00} | {census.Masks} | {census.Shadings} | {census.Groups} | {open:0.0} | {build:0.0} | {allocated / 1048576.0:0.0} |"));
    }

    private static void Glyphs(TextWriter output, PageSpec spec, int pool)
    {
        using PdfDocument document = PdfDocument.Open(File.ReadAllBytes(spec.Path));
        PdfPage page = document.Pages[spec.Index];
        DisplayList list = page.CreateDisplayList();
        foreach ((string zoom, double scale) in HugeVectorTiles.Zooms(page))
        {
            Matrix device = HugeVectorTiles.PageDevice(page, scale);
            List<(int Column, int Row)> tiles = HugeVectorTiles.VisibleTiles(HugeVectorTiles.PageSize(page, scale));
            using var probe = new GlyphProbe(pool);
            for (int t = 0; t < tiles.Count; t++)
            {
                Matrix tile = HugeVectorTiles.TileTransform(device, tiles[t]);
                probe.Begin(tile, t % pool);
                list.Replay(probe, Region(tile));
            }

            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {spec} | {zoom} | {tiles.Count} | {probe.Paints:N0} | {probe.Distinct:N0} | {(double)probe.Paints / Math.Max(1, probe.Distinct):0.0} | {probe.InPlace:N0} | {probe.PoolMasks:N0} | {probe.FlattenMs:0.0} | {probe.SweepMs:0.0} | {probe.InPlaceMs:0.0} | {probe.MaskSpans * 8 / 1024.0:0} |"));
        }
    }

    private static void Images(TextWriter output, PageSpec spec, int runs, List<string> decodes)
    {
        byte[] bytes = File.ReadAllBytes(spec.Path);
        using PdfDocument document = PdfDocument.Open(bytes);
        PdfPage page = document.Pages[spec.Index];
        DisplayList list = page.CreateDisplayList();
        DisplayImage[] images = list.Images;
        var reductions = new SortedSet<(int Image, int Reduction)>();
        foreach ((string zoom, double scale) in HugeVectorTiles.Zooms(page))
        {
            Matrix device = HugeVectorTiles.PageDevice(page, scale);
            List<(int Column, int Row)> tiles = HugeVectorTiles.VisibleTiles(HugeVectorTiles.PageSize(page, scale));
            var probe = new ImageProbe(document);
            foreach ((int Column, int Row) t in tiles)
            {
                Matrix tile = HugeVectorTiles.TileTransform(device, t);
                probe.Begin(tile);
                list.Replay(probe, Region(tile));
            }

            foreach ((DisplayImage image, ImageProbe.Seen seen) in probe.Images)
            {
                int index = Array.IndexOf(images, image);
                int reduction = seen.Reduction;
                reductions.Add((index, reduction));
                int width = (seen.SourceWidth + (1 << reduction) - 1) >> reduction;
                int height = (seen.SourceHeight + (1 << reduction) - 1) >> reduction;
                double drawn = Math.Max(1, seen.DrawnWidth * seen.DrawnHeight);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {spec} | {(index < 0 ? "mask" : index)} | {seen.Source} | {seen.SourceWidth} x {seen.SourceHeight} | {seen.Space} | {zoom} | {seen.DrawnWidth:0} x {seen.DrawnHeight:0} | 1/{1 << reduction} | {width} x {height} | {width * (double)height / drawn:0.0} | {seen.Tiles} |"));
            }
        }

        foreach ((int index, int reduction) in reductions)
        {
            if (index < 0)
            {
                continue;
            }

            var decode = new List<double>();
            var converter = new List<double>();
            var convert = new List<double>();
            long decoded = 0;
            long converted = 0;
            for (int run = 0; run < runs; run++)
            {
                // A fresh document, so that neither the decoded samples nor the converter are cached.
                using PdfDocument fresh = PdfDocument.Open(bytes);
                DisplayList freshList = fresh.Pages[spec.Index].CreateDisplayList();
                DisplayImage image = freshList.Images[index];
                DisplayImagePaint paint = freshList.ImagePaints.Length > 0 ? freshList.ImagePaints[0] : default;
                long start = Stopwatch.GetTimestamp();
                DisplayImageSamples? samples = image.GetSamplesAt(reduction);
                DisplayImageSamples? soft = samples is { } s && image.SoftMask is { } mask && ImageSource.FoldsSoftMask(image, s, mask.GetSamplesAt(s.Reduction))
                    ? mask.GetSamplesAt(s.Reduction)
                    : null;
                decode.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                if (samples is not { } decodedSamples)
                {
                    break;
                }

                decoded = (long)decodedSamples.Stride * decodedSamples.Height;
                start = Stopwatch.GetTimestamp();
                PdfColorConverter colors = fresh.GetColorConverter(image.ColorSpace, default(PixelModel).Convert(paint.Conversion), paint.DefaultColorSpaces);
                converter.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                using var source = new ImageSource();
                start = Stopwatch.GetTimestamp();
                source.Prepare(image, decodedSamples, soft, colors);
                convert.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                converted = (long)decodedSamples.Width * decodedSamples.Height * 4;
            }

            decodes.Add(string.Create(CultureInfo.InvariantCulture,
                $"| {spec} | {index} | 1/{1 << reduction} | {Median(decode):0.0} | {decoded / 1048576.0:0.00} | {Median(converter):0.00} | {Median(convert):0.0} | {converted / 1048576.0:0.00} |"));
        }
    }

    private static void Pool(TextWriter output, PageSpec spec, int pool)
    {
        using PdfDocument document = PdfDocument.Open(File.ReadAllBytes(spec.Path));
        PdfPage page = document.Pages[spec.Index];
        DisplayList list = page.CreateDisplayList();

        // Warm the document's caches (decoded and converted images, converters) first: only the glyph masks differ between the two.
        using (var warm = new SoftwarePageTiles(list))
        {
            foreach ((string _, double scale) in HugeVectorTiles.Zooms(page))
            {
                PageTileRun.Viewport(page, scale, warm.Render, out _);
            }
        }

        SoftwarePageTiles[] one = [new SoftwarePageTiles(list)];
        SoftwarePageTiles[] many = [.. Enumerable.Range(0, pool).Select(_ => new SoftwarePageTiles(list))];
        try
        {
            foreach ((string zoom, double scale) in HugeVectorTiles.Zooms(page))
            {
                (double oneMs, long oneMisses) = RoundRobin(page, scale, one);
                (double manyMs, long manyMisses) = RoundRobin(page, scale, many);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {spec} | {zoom} | {oneMs:0} | {oneMisses:N0} | {manyMs:0} | {manyMisses:N0} |"));
            }
        }
        finally
        {
            foreach (SoftwarePageTiles tiles in one.Concat(many))
            {
                tiles.Dispose();
            }
        }
    }

    private static (double Milliseconds, long Misses) RoundRobin(PdfPage page, double scale, SoftwarePageTiles[] backends)
    {
        long misses = backends.Sum(b => b.Rasterizer.GlyphCacheStatistics.Misses);
        int next = 0;
        double ms = PageTileRun.Viewport(page, scale, (in Matrix t) => backends[next++ % backends.Length].Render(t), out _);
        return (ms, backends.Sum(b => b.Rasterizer.GlyphCacheStatistics.Misses) - misses);
    }

    /// <summary>The part of default user space a tile's region replay keeps: the tile widened by 2 pixels, mapped back.</summary>
    internal static PdfRectangle Region(in Matrix device)
    {
        device.TryInvert(out Matrix inverse);
        PathPoint a = inverse.Transform(-2, -2);
        PathPoint c = inverse.Transform(TileSize + 2, TileSize + 2);
        return new PdfRectangle(Math.Min(a.X, c.X), Math.Min(a.Y, c.Y), Math.Max(a.X, c.X), Math.Max(a.Y, c.Y));
    }

    /// <summary>Where an image's samples come from: its codec, decoded when drawn, or samples decoded when the list was built.</summary>
    internal static string ImageOrigin(DisplayImage image)
    {
        object? source = typeof(DisplayImage).GetField("_source", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(image);
        object? encoded = source?.GetType().GetProperty("Encoded")?.GetValue(source);
        object? filter = encoded?.GetType().GetField("_filter", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(encoded);
        return filter is null ? "decoded at build" : filter.GetType().Name.Replace("Filter", "", StringComparison.Ordinal);
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return double.NaN;
        }

        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }

    /// <summary>Counts what a display list paints, nested lists not included.</summary>
    private sealed class PageCensus : IRenderingBackend
    {
        public long Runs;
        public long Glyphs;
        public long Masks;
        public long Shadings;
        public long Groups;
        public long Fills;
        public long Strokes;

        public HashSet<object> Programs { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<DisplayImage> ImageSet { get; } = new(ReferenceEqualityComparer.Instance);

        public void DrawGlyphs(in GlyphRun run)
        {
            Runs++;
            Glyphs += run.Glyphs.Length;
            if (run.Program is not null)
            {
                Programs.Add(run.Program);
            }
        }

        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion) => ImageSet.Add(image);

        public void FillImageMask(DisplayImageMask mask, in DisplayColor color) => Masks++;

        public void DrawShading(in DisplayShading shading) => Shadings++;

        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading) => Shadings++;

        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading) => Shadings++;

        public void DrawGroup(in DisplayGroup group)
        {
            Groups++;
            group.Replay(this);
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color) => Fills++;

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color) => Strokes++;

        public void SaveState() { }
        public void RestoreState() { }
        public void SetTransform(in Matrix transform) { }
        public void IntersectClip(PathView path, FillRule rule) { }
        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern) { }
        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern) { }
        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode) { }
        public void SetSoftMask(in DisplaySoftMask mask) { }
        public void BeginAnnotation(in DisplayAnnotation annotation) { }
        public void EndAnnotation() { }
        public void SetDeviceParameters(in DisplayDeviceParameters parameters) { }
    }

    /// <summary>A replay probe that follows the current transform, as a backend does.</summary>
    private abstract class TransformProbe : IRenderingBackend
    {
        private readonly Stack<Matrix> _states = new();
        private Matrix _device;

        protected Matrix ToDevice { get; private set; }

        protected void BeginTransform(in Matrix device)
        {
            _device = device;
            ToDevice = device;
            _states.Clear();
        }

        public void SaveState() => _states.Push(ToDevice);
        public void RestoreState() => ToDevice = _states.Count > 0 ? _states.Pop() : _device;
        public void SetTransform(in Matrix transform) => ToDevice = transform * _device;
        public virtual void DrawGlyphs(in GlyphRun run) { }
        public virtual void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion) { }
        public virtual void FillImageMask(DisplayImageMask mask, in DisplayColor color) { }
        public void FillPath(PathView path, FillRule rule, in DisplayColor color) { }
        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color) { }
        public void IntersectClip(PathView path, FillRule rule) { }
        public void DrawShading(in DisplayShading shading) { }
        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading) { }
        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading) { }
        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern) { }
        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern) { }
        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode) { }
        public void SetSoftMask(in DisplaySoftMask mask) { }

        // A group's content is part of the page: replayed through the probe with the transform it starts with.
        public void DrawGroup(in DisplayGroup group)
        {
            SaveState();
            group.Replay(this);
            RestoreState();
        }

        public void BeginAnnotation(in DisplayAnnotation annotation) { }
        public void EndAnnotation() { }
        public void SetDeviceParameters(in DisplayDeviceParameters parameters) { }
    }

    /// <summary>
    /// Follows the software rasterizer's glyph path (<c>SoftwareRasterizer.FillFromMask</c>) on every glyph a tile's region replay
    /// reaches: culls the glyphs whose mask misses the tile, keys the rest as the glyph cache does (quantized positions), and builds
    /// each distinct mask once, timing the flattening into edges and the sweep apart. Glyphs over 512 pixels are filled in place,
    /// in every tile they reach; they are timed per tile.
    /// </summary>
    private sealed class GlyphProbe : TransformProbe, IDisposable
    {
        private const int MaxMaskSize = 512;
        private const double Tolerance = 0.1;
        private readonly ScanlineRasterizer _scan = new();
        private readonly HashSet<(object, int, double, double, double, double, double, double)> _keys = [];
        private readonly HashSet<(object, int, double, double, double, double, double, double)>[] _pool;
        private int _slot;

        public GlyphProbe(int pool)
        {
            _pool = [.. Enumerable.Range(0, pool).Select(_ => new HashSet<(object, int, double, double, double, double, double, double)>())];
            _scan.Rule = CoverageRule.Exact;
        }

        public long Paints;
        public long InPlace;
        public long PoolMasks;
        public long MaskSpans;
        public double FlattenMs;
        public double SweepMs;
        public double InPlaceMs;

        public long Distinct => _keys.Count;

        public void Begin(in Matrix device, int slot)
        {
            BeginTransform(device);
            _slot = slot;
        }

        public override void DrawGlyphs(in GlyphRun run)
        {
            if (!run.Fills || run.Program is null || run.RenderingMode >= TextRenderingMode.FillClip)
            {
                return;
            }

            for (int i = 0; i < run.Glyphs.Length; i++)
            {
                PathView outline = run.GetOutline(i);
                if (outline.IsEmpty)
                {
                    continue;
                }

                Matrix m = run.GetGlyphTransform(i) * ToDevice;
                double originX = Math.Floor(m.E);
                double originY = Math.Floor(m.F);
                double x = Quarter(m.E - originX, ref originX);
                double y = Quarter(m.F - originY, ref originY);
                var local = new Matrix(m.A, m.B, m.C, m.D, x, y);
                Bounds(outline, local, out double minX, out double minY, out double maxX, out double maxY);
                if (!(maxX - minX <= MaxMaskSize - 2 && maxY - minY <= MaxMaskSize - 2))
                {
                    // Filled in place: the whole outline is scan converted at the tile, in every tile it reaches.
                    if (maxX + originX < -1 || minX + originX > TileSize + 1 || maxY + originY < -1 || minY + originY > TileSize + 1)
                    {
                        continue;
                    }

                    InPlace++;
                    long begin = Stopwatch.GetTimestamp();
                    _scan.Reset(TileSize, TileSize);
                    AddPath(outline, m, TileSize, TileSize);
                    var sink = new CountSink();
                    _scan.Paint(FillRule.NonZero, ref sink);
                    InPlaceMs += Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                    continue;
                }

                int left = (int)Math.Floor(minX);
                int top = (int)Math.Floor(minY);
                int width = (int)Math.Ceiling(maxX) - left + 1;
                int height = (int)Math.Ceiling(maxY) - top + 1;
                if (left + (int)originX + width < -1 || left + (int)originX > TileSize + 1 || top + (int)originY + height < -1 || top + (int)originY > TileSize + 1)
                {
                    continue;
                }

                Paints++;
                var key = (run.Program, run.Glyphs[i].GlyphId, m.A, m.B, m.C, m.D, x, y);
                if (_pool[_slot].Add(key))
                {
                    PoolMasks++;
                }

                if (!_keys.Add(key))
                {
                    continue;
                }

                long start = Stopwatch.GetTimestamp();
                _scan.Reset(width, height);
                AddPath(outline, new Matrix(m.A, m.B, m.C, m.D, x - left, y - top), width, height);
                long middle = Stopwatch.GetTimestamp();
                var spans = new CountSink();
                _scan.Sweep(FillRule.NonZero, ref spans);
                long end = Stopwatch.GetTimestamp();
                MaskSpans += spans.Spans;
                FlattenMs += (middle - start) * 1000.0 / Stopwatch.Frequency;
                SweepMs += (end - middle) * 1000.0 / Stopwatch.Frequency;
            }
        }

        public void Dispose() => _scan.Dispose();

        private static double Quarter(double offset, ref double origin)
        {
            double quarter = Math.Floor((offset * 4) + 0.5) / 4;
            if (quarter >= 1)
            {
                quarter -= 1;
                origin += 1;
            }

            return quarter;
        }

        private static void Bounds(PathView outline, in Matrix local, out double minX, out double minY, out double maxX, out double maxY)
        {
            double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
            foreach (PathPoint point in outline.Points)
            {
                x0 = Math.Min(x0, point.X);
                y0 = Math.Min(y0, point.Y);
                x1 = Math.Max(x1, point.X);
                y1 = Math.Max(y1, point.Y);
            }

            PathPoint a = local.Transform(x0, y0), b = local.Transform(x1, y0), c = local.Transform(x1, y1), d = local.Transform(x0, y1);
            minX = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
            minY = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
            maxX = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
            maxY = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        }

        /// <summary>The rasterizer's flattening (<c>SoftwareRasterizer.AddPath</c>): lines, and curves cut into chords within 0.1 pixel.</summary>
        private void AddPath(PathView path, in Matrix m, int width, int height)
        {
            ReadOnlySpan<PathPoint> points = path.Points;
            PathPoint start = default, current = default;
            bool open = false;
            int p = 0;
            foreach (PathVerb verb in path.Verbs)
            {
                switch (verb)
                {
                    case PathVerb.MoveTo:
                        if (open)
                        {
                            _scan.AddLine(current.X, current.Y, start.X, start.Y);
                        }

                        start = current = m.Transform(points[p++]);
                        open = true;
                        break;
                    case PathVerb.LineTo:
                        PathPoint end = m.Transform(points[p++]);
                        _scan.AddLine(current.X, current.Y, end.X, end.Y);
                        current = end;
                        break;
                    case PathVerb.QuadTo:
                        {
                            PathPoint p1 = m.Transform(points[p]), p2 = m.Transform(points[p + 1]);
                            p += 2;
                            double d = Length(current.X - (2 * p1.X) + p2.X, current.Y - (2 * p1.Y) + p2.Y);
                            int n = Outside(current, p1, p2, p2, width, height) ? 1 : Segments(d / (4 * Tolerance));
                            PathPoint previous = current;
                            for (int i = 1; i <= n; i++)
                            {
                                double t = (double)i / n, u = 1 - t;
                                PathPoint next = i == n ? p2 : new PathPoint((u * u * current.X) + (2 * u * t * p1.X) + (t * t * p2.X), (u * u * current.Y) + (2 * u * t * p1.Y) + (t * t * p2.Y));
                                _scan.AddLine(previous.X, previous.Y, next.X, next.Y);
                                previous = next;
                            }

                            current = p2;
                            break;
                        }

                    case PathVerb.CubicTo:
                        {
                            PathPoint p1 = m.Transform(points[p]), p2 = m.Transform(points[p + 1]), p3 = m.Transform(points[p + 2]);
                            p += 3;
                            double d = Math.Max(Length(current.X - (2 * p1.X) + p2.X, current.Y - (2 * p1.Y) + p2.Y), Length(p1.X - (2 * p2.X) + p3.X, p1.Y - (2 * p2.Y) + p3.Y));
                            int n = Outside(current, p1, p2, p3, width, height) ? 1 : Segments(3 * d / (4 * Tolerance));
                            PathPoint previous = current;
                            for (int i = 1; i <= n; i++)
                            {
                                double t = (double)i / n, u = 1 - t;
                                double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, e = t * t * t;
                                PathPoint next = i == n ? p3 : new PathPoint((a * current.X) + (b * p1.X) + (c * p2.X) + (e * p3.X), (a * current.Y) + (b * p1.Y) + (c * p2.Y) + (e * p3.Y));
                                _scan.AddLine(previous.X, previous.Y, next.X, next.Y);
                                previous = next;
                            }

                            current = p3;
                            break;
                        }

                    case PathVerb.Close:
                        _scan.AddLine(current.X, current.Y, start.X, start.Y);
                        current = start;
                        break;
                }
            }

            if (open)
            {
                _scan.AddLine(current.X, current.Y, start.X, start.Y);
            }
        }

        private static int Segments(double squared) =>
            double.IsFinite(squared) ? (int)Math.Clamp(Math.Ceiling(Math.Sqrt(squared)), 1, 1000) : 1000;

        private static double Length(double x, double y) => Math.Sqrt((x * x) + (y * y));

        private static bool Outside(PathPoint p0, PathPoint p1, PathPoint p2, PathPoint p3, int width, int height) =>
            (p0.X <= 0 && p1.X <= 0 && p2.X <= 0 && p3.X <= 0)
            || (p0.X >= width && p1.X >= width && p2.X >= width && p3.X >= width)
            || (p0.Y <= 0 && p1.Y <= 0 && p2.Y <= 0 && p3.Y <= 0)
            || (p0.Y >= height && p1.Y >= height && p2.Y >= height && p3.Y >= height);

        private struct CountSink : ICoverageSink
        {
            public long Spans;

            public void Span(int row, int x, int count, int coverage) => Spans += coverage > 0 ? 1 : 0;
        }
    }

    /// <summary>Records, per image a viewport's tiles reach, its device size, the reduction the viewer would decode it at and how many tiles draw it.</summary>
    private sealed class ImageProbe(PdfDocument document) : TransformProbe
    {
        public Dictionary<DisplayImage, Seen> Images { get; } = new(ReferenceEqualityComparer.Instance);

        public void Begin(in Matrix device) => BeginTransform(device);

        public override void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
        {
            Matrix m = ToDevice;
            PathPoint a = m.Transform(0, 0), b = m.Transform(1, 0), c = m.Transform(1, 1), d = m.Transform(0, 1);
            if (Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)) < 0 || Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)) > TileSize
                || Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)) < 0 || Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)) > TileSize)
            {
                return; // Outside this tile (a group's content is replayed whole).
            }

            double drawnWidth = Math.Sqrt((m.A * m.A) + (m.B * m.B));
            double drawnHeight = Math.Sqrt((m.C * m.C) + (m.D * m.D));
            if (!Images.TryGetValue(image, out Seen? seen))
            {
                PdfColorConverter converter = document.GetColorConverter(image.ColorSpace, default(PixelModel).Convert(conversion), defaultColorSpaces);
                seen = new Seen
                {
                    Source = ImageOrigin(image) + (image.SoftMask is not null ? ", soft mask" : "") + (converter.MaxImageReduction < Graphics.Colors.ImageReductions.Any ? ", curved conversion" : ""),
                    SourceWidth = image.Geometry.Width,
                    SourceHeight = image.Geometry.Height,
                    Space = image.ColorSpace.GetType().Name.Replace("Pdf", "", StringComparison.Ordinal).Replace("ColorSpace", "", StringComparison.Ordinal),
                    DrawnWidth = drawnWidth,
                    DrawnHeight = drawnHeight,
                    Reduction = image.GetReduction(m, RenderOptions.DefaultImageSamplesPerPixel, converter),
                };
                Images.Add(image, seen);
            }

            seen.Tiles++;
        }

        public sealed class Seen
        {
            public string Source { get; init; } = "";
            public int SourceWidth { get; init; }
            public int SourceHeight { get; init; }
            public string Space { get; init; } = "";
            public double DrawnWidth { get; init; }
            public double DrawnHeight { get; init; }
            public int Reduction { get; init; }
            public int Tiles { get; set; }
        }
    }
}

/// <summary>
/// The software rasterizer drawing a tile as <c>SoftwareTileBackend</c> does (scaled image decode at k = 2, converted images shared,
/// quantized glyphs); its staged draw runs the same backend through a <see cref="StageTimer"/>, reached through reflection.
/// </summary>
internal sealed class SoftwarePageTiles : IPageTiles
{
    private static readonly FieldInfo BackendField = typeof(SoftwareRasterizer).GetField("_backend", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private readonly DisplayList _list;
    private readonly Bitmap _tile = new(HugeVectorTiles.TileSize, HugeVectorTiles.TileSize);
    private readonly object _backend;
    private readonly MethodInfo _begin;
    private readonly MethodInfo _finishPreview;
    private readonly MethodInfo _finishColorFilter;
    private readonly MethodInfo _end;
    private long _hits;
    private long _misses;

    public SoftwarePageTiles(DisplayList list)
    {
        _list = list;
        _backend = BackendField.GetValue(Rasterizer)!;
        Type type = _backend.GetType();
        _begin = type.GetMethod("Begin")!;
        _finishPreview = type.GetMethod("FinishPreview")!;
        _finishColorFilter = type.GetMethod("FinishColorFilter")!;
        _end = type.GetMethod("End")!;
    }

    public SoftwareRasterizer Rasterizer { get; } = new() { ScaledImageDecode = true, ImageSamplesPerPixel = RenderOptions.DefaultImageSamplesPerPixel, ShareConvertedImages = true };

    public string Name => "software";

    public bool HasStages => true;

    public void Render(in Matrix tileTransform)
    {
        _tile.Pixels.Fill(255);
        Rasterizer.Render(_list, _tile, tileTransform);
    }

    public void RenderStaged(in Matrix tileTransform, StageTimer timer)
    {
        _tile.Pixels.Fill(255);
        _backend.GetType().GetProperty("GlyphPositioning")!.SetValue(_backend, Rasterizer.GlyphPositioning);
        _begin.Invoke(_backend, [_list.Document, _tile, tileTransform, _tile.Width, _tile.Height, false, AntiAliasing.All, Rasterizer.ImageSamplesPerPixel, ColorFilter.None, CancellationToken.None]);
        try
        {
            timer.Attach((IRenderingBackend)_backend);
            _list.Replay(timer, TextImagePages.Region(tileTransform));
            _finishPreview.Invoke(_backend, null);
            _finishColorFilter.Invoke(_backend, null);
        }
        finally
        {
            _end.Invoke(_backend, null);
        }
    }

    public string TakeCounters()
    {
        PdfCacheStatistics statistics = Rasterizer.GlyphCacheStatistics;
        string text = string.Create(CultureInfo.InvariantCulture, $"glyphs {statistics.Hits - _hits:N0} hits, {statistics.Misses - _misses:N0} misses, {statistics.Bytes / 1024:N0} KiB kept");
        _hits = statistics.Hits;
        _misses = statistics.Misses;
        return text;
    }

    public void Dispose()
    {
        Rasterizer.Dispose();
        _tile.Dispose();
    }
}

/// <summary>The Skia backend drawing a tile onto a raster canvas, cleared to white, as <c>SkiaTileBackend</c> configures it.</summary>
internal sealed class SkiaPageTiles : IPageTiles
{
    private static readonly FieldInfo ReplayerField = typeof(skia::Broadside.Rendering.Skia.SkiaBackend).GetField("_replayer", BindingFlags.NonPublic | BindingFlags.Instance)!;
    private readonly DisplayList _list;
    private readonly skia::Broadside.Rendering.Skia.SkiaBackend _backend = new() { ScaledImageDecode = true, ShareConvertedImages = true };
    private readonly SkiaSharp.SKBitmap _bitmap = new(HugeVectorTiles.TileSize, HugeVectorTiles.TileSize, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
    private readonly SkiaSharp.SKCanvas _canvas;
    private readonly object _replayer;
    private readonly MethodInfo _begin;
    private readonly MethodInfo _end;
    private int _images;
    private long _pixels;

    public SkiaPageTiles(DisplayList list)
    {
        _list = list;
        _canvas = new SkiaSharp.SKCanvas(_bitmap);
        _replayer = ReplayerField.GetValue(_backend)!;
        _begin = _replayer.GetType().GetMethod("Begin")!;
        _end = _replayer.GetType().GetMethod("End")!;
    }

    public string Name => "skia";

    public bool HasStages => true;

    public void Render(in Matrix tileTransform)
    {
        _canvas.Clear(SkiaSharp.SKColors.White);
        _backend.Render(_list, _canvas, tileTransform);
    }

    public void RenderStaged(in Matrix tileTransform, StageTimer timer)
    {
        _canvas.Clear(SkiaSharp.SKColors.White);
        int save = _canvas.Save();
        Type type = _replayer.GetType();
        type.GetProperty("ForceOutlines")!.SetValue(_replayer, false);
        type.GetProperty("ImageSamplesPerPixel")!.SetValue(_replayer, _backend.ImageSamplesPerPixel);
        _begin.Invoke(_replayer, [_list.Document, _canvas, tileTransform]);
        try
        {
            timer.Attach((IRenderingBackend)_replayer);
            _list.Replay(timer, TextImagePages.Region(tileTransform));
        }
        finally
        {
            _end.Invoke(_replayer, null);
            _canvas.RestoreToCount(save);
        }
    }

    public string TakeCounters()
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"images {_backend.ImagesCreated - _images} converted, {(_backend.ImagePixelsConverted - _pixels) / 1e6:0.00} MP");
        _images = _backend.ImagesCreated;
        _pixels = _backend.ImagePixelsConverted;
        return text;
    }

    public void Dispose()
    {
        _canvas.Dispose();
        _bitmap.Dispose();
        _backend.Dispose();
    }
}

/// <summary>
/// The WebGL backend's CPU side on the desktop: its recorder tessellating each tile into the vertex buffer the GPU would draw (no GPU,
/// no browser). Images, image masks, groups and soft masks are counted but skipped, since their texture uploads need the browser.
/// </summary>
internal sealed class WebGLPageTiles : IPageTiles
{
    private readonly DisplayList _list;
    private readonly webgl::Broadside.Rendering.WebGL.CommandList _commands = new();
    private readonly webgl::Broadside.Rendering.WebGL.Recorder _recorder;
    private readonly CancellationTokenSource _stop = new();
    private readonly StageTimer _skipper = new() { SkipImages = true };
    private long _vertices;
    private int _tiles;
    private int _fallbacks;

    public WebGLPageTiles(DisplayList list)
    {
        _list = list;
        _recorder = new webgl::Broadside.Rendering.WebGL.Recorder(_commands, []);
    }

    public string Name => "webgl (CPU)";

    public bool HasStages => true;

    public void Render(in Matrix tileTransform) => RenderStaged(tileTransform, _skipper);

    public void RenderStaged(in Matrix tileTransform, StageTimer timer)
    {
        timer.SkipImages = true;
        _recorder.Reset(_list.Document, tileTransform, HugeVectorTiles.TileSize, HugeVectorTiles.TileSize, _stop);
        timer.Attach(_recorder);
        _list.Replay(timer, TextImagePages.Region(tileTransform));
        _vertices += _commands.VertexCount;
        _tiles++;
        _fallbacks += _recorder.Fallback is null ? 0 : 1;
    }

    public string TakeCounters()
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"{_vertices / Math.Max(1, _tiles):N0} vertices per tile ({_vertices / Math.Max(1, _tiles) * 16 / 1048576.0:0.00} MiB), {_fallbacks} fallback tiles");
        _vertices = 0;
        _tiles = 0;
        _fallbacks = 0;
        return text;
    }

    public void Dispose() => _stop.Dispose();
}
