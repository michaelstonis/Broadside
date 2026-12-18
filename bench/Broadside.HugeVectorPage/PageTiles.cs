using System.Diagnostics;
using System.Globalization;
using Broadside.Graphics;
using Broadside.Rendering;

namespace Broadside.Benchmarks;

/// <summary>
/// One backend drawing 256-pixel tiles of a cached display list, for the text- and image-heavy page profile
/// (docs/benchmarks/text-and-image-pages.md). Public API only, so the CoreGraphics benchmark app can link this file.
/// </summary>
internal interface IPageTiles : IDisposable
{
    /// <summary>Gets the backend's name, as the tables print it.</summary>
    string Name { get; }

    /// <summary>Gets a value indicating whether <see cref="RenderStaged"/> times the paints by kind.</summary>
    bool HasStages { get; }

    /// <summary>Clears the tile and draws the list under <paramref name="tileTransform"/>, as the viewer's tile backend draws it.</summary>
    void Render(in Matrix tileTransform);

    /// <summary>Draws the tile as <see cref="Render"/> does, with every paint handed to the backend through <paramref name="timer"/>.</summary>
    void RenderStaged(in Matrix tileTransform, StageTimer timer);

    /// <summary>Returns the backend's own counters (glyph cache, converted images), reset after each call.</summary>
    string TakeCounters();
}

/// <summary>A page of a document: <c>path#index</c>, the index from 0.</summary>
internal readonly record struct PageSpec(string Path, int Index)
{
    public static PageSpec Parse(string text)
    {
        int hash = text.LastIndexOf('#');
        return hash > 0 && int.TryParse(text.AsSpan(hash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            ? new PageSpec(text[..hash], index)
            : new PageSpec(text, 0);
    }

    public override string ToString() => $"{System.IO.Path.GetFileName(Path)}#{Index}";
}

/// <summary>The kinds of paint a <see cref="StageTimer"/> times apart.</summary>
internal enum Stage
{
    Text,
    Images,
    Paths,
    Clips,
    Shadings,
    Patterns,
    Groups,
    State,
}

/// <summary>
/// Forwards every call of a display-list replay to the backend's own <see cref="IRenderingBackend"/> and adds the time each takes to
/// its kind: glyph runs, images and image masks, path fills and strokes, clips, shadings, tiling patterns, transparency groups and
/// soft masks (their content included), and state changes. Two timestamps per call; allocates nothing.
/// </summary>
internal sealed class StageTimer : IRenderingBackend
{
    public static readonly int Count = Enum.GetValues<Stage>().Length;

    private IRenderingBackend _inner = null!;

    public long[] Ticks { get; } = new long[Count];

    public long[] Calls { get; } = new long[Count];

    /// <summary>
    /// Gets or sets a value indicating whether images, image masks, transparency groups and soft masks are counted but not handed
    /// on: for the WebGL recorder on the desktop, whose texture uploads (and group fallbacks) need the browser.
    /// </summary>
    public bool SkipImages { get; set; }

    public void Attach(IRenderingBackend inner) => _inner = inner;

    public void Reset()
    {
        Array.Clear(Ticks);
        Array.Clear(Calls);
    }

    public double Milliseconds(Stage stage) => Ticks[(int)stage] * 1000.0 / Stopwatch.Frequency;

    private void Add(Stage stage, long start)
    {
        Ticks[(int)stage] += Stopwatch.GetTimestamp() - start;
        Calls[(int)stage]++;
    }

    public void DrawGlyphs(in GlyphRun run)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.DrawGlyphs(run);
        Add(Stage.Text, start);
    }

    public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
    {
        if (SkipImages)
        {
            Calls[(int)Stage.Images]++;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        _inner.DrawImage(image, defaultColorSpaces, conversion);
        Add(Stage.Images, start);
    }

    public void FillImageMask(DisplayImageMask mask, in DisplayColor color)
    {
        if (SkipImages)
        {
            Calls[(int)Stage.Images]++;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        _inner.FillImageMask(mask, color);
        Add(Stage.Images, start);
    }

    public void FillPath(PathView path, FillRule rule, in DisplayColor color)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.FillPath(path, rule, color);
        Add(Stage.Paths, start);
    }

    public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.StrokePath(path, style, color);
        Add(Stage.Paths, start);
    }

    public void IntersectClip(PathView path, FillRule rule)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.IntersectClip(path, rule);
        Add(Stage.Clips, start);
    }

    public void DrawShading(in DisplayShading shading)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.DrawShading(shading);
        Add(Stage.Shadings, start);
    }

    public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.FillPathWithShading(path, rule, shading);
        Add(Stage.Shadings, start);
    }

    public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.StrokePathWithShading(path, style, shading);
        Add(Stage.Shadings, start);
    }

    public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.FillPathWithTilingPattern(path, rule, pattern);
        Add(Stage.Patterns, start);
    }

    public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.StrokePathWithTilingPattern(path, style, pattern);
        Add(Stage.Patterns, start);
    }

    public void DrawGroup(in DisplayGroup group)
    {
        if (SkipImages)
        {
            Calls[(int)Stage.Groups]++;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        _inner.DrawGroup(group);
        Add(Stage.Groups, start);
    }

    public void SetSoftMask(in DisplaySoftMask mask)
    {
        if (SkipImages)
        {
            Calls[(int)Stage.Groups]++;
            return;
        }

        long start = Stopwatch.GetTimestamp();
        _inner.SetSoftMask(mask);
        Add(Stage.Groups, start);
    }

    public void SaveState()
    {
        long start = Stopwatch.GetTimestamp();
        _inner.SaveState();
        Add(Stage.State, start);
    }

    public void RestoreState()
    {
        long start = Stopwatch.GetTimestamp();
        _inner.RestoreState();
        Add(Stage.State, start);
    }

    public void SetTransform(in Matrix transform)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.SetTransform(transform);
        Add(Stage.State, start);
    }

    public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.SetCompositing(strokeAlpha, fillAlpha, blendMode);
        Add(Stage.State, start);
    }

    public void BeginAnnotation(in DisplayAnnotation annotation)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.BeginAnnotation(annotation);
        Add(Stage.State, start);
    }

    public void EndAnnotation()
    {
        long start = Stopwatch.GetTimestamp();
        _inner.EndAnnotation();
        Add(Stage.State, start);
    }

    public void SetDeviceParameters(in DisplayDeviceParameters parameters)
    {
        long start = Stopwatch.GetTimestamp();
        _inner.SetDeviceParameters(parameters);
        Add(Stage.State, start);
    }
}

/// <summary>
/// The tile measurements of one page with one backend, at the zoom levels of the huge-vector-page harness (<see cref="HugeVectorTiles"/>):
/// the first viewport of a freshly opened document, the first viewport after zooming in from the previous level, and a redraw.
/// </summary>
internal static class PageTileRun
{
    /// <summary>The paint kinds printed in the stage columns, in order.</summary>
    public static readonly Stage[] Printed = [Stage.Text, Stage.Images, Stage.Paths, Stage.Shadings, Stage.Groups];

    /// <summary>Gets or sets the options every document of the tile runs is opened with (<c>--image-cache-mib</c> changes its image budget).</summary>
    public static PdfOptions Options { get; set; } = new();

    /// <summary>
    /// Prints one table for <paramref name="spec"/> with the backend <paramref name="create"/> makes for a display list. Every run opens
    /// the document again, so the "open" and "zoom-in" columns start with empty document caches (decoded images, converters, fonts).
    /// </summary>
    public static void Run(TextWriter output, PageSpec spec, int runs, Func<DisplayList, IPageTiles> create)
    {
        byte[] bytes = File.ReadAllBytes(spec.Path);
        string name;
        (string Name, double Scale)[] zooms;
        using (PdfDocument probe = PdfDocument.Open(bytes, Options))
        {
            zooms = HugeVectorTiles.Zooms(probe.Pages[spec.Index]);
            using IPageTiles named = create(probe.Pages[spec.Index].CreateDisplayList());
            name = named.Name;
        }

        int count = zooms.Length;
        var open = new List<double>[count];
        double[][] openStages = [.. Enumerable.Range(0, count).Select(_ => new double[StageTimer.Count])];
        var zoomIn = new List<double>[count];
        var zoomAllocated = new long[count];
        string[] zoomCounters = new string[count];
        for (int z = 0; z < count; z++)
        {
            open[z] = [];
            zoomIn[z] = [];
        }

        var timer = new StageTimer();
        for (int run = 0; run < runs; run++)
        {
            // Open: a fresh document and backend for each zoom level, the first viewport timed stage by stage.
            for (int z = 0; z < count; z++)
            {
                using PdfDocument document = PdfDocument.Open(bytes, Options);
                PdfPage page = document.Pages[spec.Index];
                DisplayList list = page.CreateDisplayList();
                using IPageTiles tiles = create(list);
                tiles.TakeCounters();
                timer.Reset();
                open[z].Add(Viewport(page, zooms[z].Scale, (in Matrix t) => tiles.RenderStaged(t, timer), out _));
                for (int s = 0; s < StageTimer.Count; s++)
                {
                    openStages[z][s] += timer.Milliseconds((Stage)s) / runs;
                }
            }

            // Zoom-in: one document and backend, every level in turn from the placeholder to 16x, as a reader zooms in.
            using (PdfDocument document = PdfDocument.Open(bytes, Options))
            {
                PdfPage page = document.Pages[spec.Index];
                DisplayList list = page.CreateDisplayList();
                using IPageTiles tiles = create(list);
                tiles.TakeCounters();
                for (int z = 0; z < count; z++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    zoomIn[z].Add(Viewport(page, zooms[z].Scale, tiles.Render, out _));
                    zoomAllocated[z] = GC.GetAllocatedBytesForCurrentThread() - before;
                    zoomCounters[z] = tiles.TakeCounters();
                }
            }
        }

        // Redraw: the same viewport again with everything cached, plain and stage by stage.
        var rows = new List<string>();
        using (PdfDocument document = PdfDocument.Open(bytes, Options))
        {
            PdfPage page = document.Pages[spec.Index];
            DisplayList list = page.CreateDisplayList();
            using IPageTiles tiles = create(list);
            for (int z = 0; z < count; z++)
            {
                (string zoom, double scale) = zooms[z];
                Viewport(page, scale, tiles.Render, out _);
                double[] perTile = [];
                long allocated = 0;
                double warm = HugeVectorTiles.Median(runs, () =>
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    Viewport(page, scale, tiles.Render, out perTile);
                    allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                });
                timer.Reset();
                for (int run = 0; run < runs; run++)
                {
                    Viewport(page, scale, (in Matrix t) => tiles.RenderStaged(t, timer), out _);
                }

                string stages = tiles.HasStages
                    ? string.Join(" / ", Printed.Select(s => (timer.Milliseconds(s) / runs).ToString("0.0", CultureInfo.InvariantCulture)))
                    : "-";
                string openSplit = tiles.HasStages
                    ? string.Join(" / ", Printed.Select(s => openStages[z][(int)s].ToString("0.0", CultureInfo.InvariantCulture)))
                    : "-";
                int tileCount = HugeVectorTiles.VisibleTiles(HugeVectorTiles.PageSize(page, scale)).Count;
                rows.Add(string.Create(CultureInfo.InvariantCulture,
                    $"| {spec} | {name} | {zoom} | {tileCount} | {Median(open[z]):0} | {openSplit} | {Median(zoomIn[z]):0} | {zoomAllocated[z] / 1048576.0:0.0} | {warm:0.0} | {perTile.Average():0.00} / {perTile.Max():0.00} | {stages} | {allocated / 1024.0:0} | {zoomCounters[z]} |"));
            }
        }

        foreach (string row in rows)
        {
            output.WriteLine(row);
        }
    }

    /// <summary>The header of the rows <see cref="Run"/> prints.</summary>
    public static void WriteHeader(TextWriter output)
    {
        output.WriteLine("| Page | Backend | Zoom | Tiles | Open: viewport (ms) | Open: text / images / paths / shadings / groups (ms) | Zoom-in: viewport (ms) | Zoom-in: allocated (MiB) | Redraw: viewport (ms) | Redraw: per tile mean / max (ms) | Redraw: text / images / paths / shadings / groups (ms) | Redraw: allocated (KiB) | Zoom-in counters |");
        output.WriteLine("|---|---|---|---:|---:|---|---:|---:|---:|---|---|---:|---|");
    }

    /// <summary>A tile draw.</summary>
    public delegate void TileDraw(in Matrix tileTransform);

    /// <summary>Draws every visible tile of the viewport at <paramref name="scale"/>; returns the total and each tile's time in ms.</summary>
    public static double Viewport(PdfPage page, double scale, TileDraw draw, out double[] perTile)
    {
        Matrix device = HugeVectorTiles.PageDevice(page, scale);
        List<(int Column, int Row)> tiles = HugeVectorTiles.VisibleTiles(HugeVectorTiles.PageSize(page, scale));
        perTile = new double[tiles.Count];
        long begin = Stopwatch.GetTimestamp();
        for (int t = 0; t < tiles.Count; t++)
        {
            long start = Stopwatch.GetTimestamp();
            draw(HugeVectorTiles.TileTransform(device, tiles[t]));
            perTile[t] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        return Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
    }

    private static double Median(List<double> values)
    {
        double[] sorted = [.. values.Order()];
        return sorted[sorted.Length / 2];
    }
}
