using Broadside.TestSupport;

namespace Broadside.Rendering.Android.Device;

/// <summary>
/// What the host tests (Broadside.Rendering.Android.Tests, which link this file) and the device app agree on: the instrumentation to
/// start, its arguments, the result keys it reports and the files it leaves in the app's external files directory.
/// </summary>
internal static class DeviceProtocol
{
    /// <summary>The device app's package (application id).</summary>
    public const string Package = "com.broadside.rendering.android.device";

    /// <summary>The instrumentation's Java class name, as <c>am instrument</c> takes it after the package and a slash.</summary>
    public const string Instrumentation = Package + ".RenderInstrumentation";

    /// <summary>The argument that lists the corpus files to render, separated by commas.</summary>
    public const string FilesArgument = "files";

    /// <summary>The argument that sets how many replays the allocation and time measurement averages over.</summary>
    public const string ReplaysArgument = "replays";

    /// <summary>The result key of the error that stopped the run, when one did.</summary>
    public const string ErrorKey = "error";

    /// <summary>The directory, under the app's external files directory, that holds the rendered pixels.</summary>
    public const string OutputDirectory = "render";

    /// <summary>The app's external files directory as adb's shell sees it; readable without <c>run-as</c>, so release builds work.</summary>
    public const string DeviceFilesDirectory = "/sdcard/Android/data/" + Package + "/files";

    /// <summary>The render variant with native glyphs (the backend's default).</summary>
    public const string Native = "";

    /// <summary>The render variant with <c>RenderOptions.ForceOutlines</c> set.</summary>
    public const string Outlines = "outlines";

    /// <summary>The render variant drawn by the device app's independent path reference (glyph outlines filled as plain Android paths).</summary>
    public const string Paths = "paths";

    /// <summary>The render variant drawn by the rendering guide's sample (<c>AndroidSample</c>, issue #268), of page 0 of <see cref="GuideFile"/> only.</summary>
    public const string Guide = "guide";

    /// <summary>The corpus file the rendering guide's sample renders.</summary>
    public const string GuideFile = "paths-fill-rules.pdf";

    /// <summary>
    /// Returns the name of the file that holds a page's pixels in a render variant, gzip-compressed: 32-bit ARGB per pixel,
    /// little-endian (B, G, R, A bytes), rows top first, no padding.
    /// </summary>
    public static string PixelFile(string fileName, int page, string variant = Native) =>
        variant.Length == 0
            ? $"{Path.GetFileNameWithoutExtension(fileName)}.page{page}.bgra.gz"
            : $"{Path.GetFileNameWithoutExtension(fileName)}.page{page}.{variant}.bgra.gz";

    /// <summary>Returns the result key of how many glyphs a render variant of the page drew through Android's font engine.</summary>
    public static string NativeGlyphsKey(string fileName, int page, string variant = Native) => $"native-glyphs{Suffix(variant)}:{fileName}:{page}";

    /// <summary>Returns the result key of how many Android fonts a fresh backend built while rendering every page of a file twice.</summary>
    public static string FontsKey(string fileName) => "fonts:" + fileName;

    /// <summary>Returns the result key of the diagnostic codes a render variant of the page reported, separated by commas.</summary>
    public static string DiagnosticsKey(string fileName, int page, string variant = Native) => $"diagnostics{Suffix(variant)}:{fileName}:{page}";

    /// <summary>
    /// Returns the result key that says whether the path reference drew the page: <c>yes</c>, or why not (the page paints something
    /// the reference does not draw).
    /// </summary>
    public static string PathsKey(string fileName, int page) => $"paths:{fileName}:{page}";

    /// <summary>Returns the result key of a file's page count.</summary>
    public static string PageCountKey(string fileName) => "pages:" + fileName;

    /// <summary>Returns the result key of a page's pixel size, <c>width x height</c> as two integers separated by a space.</summary>
    public static string SizeKey(string fileName, int page) => $"size:{fileName}:{page}";

    /// <summary>Returns the result key of the fewest bytes one warm replay of the page allocated on the replaying thread.</summary>
    public static string AllocatedKey(string fileName, int page, string variant = Native) => $"allocated{Suffix(variant)}:{fileName}:{page}";

    /// <summary>
    /// The result key of what the same measurement reports for one small allocation: above zero, it shows that the runtime on the
    /// device counts allocations, so that a zero for a replay means something.
    /// </summary>
    public const string AllocationProbeKey = "allocation-probe";

    /// <summary>
    /// The result key of whether the app was built optimized (<see cref="Optimized"/>) or for debugging. Mono runs a debug build
    /// without JIT optimizations, and then its shared generic code over struct keys allocates (192 to 480 B per colour converter
    /// lookup, issue #314), so only an optimized build's allocation measurement says anything about the backend.
    /// </summary>
    public const string BuildKey = "build";

    /// <summary>
    /// The result key of the nested content limit render (issue #956): <c>ContentSamples.RepeatedForm</c> rendered under a limit of
    /// 10 runs, then with the default, as "diagnostic codes of the document after the first render|ARGB at x = 37|ARGB at x = 41|ARGB
    /// of the second render at x = 397", each pixel on row 5 in hexadecimal.
    /// </summary>
    public const string NestedLimitKey = "nested-limit";

    /// <summary>The <see cref="BuildKey"/> value of an optimized (Release) build.</summary>
    public const string Optimized = "optimized";

    /// <summary>The <see cref="BuildKey"/> value of a debug build.</summary>
    public const string Debugging = "debug";

    /// <summary>Returns the result key of the mean time of one warm replay of the page, in microseconds.</summary>
    public static string ReplayTimeKey(string fileName, int page, string variant = Native) => $"replay-us{Suffix(variant)}:{fileName}:{page}";

    /// <summary>
    /// The argument that lists the files also rendered from a document opened with a zero image cache budget (variant
    /// <see cref="Uncached"/>), separated by commas.
    /// </summary>
    public const string UncachedArgument = "uncached";

    /// <summary>The render variant of a document opened with a zero image cache budget: every paint converts its image anew.</summary>
    public const string Uncached = "uncached";

    /// <summary>The prefix of a synthetic page's file name: the device generates the file with the test support's samples.</summary>
    public const string SamplePrefix = "sample-";

    /// <summary>The synthetic pages (issue #134): every image resampling path, every mask path, shading, tiling and mesh grids.</summary>
    public static readonly string[] Samples = ["sample-image-heavy.pdf", "sample-mask-heavy.pdf", "sample-shading-grid.pdf", "sample-tiling-grid.pdf", "sample-mesh-patches.pdf"];

    /// <summary>
    /// The synthetic transparency pages (issue #136): every kind of group, every soft-mask path, and a non-isolated group of Multiply
    /// paints. Kept apart from <see cref="Samples"/>: the groups the software rasterizer draws allocate their pixels per render.
    /// </summary>
    public static readonly string[] TransparencySamples = ["sample-group-grid.pdf", "sample-soft-mask-grid.pdf", "sample-non-isolated.pdf"];

    /// <summary>Returns the bytes of a synthetic page (a name in <see cref="Samples"/> or <see cref="TransparencySamples"/>).</summary>
    public static byte[] Sample(string fileName) => fileName switch
    {
        "sample-image-heavy.pdf" => ContentSamples.ImageHeavy(),
        "sample-mask-heavy.pdf" => MaskSamples.MaskHeavy(),
        "sample-shading-grid.pdf" => ShadingSamples.Grid(),
        "sample-tiling-grid.pdf" => TilingSamples.Grid(),
        "sample-mesh-patches.pdf" => MeshShadingSamples.Patches(),
        "sample-group-grid.pdf" => GroupSamples.Grid(),
        "sample-soft-mask-grid.pdf" => SoftMaskSamples.Grid(),
        "sample-non-isolated.pdf" => NonIsolated(),
        _ => throw new ArgumentOutOfRangeException(nameof(fileName)),
    };

    /// <summary>
    /// Returns the result key of how many Android bitmaps a fresh backend made from the file's images and masks after rendering every
    /// page once (<paramref name="pass"/> 1) and twice (2).
    /// </summary>
    public static string ImagesKey(string fileName, int pass, string variant = Native) => $"images{Suffix(variant)}-{pass}:{fileName}";

    /// <summary>Returns the result key of how many pattern cells a fresh backend rendered into tiles after <paramref name="pass"/> renders of every page.</summary>
    public static string CellsKey(string fileName, int pass) => $"cells-{pass}:{fileName}";

    /// <summary>Returns the result key of the bytes of converted pixels a backend keeps after rendering every page of the file in a variant.</summary>
    public static string CachedBytesKey(string fileName, string variant = Native) => $"cached-bytes{Suffix(variant)}:{fileName}";

    /// <summary>
    /// A non-isolated group of Multiply paints at <c>/ca 0.5</c> (ISO 32000-2 §11.4.8) over an opaque backdrop, and the same group
    /// inside an isolated group over a translucent backdrop of its own (a backdrop whose alpha is below 1).
    /// </summary>
    private static byte[] NonIsolated() => ContentSamples.OnePage(
        "0 0.8 0.2 rg 20 20 572 300 re f q /H gs 1 0 0 1 40 40 cm /N Do Q q 1 0 0 1 320 40 cm /I Do Q"u8.ToArray(),
        "/ExtGState << /H << /ca 0.5 >> >> /XObject << /N 5 0 R /I 6 0 R >>",
        ContentSamples.Stream(
            "/M gs 1 0 0 rg 20 20 120 120 re f 0 0 1 rg 70 70 120 120 re f",
            "/Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /ExtGState << /M << /BM /Multiply >> >> >> /Group << /S /Transparency >>"),
        ContentSamples.Stream(
            "/H gs 1 1 0 rg 0 0 200 200 re f /N Do",
            "/Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /ExtGState << /H << /ca 0.5 >> >> /XObject << /N 5 0 R >> >> /Group << /S /Transparency /I true >>"));

    /// <summary>
    /// The argument that, set to <c>1</c>, runs the scaled image decode cases of issue #428 (the device generates their pages) and
    /// reports their figures (<see cref="ScaledKey"/>).
    /// </summary>
    public const string ScaledArgument = "scaled";

    /// <summary>The corpus DCT pages the scaled decode cases compare at a quarter scale (each is its own case).</summary>
    public static readonly string[] ScaledDctFiles = ["dct-baseline.pdf", "dct-progressive.pdf", "dct-cmyk.pdf"];

    /// <summary>The scaled decode case of the catalogue cover drawn <paramref name="width"/> pixels wide.</summary>
    public static string CoverCase(int width) => FormattableString.Invariant($"cover-{width}");

    /// <summary>The scaled decode case of a curved colour conversion, whose codec reduction is capped at a half.</summary>
    public const string CurvedCase = "curved";

    /// <summary>The scaled decode case of a page render at one device pixel per sample.</summary>
    public const string OneToOneCase = "one-to-one";

    /// <summary>The scaled decode case of page renders with the options' default and with scaled decode asked for.</summary>
    public const string PageCase = "page";

    /// <summary>The scaled decode case of one sample per device pixel against two.</summary>
    public const string OneSampleCase = "one-sample";

    /// <summary>The scaled decode case of a zoom in and out over four tiles.</summary>
    public const string ZoomCase = "zoom";

    /// <summary>The scaled decode case of a warm replay's allocations.</summary>
    public const string AllocationCase = "allocation";

    /// <summary>
    /// The scaled decode case of an image whose soft mask cannot be decoded when drawn (issue #515; <c>UndecodableSoftMaskPages</c>),
    /// rendered at an eighth with scaled decode or without: <see cref="Identical"/> to the image rendered without its soft mask,
    /// <see cref="Painted"/>, and the document's diagnostic codes (<see cref="Diagnostics"/>).
    /// </summary>
    public static string UndecodableCase(string page, bool scaled) => $"undecodable-{page}{(scaled ? "-scaled" : string.Empty)}";

    /// <summary>The scaled decode case of an image that cannot be decoded when drawn (issue #515): <see cref="Painted"/> must be <c>no</c>.</summary>
    public static string UndecodableImageCase(bool scaled) => UndecodableCase("image", scaled);

    /// <summary>The figure, <c>yes</c> or <c>no</c>, of whether a render on white painted any pixel (of the expected render, when two are compared).</summary>
    public const string Painted = "painted";

    /// <summary>The figure of a reduced render's PSNR against the full one, in dB.</summary>
    public const string Psnr = "psnr";

    /// <summary>The figure of the share of pixels more than 8 levels off.</summary>
    public const string Over8 = "over8";

    /// <summary>The figure of the largest difference on any channel.</summary>
    public const string MaxDifference = "max";

    /// <summary>The figure of the pixels the backend converted with scaled decode (or the first of two renders).</summary>
    public const string ReducedPixels = "reduced-pixels";

    /// <summary>The figure of the pixels the backend converted without it (or the second of two renders).</summary>
    public const string FullPixels = "full-pixels";

    /// <summary>The figure of the bytes of converted pixels the backend kept after the reduced render.</summary>
    public const string KeptBytes = "kept-bytes";

    /// <summary>The figure, <c>yes</c> or <c>no</c>, of whether two renders were identical (or a value was rejected).</summary>
    public const string Identical = "identical";

    /// <summary>The figure of the defaults: the options' scaled decode, the backend's, and the backend's samples per pixel.</summary>
    public const string Defaults = "defaults";

    /// <summary>The figure of how many bitmaps the backend made.</summary>
    public const string Images = "images";

    /// <summary>The figure of the bytes a warm replay allocated.</summary>
    public const string Allocated = "allocated";

    /// <summary>Returns the result key of a figure of a scaled decode case.</summary>
    public static string ScaledKey(string name, string figure) => $"scaled:{name}:{figure}";

    /// <summary>The platform image decoder case (issue #376) of a document whose images are prefetched at <paramref name="reduction"/>.</summary>
    public static string PlatformCase(string name, int reduction) => FormattableString.Invariant($"{name}-r{reduction}");

    /// <summary>The platform image decoder case of a JPEG with an Exif orientation of 6 and an ICC profile that swaps red and blue.</summary>
    public const string ExifIccPhoto = "photo-exif-icc";

    /// <summary>The ICC probe variant decoded with its profile as it is.</summary>
    public const string ProfileAsIs = "icc-as-is";

    /// <summary>The ICC probe variant decoded with <c>inPreferredColorSpace</c> sRGB.</summary>
    public const string ProfileSrgb = "icc-srgb";

    /// <summary>The ICC probe variant decoded with the profile's payload zero-filled, as the core hands it over.</summary>
    public const string ProfileCleared = "icc-cleared";

    /// <summary>The platform image decoder case of eight prefetches of one photograph at once from pool threads (issue #484).</summary>
    public const string ConcurrentPhoto = "photo-444-concurrent";

    /// <summary>The figure of how many times the platform decoder was called.</summary>
    public const string Decodes = "decodes";

    /// <summary>What separates the lines of a figure: <c>am instrument</c> reports one result per line.</summary>
    public const string LineSeparator = " || ";

    /// <summary>The figure of the platform decoder's diagnostics, <c>code|message</c> lines.</summary>
    public const string Diagnostics = "diagnostics";

    /// <summary>The figure of a direct decode against the managed one: the reduction delivered, max, PSNR and percent over 2 levels.</summary>
    public const string Fidelity = "fidelity";

    /// <summary>The figure of the milliseconds a step took.</summary>
    public const string Milliseconds = "ms";

    /// <summary>The figure of a bitmap's colour space name.</summary>
    public const string ColorSpaceName = "color-space";

    /// <summary>The time variant with the managed decoder.</summary>
    public const string Managed = "managed";

    /// <summary>The time variant with the Android image decoder.</summary>
    public const string Platform = "platform";

    /// <summary>Returns the result key of a figure of a platform image decoder case.</summary>
    public static string PlatformKey(string name, string figure) => $"platform:{name}:{figure}";

    /// <summary>Returns the result key of a time measurement, in milliseconds, of a platform image decoder case.</summary>
    public static string TimeKey(string name, string variant) => $"time:{name}:{variant}";

    private static string Suffix(string variant) => variant.Length == 0 ? string.Empty : "-" + variant;
}
