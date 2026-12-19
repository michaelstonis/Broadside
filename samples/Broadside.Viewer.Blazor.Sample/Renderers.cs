using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.WebGL;

namespace Broadside.Viewer.Blazor.Sample;

/// <summary>
/// The demo's renderer choice (View panel): the software rasterizer (default) or WebGL 2 (#353). The demo's sessions use
/// <see cref="DemoTileBackend"/>, which asks this class per tile, so switching redraws the open document without reopening it.
/// </summary>
[SupportedOSPlatform("browser")]
public static class Renderers
{
    /// <summary>Gets a value indicating whether tiles are drawn with WebGL.</summary>
    public static bool UseWebGL { get; private set; }

    /// <summary>Gets the GPU the WebGL context reports, or why WebGL is not used.</summary>
    public static string Status =>
        UseWebGL ? WebGLBackend.Description ?? "WebGL 2" : WebGLBackend.IsAvailable ? "Software rasterizer (WebGL 2 available)" : "Software rasterizer";

    /// <summary>Selects the renderer; false when WebGL was asked for and is not available.</summary>
    public static async Task<bool> SetAsync(bool webgl)
    {
        if (webgl && !await WebGLTileBackend.InitializeAsync().ConfigureAwait(true))
        {
            UseWebGL = false;
            return false;
        }

        UseWebGL = webgl;
        RenderStats.Reset();
        return true;
    }
}

/// <summary>The demo's tile backend: draws each tile with the backend <see cref="Renderers"/> selects, and times it.</summary>
[SupportedOSPlatform("browser")]
public sealed class DemoTileBackend : ITileBackend
{
    // Both decode images as the demo's options say (?k= and ?scaled=0; at the resolution they are drawn at, by default).
    private readonly SoftwareTileBackend _software = new(Demo.Options.ScaledImageDecode, Demo.Options.ImageSamplesPerPixel);
    private WebGLTileBackend? _webgl;

    private WebGLTileBackend WebGL => _webgl ??= new WebGLTileBackend(Demo.Options.ScaledImageDecode, Demo.Options.ImageSamplesPerPixel);

    /// <inheritdoc />
    public ValueTask PrefetchImagesAsync(DisplayList list, in Matrix deviceTransform, int width, int height, CancellationToken cancellationToken)
    {
        bool gpu = Renderers.UseWebGL && WebGLTileBackend.IsAvailable;
        ITileBackend backend = gpu ? WebGL : _software;
        return backend.PrefetchImagesAsync(list, deviceTransform, width, height, cancellationToken);
    }

    /// <inheritdoc />
    public ITileRender Begin(DisplayList list, Bitmap target, in Matrix deviceTransform, CancellationToken cancellationToken)
    {
        bool gpu = Renderers.UseWebGL && WebGLTileBackend.IsAvailable;
        ITileBackend backend = gpu ? WebGL : _software;
        long start = Stopwatch.GetTimestamp();
        ITileRender render = backend.Begin(list, target, deviceTransform, cancellationToken);
        return new Timed(render, gpu ? _webgl : null, Stopwatch.GetElapsedTime(start));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _software.Dispose();
        _webgl?.Dispose();
    }

    private sealed class Timed(ITileRender render, WebGLTileBackend? webgl, TimeSpan spent) : ITileRender
    {
        private TimeSpan _spent = spent;

        public bool RenderSlice(TimeSpan budget)
        {
            long start = Stopwatch.GetTimestamp();
            bool done = render.RenderSlice(budget);
            _spent += Stopwatch.GetElapsedTime(start);
            if (done)
            {
                string? fallback = null;
                if (webgl is not null)
                {
                    // Any diagnostic means the software rasterizer drew the tile or part of it (a group).
                    foreach (Diagnostics.Diagnostic diagnostic in webgl.Diagnostics)
                    {
                        fallback = diagnostic.Code;
                    }
                }

                RenderStats.RecordTile(_spent.TotalMilliseconds, fallback);
            }

            return done;
        }

        public void ReadBack() => render.ReadBack();

        public void Dispose() => render.Dispose();
    }
}

/// <summary>Tile render times, fallbacks and the time to the first sharp page, for the View panel and the browser benchmarks.</summary>
[SupportedOSPlatform("browser")]
public static partial class RenderStats
{
    private static readonly List<double> Tiles = [];
    private static readonly Dictionary<string, int> Fallbacks = new(StringComparer.Ordinal);
    private static long _opened = Stopwatch.GetTimestamp();
    private static double _firstSharp = -1;
    private static double _lastVisible = -1;

    /// <summary>Gets the number of tiles drawn since the last reset.</summary>
    public static int TileCount => Tiles.Count;

    /// <summary>Gets the mean tile render time, in milliseconds.</summary>
    public static double MeanTile => Tiles.Count == 0 ? 0 : Tiles.Average();

    /// <summary>Gets the time from opening to the first sharp page, in milliseconds (-1 while not reached).</summary>
    public static double FirstSharp => _firstSharp >= 0 ? _firstSharp : _lastVisible;

    /// <summary>Gets the number of tiles the software rasterizer drew, whole or in part (a transparency group), because WebGL could not.</summary>
    public static int FallbackTiles => Fallbacks.Values.Sum();

    public static void Reset()
    {
        Tiles.Clear();
        Fallbacks.Clear();
    }

    /// <summary>Starts timing an open: the first sharp page is measured from here.</summary>
    public static void MarkOpen()
    {
        _opened = Stopwatch.GetTimestamp();
        _firstSharp = -1;
        _lastVisible = -1;
        Reset();
    }

    public static void RecordTile(double milliseconds, string? fallback)
    {
        Tiles.Add(milliseconds);
        if (fallback is not null)
        {
            Fallbacks[fallback] = Fallbacks.GetValueOrDefault(fallback) + 1;
        }
    }

    /// <summary>
    /// The viewer's tile observer: the scheduler starts a near or ahead tile only once every visible tile is resident, so the first
    /// such start (or the last visible tile, when nothing else is wanted) is the first sharp page.
    /// </summary>
    public static void Observe(TileSchedulerEvent e)
    {
        if (_firstSharp >= 0)
        {
            return;
        }

        double now = Stopwatch.GetElapsedTime(_opened).TotalMilliseconds;
        if (e.Kind == TileEventKind.Presented && e.Priority == TilePriority.Visible && !e.IsPlaceholder)
        {
            _lastVisible = now;
        }
        else if (e.Kind == TileEventKind.Started && e.Priority != TilePriority.Visible && _lastVisible >= 0)
        {
            _firstSharp = _lastVisible;
        }
    }

    /// <summary>The statistics as JSON (for the browser benchmarks).</summary>
    [JSExport]
    public static string Snapshot()
    {
        double[] sorted = [.. Tiles];
        Array.Sort(sorted);
        var json = new StringBuilder();
        json.Append(CultureInfo.InvariantCulture, $"{{\"renderer\":\"{(Renderers.UseWebGL ? "webgl" : "software")}\",\"tiles\":{sorted.Length}");
        json.Append(CultureInfo.InvariantCulture, $",\"meanTile\":{(sorted.Length == 0 ? 0 : sorted.Average()):0.###}");
        json.Append(CultureInfo.InvariantCulture, $",\"p95Tile\":{Percentile(sorted, 0.95):0.###},\"maxTile\":{(sorted.Length == 0 ? 0 : sorted[^1]):0.###}");
        json.Append(CultureInfo.InvariantCulture, $",\"firstSharp\":{FirstSharp:0.###},\"fallbackTiles\":{FallbackTiles}");
        json.Append(CultureInfo.InvariantCulture, $",\"managedBytes\":{GC.GetTotalMemory(false)},\"textureBytes\":{WebGLBackend.TextureBytes}");
        json.Append(",\"fallbacks\":{");
        json.AppendJoin(',', Fallbacks.Select(static pair => $"\"{pair.Key}\":{pair.Value.ToString(CultureInfo.InvariantCulture)}"));
        json.Append(CultureInfo.InvariantCulture, $"}},\"gpu\":\"{(WebGLBackend.Description ?? "").Replace("\"", "'", StringComparison.Ordinal)}\"}}");
        return json.ToString();
    }

    [JSExport]
    public static void ResetStatistics() => Reset();

    /// <summary>Selects the renderer and redraws the open document (for the browser benchmarks).</summary>
    [JSExport]
    public static async Task<bool> UseRendererAsync(bool webgl)
    {
        bool ok = await Renderers.SetAsync(webgl).ConfigureAwait(true);
        if (Demo.Current is { } demo)
        {
            await demo.ApplyRendererAsync().ConfigureAwait(true);
        }

        return ok;
    }

    /// <summary>
    /// Renders the first page of a document with the WebGL backend at 72 DPI under a nested content limit
    /// (<see cref="RenderOptions.MaxNestedContentLength"/>), then without one; returns "the document's diagnostic codes after the first
    /// render;base64 PNG of the first;base64 PNG of the second", or "unavailable" without WebGL 2 (issue #956).
    /// </summary>
    [JSExport]
    public static async Task<string> RenderWithNestedLimitAsync(string address, double limit)
    {
        using var http = new HttpClient();
        byte[] bytes = await http.GetByteArrayAsync(new Uri(address)).ConfigureAwait(true);
        if (!await WebGLBackend.InitializeAsync().ConfigureAwait(true))
        {
            return "unavailable";
        }

        using PdfDocument document = await PdfDocument.OpenAsync(bytes).ConfigureAwait(true);
        using var renderer = new WebGLBackend();
        using Bitmap bounded = renderer.Render(document.Pages[0], new RenderOptions().WithMaxNestedContentLength((long)limit));
        string codes = string.Join(',', document.Diagnostics.Select(static d => d.Code));
        using Bitmap all = renderer.Render(document.Pages[0], new RenderOptions());
        return $"{codes};{Png(bounded)};{Png(all)}";

        static string Png(Bitmap bitmap)
        {
            using var png = new MemoryStream();
            bitmap.SavePng(png);
            return Convert.ToBase64String(png.ToArray());
        }
    }

    /// <summary>
    /// Renders one page of a document at <paramref name="dpi"/> with either backend, outside the viewer; returns
    /// "milliseconds;diagnostic codes;base64 PNG" (for pixel agreement and whole-page timings in the browser tests).
    /// </summary>
    [JSExport]
    public static async Task<string> RenderPageAsync(string address, int page, double dpi, bool webgl)
    {
        using var http = new HttpClient();
        byte[] bytes = await http.GetByteArrayAsync(new Uri(address)).ConfigureAwait(true);
        if (webgl)
        {
            await WebGLBackend.InitializeAsync().ConfigureAwait(true);
        }

        using PdfDocument document = await new PdfEngine(new PdfOptions().UseStandard14Fonts()).OpenAsync(bytes).ConfigureAwait(true);
        PdfPage pdfPage = document.Pages[page];
        var options = new RenderOptions { Dpi = dpi };
        pdfPage.CreateDisplayList();
        long start = Stopwatch.GetTimestamp();
        Bitmap bitmap;
        string codes = "";
        if (webgl)
        {
            using var renderer = new WebGLBackend();
            bitmap = renderer.Render(pdfPage, options);
            codes = string.Join(',', renderer.Diagnostics.Select(static d => d.Code));
        }
        else
        {
            using var rasterizer = new SoftwareRasterizer();
            bitmap = rasterizer.Render(pdfPage, options);
        }

        double milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        using (bitmap)
        {
            using var png = new MemoryStream();
            bitmap.SavePng(png);
            return string.Create(CultureInfo.InvariantCulture, $"{milliseconds:0.###};{codes};{Convert.ToBase64String(png.ToArray())}");
        }
    }

    /// <summary>
    /// Builds one page's display list, then renders the 256-pixel tiles a 2560 x 1800 device-pixel viewport (1280 x 900 at a device
    /// pixel ratio of 2) shows at <paramref name="scale"/> pixels per point (0: the page fits the viewport), centered on the page, with either backend, outside the
    /// viewer, twice; returns "build ms;tiles;second pass total ms;mean tile ms;max tile ms;diagnostic codes;first pass total ms"
    /// (docs/benchmarks/huge-vector-page.md: the browser counterpart of bench/Broadside.HugeVectorPage). WebGL reads every tile back.
    /// </summary>
    [JSExport]
    public static async Task<string> RenderTilesAsync(string address, int page, double scale, bool webgl)
    {
        const int tileSize = 256;
        using var http = new HttpClient();
        byte[] bytes = await http.GetByteArrayAsync(new Uri(address)).ConfigureAwait(true);
        if (webgl)
        {
            await WebGLBackend.InitializeAsync().ConfigureAwait(true);
        }

        using PdfDocument document = await new PdfEngine(new PdfOptions().UseStandard14Fonts()).OpenAsync(bytes).ConfigureAwait(true);
        PdfPage pdfPage = document.Pages[page];
        long start = Stopwatch.GetTimestamp();
        DisplayList list = pdfPage.CreateDisplayList();
        double build = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        PdfRectangle crop = pdfPage.CropBox;
        if (scale <= 0)
        {
            scale = Math.Min(2560 / crop.Width, 1800 / crop.Height);
        }

        var device = new Matrix(scale, 0, 0, -scale, -crop.Left * scale, crop.Top * scale);
        double width = crop.Width * scale, height = crop.Height * scale;
        double left = Math.Max(0, (width - 2560) / 2), top = Math.Max(0, (height - 1800) / 2);
        double right = Math.Min(width, left + 2560), bottom = Math.Min(height, top + 1800);
        var tiles = new List<Matrix>();
        for (int row = (int)(top / tileSize); row * tileSize < bottom; row++)
        {
            for (int column = (int)(left / tileSize); column * tileSize < right; column++)
            {
                tiles.Add(device * Matrix.CreateTranslation(-column * tileSize, -row * tileSize));
            }
        }

        using var tile = new Bitmap(tileSize, tileSize);

        // Configured as the viewer's tile backends are (SoftwareTileBackend, WebGLTileBackend): images decoded at the resolution
        // they are drawn at (k = 2), and converted images shared (docs/benchmarks/text-and-image-pages.md).
        using var rasterizer = new SoftwareRasterizer { ScaledImageDecode = true, ShareConvertedImages = true };
        using WebGLBackend? gpu = webgl ? new WebGLBackend { ScaledImageDecode = true } : null;
        double total = 0, max = 0, first = 0;
        string codes = "";
        for (int pass = 0; pass < 2; pass++)
        {
            first = total;
            total = max = 0;
            foreach (Matrix transform in tiles)
            {
                long tileStart = Stopwatch.GetTimestamp();
                if (gpu is not null)
                {
                    gpu.Render(list, tile, transform);
                    codes = string.Join(',', gpu.Diagnostics.Select(static d => d.Code).Distinct());
                }
                else
                {
                    rasterizer.Render(list, tile, transform);
                }

                double milliseconds = Stopwatch.GetElapsedTime(tileStart).TotalMilliseconds;
                total += milliseconds;
                max = Math.Max(max, milliseconds);
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"{build:0.#};{tiles.Count};{total:0.#};{total / tiles.Count:0.##};{max:0.#};{codes};{first:0.#}");
    }

    /// <summary>
    /// Renders one page with WebGL at <paramref name="scale"/>, decoding images at the resolution they are drawn at with
    /// <paramref name="samplesPerPixel"/> samples per device pixel, or at their own with 0 (#428); returns
    /// "texture bytes;diagnostic codes;base64 PNG". Each call is a fresh page, so the texture bytes are this render's.
    /// </summary>
    [JSExport]
    public static async Task<string> RenderPageScaledAsync(string address, int page, double scale, double samplesPerPixel)
    {
        using var http = new HttpClient();
        byte[] bytes = await http.GetByteArrayAsync(new Uri(address)).ConfigureAwait(true);
        await WebGLBackend.InitializeAsync().ConfigureAwait(true);
        using PdfDocument document = await new PdfEngine(new PdfOptions().UseStandard14Fonts()).OpenAsync(bytes).ConfigureAwait(true);
        RenderOptions options = new RenderOptions().WithScale(scale).WithScaledImageDecode(samplesPerPixel >= 1);
        if (samplesPerPixel >= 1)
        {
            options.ImageSamplesPerPixel = samplesPerPixel;
        }

        using var renderer = new WebGLBackend();
        using Bitmap bitmap = renderer.Render(document.Pages[page], options);
        string codes = string.Join(',', renderer.Diagnostics.Select(static d => d.Code));
        using var png = new MemoryStream();
        bitmap.SavePng(png);
        return string.Create(CultureInfo.InvariantCulture, $"{WebGLBackend.TextureBytes};{codes};{Convert.ToBase64String(png.ToArray())}");
    }

    /// <summary>
    /// Renders every page of a document with the software rasterizer at <paramref name="dpi"/>, twice, outside the viewer, and returns
    /// the second pass's time of each page in milliseconds, comma-separated (#363: the browser column of
    /// docs/benchmarks/sample-documents-baseline.md and the sample documents' browser smoke test). The same measurement as
    /// bench/Broadside.SampleTimings: one document, no display-list cache, so the timed pass interprets every page again.
    /// </summary>
    [JSExport]
    public static async Task<string> RenderDocumentPagesAsync(string address, double dpi)
    {
        using var http = new HttpClient();
        byte[] bytes = await http.GetByteArrayAsync(new Uri(address)).ConfigureAwait(true);
        using PdfDocument document = await new PdfEngine(new PdfOptions().UseStandard14Fonts().WithDisplayListCacheBudget(0)).OpenAsync(bytes).ConfigureAwait(true);
        var options = new RenderOptions { Dpi = dpi };
        using var rasterizer = new SoftwareRasterizer();
        int count = document.Pages.Count;
        for (int page = 0; page < count; page++)
        {
            using Bitmap warm = rasterizer.Render(document.Pages[page], options);
            await Task.Yield(); // let the page breathe between renders
        }

        var times = new string[count];
        for (int page = 0; page < count; page++)
        {
            long start = Stopwatch.GetTimestamp();
            using (Bitmap bitmap = rasterizer.Render(document.Pages[page], options))
            {
                times[page] = Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture);
            }

            await Task.Yield();
        }

        return string.Join(',', times);
    }

    /// <summary>
    /// Renders one page twice as the Pages panel draws thumbnails, through a cooperative session with the WebGL backend presenting to a
    /// <see cref="PngSurface"/>; returns "diagnostic codes;base64 PNG;base64 PNG" (#380: the thumbnail had only the paper, and the
    /// render after it read the canvas back into the thumbnail's released bitmap).
    /// </summary>
    [JSExport]
    public static async Task<string> RenderThumbnailsAsync(string address, int page, double dpi)
    {
        using var http = new HttpClient();
        byte[] bytes = await http.GetByteArrayAsync(new Uri(address)).ConfigureAwait(true);
        await WebGLTileBackend.InitializeAsync().ConfigureAwait(true);
        WebGLTileBackend? backend = null;
        ViewerOptions options = new ViewerOptions()
            .WithThreading(ViewerThreading.Cooperative)
            .WithDocumentOptions(new PdfOptions().UseStandard14Fonts())
            .UseBackend(() => backend = new WebGLTileBackend());
        await using DocumentSession session = DocumentSession.Open(bytes, options);
        var first = new PngSurface();
        var second = new PngSurface();
        await session.RenderPageAsync(page, dpi / 72, first).ConfigureAwait(true);
        await session.RenderPageAsync(page, dpi / 72, second).ConfigureAwait(true);
        string codes = string.Join(',', backend?.Diagnostics.Select(static d => d.Code) ?? []);
        return $"{codes};{first.Image?[(first.Image.IndexOf(',', StringComparison.Ordinal) + 1)..]};{second.Image?[(second.Image.IndexOf(',', StringComparison.Ordinal) + 1)..]}";
    }

    private static double Percentile(double[] sorted, double p) =>
        sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
}
