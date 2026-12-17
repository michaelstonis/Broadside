using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Runtime;
using Broadside.Rendering.Android;
using Broadside.TestSupport;
using AndroidBitmap = Android.Graphics.Bitmap;
using AndroidCanvas = Android.Graphics.Canvas;
using Matrix = Broadside.Graphics.Matrix;

namespace Broadside.Rendering.Android.Device;

/// <summary>
/// Renders the corpus files the host names (argument <see cref="DeviceProtocol.FilesArgument"/>) through
/// <see cref="AndroidCanvasBackend"/> at the golden images' 72 DPI, with native glyphs and with forced outlines, and through the
/// <see cref="AndroidPathReference"/> where it can draw the page; writes each render's pixels to the app's external files directory,
/// reports the backend's diagnostics, and measures what a warm replay of each page's display list onto a canvas allocates and how long
/// it takes, in both glyph modes. With <see cref="DeviceProtocol.ScaledArgument"/> it first runs the scaled image decode cases
/// (<see cref="ScaledImageDecodeRun"/>). For <see cref="DeviceProtocol.GuideFile"/> it also runs the rendering guide's sample and writes
/// its render as the <see cref="DeviceProtocol.Guide"/> variant.
/// </summary>
[Instrumentation(Name = DeviceProtocol.Instrumentation, TargetPackage = DeviceProtocol.Package, Label = "Broadside rendering")]
public sealed class RenderInstrumentation : Instrumentation
{
    private string _files = string.Empty;
    private HashSet<string> _uncached = [];
    private int _replays = 20;
    private bool _scaled;

    public RenderInstrumentation(IntPtr handle, JniHandleOwnership transfer)
        : base(handle, transfer)
    {
    }

    public override void OnCreate(Bundle? arguments)
    {
        base.OnCreate(arguments);
        _files = arguments?.GetString(DeviceProtocol.FilesArgument) ?? string.Empty;
        _uncached = [.. (arguments?.GetString(DeviceProtocol.UncachedArgument) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        _scaled = arguments?.GetString(DeviceProtocol.ScaledArgument) == "1";
        if (int.TryParse(arguments?.GetString(DeviceProtocol.ReplaysArgument), NumberStyles.Integer, CultureInfo.InvariantCulture, out int replays) && replays > 0)
        {
            _replays = replays;
        }

        Start();
    }

    public override void OnStart()
    {
        base.OnStart();
        using var results = new Bundle();
        try
        {
            Run(results);
            Finish(Result.Ok, results);
        }
#pragma warning disable CA1031 // Every failure goes back to the host as the error result rather than crashing the process.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            results.PutString(DeviceProtocol.ErrorKey, exception.ToString());
            Finish(Result.Canceled, results);
        }
    }

    private void Run(Bundle results)
    {
        Context context = TargetContext ?? throw new InvalidOperationException("The instrumentation has no target context.");
        string output = Path.Combine(context.GetExternalFilesDir(null)!.AbsolutePath, DeviceProtocol.OutputDirectory);
        Directory.CreateDirectory(output);
        var engine = new PdfEngine(new PdfOptions().UseStandard14Fonts().UsePredefinedCMaps().UseSystemFontResolver(null));
        var options = new RenderOptions { Dpi = RenderOptions.DefaultDpi };
        var outlineOptions = new RenderOptions { Dpi = RenderOptions.DefaultDpi, ForceOutlines = true };
        using var backend = new AndroidCanvasBackend();
        Action probe = () => GC.KeepAlive(new byte[64]);
        results.PutString(DeviceProtocol.AllocationProbeKey, Allocations.Measure(probe).ToString(CultureInfo.InvariantCulture));
#if DEBUG
        results.PutString(DeviceProtocol.BuildKey, DeviceProtocol.Debugging);
#else
        results.PutString(DeviceProtocol.BuildKey, DeviceProtocol.Optimized);
#endif

        RenderNestedLimit(results, backend);

        if (_scaled)
        {
            ScaledImageDecodeRun.Run(context, results);
            PlatformImageDecodeRun.Run(context, results);
        }

        foreach (string fileName in _files.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            byte[] bytes = fileName.StartsWith(DeviceProtocol.SamplePrefix, StringComparison.Ordinal) ? DeviceProtocol.Sample(fileName) : ReadAsset(context, "corpus/" + fileName);
            using PdfDocument document = engine.Open(bytes);
            results.PutString(DeviceProtocol.PageCountKey(fileName), document.Pages.Count.ToString(CultureInfo.InvariantCulture));
            Count(results, fileName, document, options);
            if (_uncached.Contains(fileName))
            {
                RenderUncached(results, output, bytes, fileName, options);
            }

            if (fileName == DeviceProtocol.GuideFile)
            {
                using AndroidBitmap guide = Broadside.Samples.AndroidSample.Render(bytes);
                Write(output, guide, fileName, 0, DeviceProtocol.Guide);
            }

            for (int index = 0; index < document.Pages.Count; index++)
            {
                PdfPage page = document.Pages[index];
                using AndroidBitmap bitmap = backend.Render(page, options);
                Write(output, bitmap, fileName, index, DeviceProtocol.Native);
                results.PutString(DeviceProtocol.SizeKey(fileName, index), string.Create(CultureInfo.InvariantCulture, $"{bitmap.Width} {bitmap.Height}"));
                results.PutString(DeviceProtocol.DiagnosticsKey(fileName, index), Codes(backend));
                results.PutString(DeviceProtocol.NativeGlyphsKey(fileName, index), backend.NativeGlyphs.ToString(CultureInfo.InvariantCulture));
                Measure(results, backend, page, options, bitmap, fileName, index, forceOutlines: false);

                using AndroidBitmap outlines = backend.Render(page, outlineOptions);
                Write(output, outlines, fileName, index, DeviceProtocol.Outlines);
                results.PutString(DeviceProtocol.DiagnosticsKey(fileName, index, DeviceProtocol.Outlines), Codes(backend));
                results.PutString(DeviceProtocol.NativeGlyphsKey(fileName, index, DeviceProtocol.Outlines), backend.NativeGlyphs.ToString(CultureInfo.InvariantCulture));
                Measure(results, backend, page, options, outlines, fileName, index, forceOutlines: true);

                try
                {
                    using AndroidBitmap paths = AndroidPathReference.Render(page, document, outlineOptions);
                    Write(output, paths, fileName, index, DeviceProtocol.Paths);
                    results.PutString(DeviceProtocol.PathsKey(fileName, index), "yes");
                }
                catch (NotSupportedException exception)
                {
                    results.PutString(DeviceProtocol.PathsKey(fileName, index), exception.Message);
                }
            }
        }
    }

    private static void Write(string output, AndroidBitmap bitmap, string fileName, int index, string variant)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        int[] argb = new int[width * height];
        bitmap.GetPixels(argb, 0, width, 0, 0, width, height);
        Compress(Path.Combine(output, DeviceProtocol.PixelFile(fileName, index, variant)), MemoryMarshal.AsBytes(argb.AsSpan()));
    }

    /// <summary>
    /// Writes the bytes gzip-compressed: a page is mostly flat colour, so this cuts the adb transfer that brings the pixels back by one
    /// to two orders of magnitude, and with it the window in which an emulator's adb transport can drop (issue #344).
    /// </summary>
    private static void Compress(string path, ReadOnlySpan<byte> bytes)
    {
        using FileStream file = File.Create(path);
        using var compressed = new GZipStream(file, CompressionLevel.Fastest);
        compressed.Write(bytes);
    }

    /// <summary>
    /// Renders every page of a document twice through a fresh backend and reports how many Android fonts it built, and how many
    /// bitmaps it made from images and pattern cells after each pass.
    /// </summary>
    private static void Count(Bundle results, string fileName, PdfDocument document, RenderOptions options)
    {
        using var backend = new AndroidCanvasBackend();

        // The lists are held: the backend keeps its bitmaps per display-list image, and a new list has new images.
        DisplayList[] lists = [.. document.Pages.Select(page => page.CreateDisplayList())];
        for (int pass = 1; pass <= 2; pass++)
        {
            for (int index = 0; index < lists.Length; index++)
            {
                PdfPage page = document.Pages[index];
                PixelSize size = options.GetPixelSize(page);
                using AndroidBitmap bitmap = AndroidBitmap.CreateBitmap(size.Width, size.Height, AndroidBitmap.Config.Argb8888!);
                using var canvas = new AndroidCanvas(bitmap);
                backend.Render(lists[index], canvas, options.GetDeviceTransform(page));
            }

            results.PutString(DeviceProtocol.ImagesKey(fileName, pass), backend.ImagesCreated.ToString(CultureInfo.InvariantCulture));
            results.PutString(DeviceProtocol.CellsKey(fileName, pass), backend.CellsRecorded.ToString(CultureInfo.InvariantCulture));
        }

        results.PutString(DeviceProtocol.FontsKey(fileName), backend.FontsCreated.ToString(CultureInfo.InvariantCulture));
        results.PutString(DeviceProtocol.CachedBytesKey(fileName), backend.CachedImageBytes.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Renders every page of the file opened with a zero image cache budget (spec D10) through a fresh backend, writes the pixels as the
    /// <see cref="DeviceProtocol.Uncached"/> variant and reports the bitmaps made and the bytes kept.
    /// </summary>
    private static void RenderUncached(Bundle results, string output, byte[] bytes, string fileName, RenderOptions options)
    {
        var engine = new PdfEngine(new PdfOptions().UseStandard14Fonts().UsePredefinedCMaps().UseSystemFontResolver(null).WithImageCacheBudget(0));
        using PdfDocument document = engine.Open(bytes);
        using var backend = new AndroidCanvasBackend();
        for (int index = 0; index < document.Pages.Count; index++)
        {
            using AndroidBitmap bitmap = backend.Render(document.Pages[index], options);
            Write(output, bitmap, fileName, index, DeviceProtocol.Uncached);
        }

        results.PutString(DeviceProtocol.ImagesKey(fileName, 1, DeviceProtocol.Uncached), backend.ImagesCreated.ToString(CultureInfo.InvariantCulture));
        results.PutString(DeviceProtocol.CachedBytesKey(fileName, DeviceProtocol.Uncached), backend.CachedImageBytes.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Renders the repeated form under a nested content limit and then without one (<see cref="DeviceProtocol.NestedLimitKey"/>).</summary>
    private static void RenderNestedLimit(Bundle results, AndroidCanvasBackend backend)
    {
        using PdfDocument document = PdfDocument.Open(ContentSamples.RepeatedForm());
        using AndroidBitmap bounded = backend.Render(document.Pages[0], new RenderOptions().WithMaxNestedContentLength(10 * ContentSamples.RepeatedFormRunCost));
        string codes = string.Join(',', document.Diagnostics.Select(diagnostic => diagnostic.Code));
        using AndroidBitmap all = backend.Render(document.Pages[0], new RenderOptions());
        results.PutString(
            DeviceProtocol.NestedLimitKey,
            string.Create(CultureInfo.InvariantCulture, $"{codes}|{bounded.GetPixel(37, 5):X8}|{bounded.GetPixel(41, 5):X8}|{all.GetPixel(397, 5):X8}"));
    }

    private static string Codes(AndroidCanvasBackend backend) => string.Join(',', backend.Diagnostics.Select(diagnostic => diagnostic.Code));

    /// <summary>
    /// Replays the page's display list onto a canvas over the bitmap, with native glyphs or forced outlines: the fewest bytes a warm
    /// replay allocates, and the mean time.
    /// </summary>
    private void Measure(Bundle results, AndroidCanvasBackend backend, PdfPage page, RenderOptions options, AndroidBitmap bitmap, string fileName, int index, bool forceOutlines)
    {
        DisplayList list = page.CreateDisplayList();
        Matrix device = options.GetDeviceTransform(page);
        using var canvas = new AndroidCanvas(bitmap);
        Action replay = () => backend.Render(list, canvas, device, forceOutlines);
        string variant = forceOutlines ? DeviceProtocol.Outlines : DeviceProtocol.Native;

        long allocated = Allocations.Measure(replay);

        var clock = Stopwatch.StartNew();
        for (int i = 0; i < _replays; i++)
        {
            replay();
        }

        double microseconds = clock.Elapsed.TotalMicroseconds / _replays;
        results.PutString(DeviceProtocol.AllocatedKey(fileName, index, variant), allocated.ToString(CultureInfo.InvariantCulture));
        results.PutString(DeviceProtocol.ReplayTimeKey(fileName, index, variant), microseconds.ToString("F1", CultureInfo.InvariantCulture));
    }

    private static byte[] ReadAsset(Context context, string name)
    {
        using Stream asset = context.Assets!.Open(name);
        using var memory = new MemoryStream();
        asset.CopyTo(memory);
        return memory.ToArray();
    }
}
