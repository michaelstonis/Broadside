using Broadside.Diagnostics;
using Broadside.Graphics;
using CoreGraphics;

namespace Broadside.Rendering.CoreGraphics;

/// <summary>
/// The CoreGraphics backend: renders a page or a <see cref="DisplayList"/> onto a Quartz 2D graphics context (<see cref="CGContext"/>)
/// on macOS, iOS and Mac Catalyst, natively anti-aliased.
/// </summary>
/// <remarks>
/// <para>
/// It consumes display lists only, replaying them through its own <see cref="IRenderingBackend"/>. Fills, strokes and clips
/// become CoreGraphics paths: fills and clips by the non-zero winding or even-odd rule (ISO 32000-2 §8.5.3.3, §8.5.4), open
/// subpaths closed, a trailing lone moveto ignored and a degenerate subpath given the device pixel under it (§8.5.3.3.1); strokes in
/// the stroke's user space with its line width, caps, joins, miter limit and dash pattern (§8.4.3, §8.5.3.2), so a non-uniform
/// transform gives an elliptical pen; a zero width (and, with stroke adjustment, a width under half a pixel) strokes one device unit
/// wide (§8.4.3.2, §10.7.5). Colours convert to RGB through
/// <see cref="PdfDocument.GetColorConverter(PdfColorSpace, ColorConversion, PdfDefaultColorSpaces?)"/>, so the engine's colour
/// management (<see cref="IColorManagement"/>) decides them (§8.6, §10), and are painted as sRGB.
/// </para>
/// <para>
/// The page mapping is the software rasterizer's (<see cref="RenderOptions.GetDeviceTransform"/>, <see cref="RenderOptions.GetPixelSize"/>),
/// so both backends put every page on the same pixels.
/// </para>
/// <para>
/// Images and masks (§8.9): each display-list image is converted once per renderer to a CoreGraphics image (colour through the
/// colour management, Decode, colour key, Matte, masks of the image's size folded in), kept within the document's image cache budget
/// (<see cref="PdfOptions.ImageCacheBudget"/>), and resampled to the device pixels as the software rasterizer resamples it (box filter
/// when reduced, square samples or Interpolate's tent when enlarged) for the first transforms it is drawn at; stencil masks (§8.9.6.2)
/// and soft or explicit masks of another size (§11.6.5.2, §8.9.6.3) clip as 8-bit alpha. Shadings (§8.7.4): axial and radial ones
/// are CoreGraphics shadings with the file's Extend, function-based ones a texture drawn through their Matrix, and mesh shadings
/// (types 4 to 7), which CoreGraphics cannot shade, are rasterized by the backend at the device's pixels (reported as Information);
/// Background and BBox are honoured, the AntiAlias hint is not. Tiling patterns (§8.7.3): the cell is rendered once per scale into a
/// tile, repeated over a lattice laid on the device pixels as the rasterizer lays it (TilingType).
/// </para>
/// <para>
/// Text (§9.2.4, §9.3.6, §9.4.3): glyphs of TrueType and OpenType programs (§9.9, embedded or substituted) are filled by CoreGraphics'
/// font engine from the program's bytes (<see cref="Fonts.FontProgram.TryGetSfntData"/>), loaded once per program per renderer; glyphs of every
/// other program (Type 1, CFF), of a program CoreGraphics cannot load as the engine reads it, and every glyph when
/// <see cref="RenderOptions.ForceOutlines"/> is set are filled from the outlines the display list carries. Stroked text (modes 1, 2, 5
/// and 6) is always stroked from the outlines, with the stroke rules of paths; text clips (modes 4 to 7) arrive as clip paths.
/// </para>
/// <para>
/// Constant alpha (§11.6.4.4) is the paint colour's alpha and the blend mode (§11.3.5) the context's; CoreGraphics has all sixteen
/// standard modes, but its ColorDodge, ColorBurn and SoftLight are other functions, reported in <see cref="Diagnostics"/>.
/// Annotations and form fields (§12.5.5) are placed as the software rasterizer places them (NoZoom and NoRotate, §12.5.3), clipped
/// to their rectangle and, when translucent or blending, drawn in a transparency layer composited with their opacity and blend
/// mode. Transparency groups and soft masks are not drawn yet (#128).
/// </para>
/// <para>
/// Color filters (<see cref="RenderOptions.ColorFilter"/>, smart dark mode): a page render with a filter falls back to the software
/// path. <see cref="SoftwareRasterizer"/> renders the page, filter included, and the result is drawn into the bitmap context as an
/// image, so <see cref="Diagnostics"/> is empty. A display list drawn onto a context is never filtered; a viewer's tile backend draws
/// filtered tiles through the software rasterizer.
/// </para>
/// <para>
/// Reuse one instance for many renders: its working buffers are kept, so a warm replay allocates nothing per path, segment or
/// dash. An instance renders one page at a time; use one per thread to render in parallel (a document is safe for concurrent
/// renders while nobody changes it), each onto its own context.
/// </para>
/// </remarks>
public sealed class CoreGraphicsBackend : IDisposable
{
    private readonly CoreGraphicsReplayer _backend = new();
    private double _imageSamplesPerPixel = RenderOptions.DefaultImageSamplesPerPixel;
    private SoftwareRasterizer? _filtered;
    private bool _disposed;

    /// <summary>Initializes a renderer; reuse it for many renders.</summary>
    public CoreGraphicsBackend()
    {
    }

    /// <summary>
    /// Gets or sets a value indicating whether paths, and the glyphs of filled runs, are culled to the context's clip before they reach
    /// CoreGraphics (<see cref="PathCuller"/>); on by default, off only to measure the culling or to compare with the unculled output.
    /// </summary>
    internal bool CullPaths
    {
        get => _backend.Culler.Enabled;
        set => _backend.Culler.Enabled = value;
    }

    /// <summary>
    /// Renders <paramref name="page"/> into the top-left <see cref="RenderOptions.GetPixelSize"/> pixels of a bitmap context, on white;
    /// pixels outside that area are left as they are.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="target">
    /// The bitmap context, at least the page's pixel size, whose user space is still its pixels with the origin at the bottom left (as
    /// a new <see cref="CGBitmapContext"/> has it). Its graphics state is as it was when the call returns.
    /// </param>
    /// <param name="options">The scale and rotation.</param>
    /// <exception cref="ArgumentException"><paramref name="target"/> is smaller than the page's pixel size.</exception>
    /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 Table 31 and §14.11.2 for the page mapping (see <see cref="RenderOptions"/>).</remarks>
    public void Render(PdfPage page, CGBitmapContext target, RenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        PixelSize size = options.GetPixelSize(page);
        long width = (long)target.Width;
        long height = (long)target.Height;
        if (width < size.Width || height < size.Height)
        {
            throw new ArgumentException($"The page needs {size.Width} x {size.Height} pixels; the bitmap context has {width} x {height}.", nameof(target));
        }

        if (options.ColorFilter != ColorFilter.None && !options.OverprintPreview)
        {
            DrawFiltered(page, target, options, size, height);
            return;
        }

        Matrix device = options.GetDeviceTransform(page);
        DisplayList list = page.CreateDisplayList(options.Layers, options.Intent, ContentOptionsFor(options));
        target.SaveState();
        try
        {
            // The rasterizer's device space has its origin at the top left with y down; a bitmap context's has it at the bottom left.
            target.ConcatCTM(new CGAffineTransform(1, 0, 0, -1, 0, height));
            var area = new CGRect(0, 0, size.Width, size.Height);
            target.ClipToRect(area);
            target.SetFillColor(White);
            target.FillRect(area);
            _backend.ForceOutlines = options.ForceOutlines;
            _backend.ImageSamplesPerPixel = options.ScaledImageDecode && !options.OverprintPreview ? options.ImageSamplesPerPixel : 0;
            _backend.Replay(list, target, device);
        }
        finally
        {
            target.RestoreState();
        }
    }

    /// <summary>Draws <paramref name="list"/> over what <paramref name="context"/> already holds, without a background.</summary>
    /// <param name="list">The display list.</param>
    /// <param name="context">The context; drawing is clipped to its current clip. Its graphics state is as it was when the call returns.</param>
    /// <param name="deviceTransform">
    /// The transform from the list's default user space to the context's current user space, such as
    /// <see cref="RenderOptions.GetDeviceTransform"/> for a context whose user space is pixels with the origin at the top left and y
    /// down (a flipped view's); a tile renderer adds its own offset.
    /// </param>
    /// <remarks>ISO 32000-2 §8.3.2.2 (device space).</remarks>
    public void Render(DisplayList list, CGContext context, in Matrix deviceTransform)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(context);
        Render(list, context, deviceTransform, forceOutlines: false);
    }

    /// <summary>
    /// Draws <paramref name="list"/> over what <paramref name="context"/> already holds, without a background, drawing every glyph from
    /// its outline when <paramref name="forceOutlines"/> is set.
    /// </summary>
    /// <param name="list">The display list.</param>
    /// <param name="context">The context; drawing is clipped to its current clip. Its graphics state is as it was when the call returns.</param>
    /// <param name="deviceTransform">
    /// The transform from the list's default user space to the context's current user space, such as
    /// <see cref="RenderOptions.GetDeviceTransform"/>; a tile renderer adds its own offset.
    /// </param>
    /// <param name="forceOutlines">Whether every glyph is filled from its outline (<see cref="RenderOptions.ForceOutlines"/>).</param>
    /// <remarks>ISO 32000-2 §8.3.2.2 (device space), §9.2.4 (glyph outlines).</remarks>
    public void Render(DisplayList list, CGContext context, in Matrix deviceTransform, bool forceOutlines)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(context);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _backend.ForceOutlines = forceOutlines;
        _backend.ImageSamplesPerPixel = ScaledImageDecode ? _imageSamplesPerPixel : 0;
        _backend.Replay(list, context, deviceTransform);
    }

    /// <summary>
    /// Has the engine's platform image decoders (such as <see cref="ImageIODecoder"/>, registered with
    /// <see cref="PdfOptions.UsePlatformImageDecoder"/>) decode the images that a render of <paramref name="list"/> onto a
    /// <paramref name="width"/> × <paramref name="height"/> pixel context under <paramref name="deviceTransform"/> will draw, at the
    /// reductions this renderer will ask for (<see cref="ScaledImageDecode"/>, <see cref="ImageSamplesPerPixel"/>): the step to await
    /// before <see cref="Render(DisplayList, CGContext, in Matrix)"/>.
    /// </summary>
    /// <param name="list">The display list to be rendered.</param>
    /// <param name="deviceTransform">The transform the render will use.</param>
    /// <param name="width">The width in pixels of the area the render draws.</param>
    /// <param name="height">The height in pixels of the area the render draws.</param>
    /// <param name="cancellationToken">Cancels the decodes only this call waits for.</param>
    /// <returns>A task that completes when the images are decoded or left to the managed codec; at once when there is nothing to do.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.4.8 and §8.9.4. See <see cref="DisplayList.PrefetchImagesAsync"/>; the render draws the same images without it,
    /// decoded by the managed codec. Page renders (<see cref="Render(PdfPage, CGBitmapContext, RenderOptions)"/>) never use a
    /// platform decoder.
    /// </remarks>
    public ValueTask PrefetchImagesAsync(DisplayList list, in Matrix deviceTransform, int width, int height, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(list);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return list.PrefetchImagesAsync(deviceTransform, TryGetRegion(deviceTransform, width, height, out PdfRectangle region) ? region : null, ScaledImageDecode ? _imageSamplesPerPixel : 0, cancellationToken);
    }

    /// <summary>
    /// Gets or sets a value indicating whether the renders of a display list given to this renderer decode images at the resolution
    /// they are drawn at rather than their own; <see langword="false"/> by default. Page renders take
    /// <see cref="RenderOptions.ScaledImageDecode"/> instead.
    /// </summary>
    /// <remarks>
    /// For viewers only, never for printing or export (see <see cref="RenderOptions.ScaledImageDecode"/>): an image whose codec decodes
    /// reduced resolutions, or a large one decoded when its list was built, is converted at the largest power-of-two reduction that
    /// keeps <see cref="ImageSamplesPerPixel"/> samples per device pixel (<see cref="DisplayImage.GetReduction"/>, capped for a curved
    /// colour conversion), and its masks at their own; the reduced samples are then resampled to the device as before. ISO 32000-2
    /// §8.9.4 (the image unit square), §8.9.5.3 (Interpolate only affects enlargement).
    /// </remarks>
    public bool ScaledImageDecode { get; set; }

    /// <summary>
    /// Gets or sets the fewest decoded samples per device pixel a reduced image keeps when <see cref="ScaledImageDecode"/> is on:
    /// <see cref="RenderOptions.DefaultImageSamplesPerPixel"/> (2) by default; 1 is faster and coarser.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number of at least 1.</exception>
    /// <remarks>See <see cref="RenderOptions.ImageSamplesPerPixel"/>; ISO 32000-2 §8.9.4.</remarks>
    public double ImageSamplesPerPixel
    {
        get => _imageSamplesPerPixel;
        set => _imageSamplesPerPixel = double.IsFinite(value) && value >= 1
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The samples per pixel must be a finite number of at least 1.");
    }

    /// <summary>Gets what the last render could not draw exactly as the file asks: one diagnostic per kind.</summary>
    /// <remarks>Nothing is skipped or approximated silently. CoreGraphics' ColorDodge, ColorBurn and SoftLight are not ISO 32000-2 §11.3.5's; mesh shadings (§8.7.4.5.5 to §8.7.4.5.8) are rasterized by the backend.</remarks>
    public IReadOnlyList<Diagnostic> Diagnostics => _backend.Diagnostics;

    /// <summary>Gets how many CoreGraphics images the renderer made from display-list images and masks.</summary>
    internal int ImagesCreated => _backend.ImagesCreated;

    /// <summary>Gets how many pixels the CoreGraphics images the renderer made had in all (fewer for reduced images, issue #428).</summary>
    internal long ImagePixelsConverted => _backend.ImagePixelsConverted;

    /// <summary>Gets the bytes of converted pixels the renderer keeps.</summary>
    internal long CachedImageBytes => _backend.CachedImageBytes;

    /// <summary>Gets how many tiling pattern cells the renderer rendered into tiles.</summary>
    internal int CellsRecorded => _backend.CellsRecorded;

    /// <summary>Ends the renderer's use; it renders no more after this.</summary>
    public void Dispose()
    {
        _disposed = true;
        _backend.Dispose();
        _filtered?.Dispose();
    }

    /// <summary>
    /// The software path of a page render with a color filter (spec #33 viewer capability 9): the rasterizer renders the page with the
    /// options, filter included, and the pixels are drawn into the top-left page area of the bitmap context, one image pixel per pixel.
    /// </summary>
    private void DrawFiltered(PdfPage page, CGBitmapContext target, RenderOptions options, PixelSize size, long height)
    {
        _backend.Diagnostics.Clear();
        byte[] pixels = new byte[size.Width * size.Height * 4];
        using (var bitmap = new Bitmap(pixels, size.Width, size.Height, size.Width * 4))
        {
            (_filtered ??= new SoftwareRasterizer()).Render(page, bitmap, options);
        }

        using PixelImage image = PixelImage.Own(pixels, size.Width, size.Height, 4);
        target.SaveState();
        try
        {
            // The context's user space is its pixels with the origin at the bottom left: the page's area is its top rows.
            target.InterpolationQuality = CGInterpolationQuality.None;
            target.SetBlendMode(CGBlendMode.Normal);
            target.DrawImage(new CGRect(0, height - size.Height, size.Width, size.Height), image.Image);
        }
        finally
        {
            target.RestoreState();
        }
    }

    /// <summary>The part of default user space a <paramref name="width"/> × <paramref name="height"/> area shows, two pixels wider; false without an inverse.</summary>
    private static bool TryGetRegion(in Matrix device, int width, int height, out PdfRectangle region)
    {
        region = default;
        if (!device.TryInvert(out Matrix inverse))
        {
            return false;
        }

        PathPoint a = inverse.Transform(-2, -2);
        PathPoint b = inverse.Transform(width + 2, -2);
        PathPoint c = inverse.Transform(width + 2, height + 2);
        PathPoint d = inverse.Transform(-2, height + 2);
        double left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        double bottom = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        double right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        double top = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        if (!(double.IsFinite(left) && double.IsFinite(bottom) && double.IsFinite(right) && double.IsFinite(top)))
        {
            return false;
        }

        region = new PdfRectangle(left, bottom, right, top);
        return true;
    }

    private static readonly CGColor White = new(1, 1, 1, 1);
    private static readonly Content.ContentOptions DefaultContentOptions = new();

    /// <summary>
    /// The content options of a page render's display-list build: the shared defaults, or a copy with
    /// <see cref="RenderOptions.MaxNestedContentLength"/> when the options lower or raise it (ISO 32000-2 §8.10.1).
    /// </summary>
    private static Content.ContentOptions ContentOptionsFor(RenderOptions options) =>
        options.MaxNestedContentLength == Content.ContentOptions.DefaultMaxNestedContentLength
            ? DefaultContentOptions
            : new Content.ContentOptions().WithMaxNestedContentLength(options.MaxNestedContentLength);
}
