using System.Buffers;
using System.Runtime.Versioning;
using Broadside.Diagnostics;
using Broadside.Graphics;

namespace Broadside.Rendering.WebGL;

/// <summary>
/// Replays a display list into a <see cref="CommandList"/> for WebGL: fills and glyph outlines by stencil-then-cover, strokes as
/// tessellated triangles, clips in the stencil buffer, images and stencil masks as textures, transparency groups that are not plain
/// drawn by the software rasterizer into a texture. Anything else (shadings, tiling patterns, blend modes other than Normal, soft
/// masks, annotations with opacity) stops the recording: the renderer then draws the tile with the software rasterizer and reports why.
/// </summary>
/// <remarks>
/// ISO 32000-2 §8.4.2 (graphics state stack), §8.5.3 (painting), §8.5.4 (clipping), §8.9 (images), §9.4.3 and §9.2.4 (glyph outlines,
/// non-zero), §11.4 and §11.6.4.4 (groups, constant alpha), §12.5.5 (annotation appearances), through the display list.
/// </remarks>
[SupportedOSPlatform("browser")]
internal sealed class Recorder : IRenderingBackend
{
    private static readonly Diagnostic GroupRasterized = new(
        "BackendTransparencyGroupRasterized",
        DiagnosticSeverity.Information,
        "A transparency group with opacity, a soft mask or knockout (ISO 32000-2 §11.4) was drawn by the software rasterizer into a texture that WebGL composited.");

    private readonly CommandList _commands;
    private readonly GeometryCache? _cache;
    private readonly Tessellator _tessellator = new();
    private readonly PathCuller _culler = new();
    private CommandList? _scratch;
    private readonly List<int> _temporary = [];
    private readonly List<Diagnostic> _diagnostics;
    private readonly float[] _color = new float[4];
    private Saved[] _saved = new Saved[16];
    private int _depth;
    private ClipPath[] _clips = new ClipPath[16];
    private int _clipCount;
    private int[] _applied = new int[16];
    private int _appliedCount;
    private int _clipIds;

    private PdfDocument _document = null!;
    private Matrix _device;
    private Matrix _ctm;
    private Matrix _toDevice;
    private int _width;
    private int _height;
    private double _strokeAlpha;
    private double _fillAlpha;
    private CancellationTokenSource _stop = null!;
    private SoftwareRasterizer? _rasterizer;

    private PdfColorSpace? _space;
    private PdfDefaultColorSpaces? _defaults;
    private ColorConversion _conversion;
    private PdfColorConverter? _converter;

    /// <summary>Initializes a new instance of the <see cref="Recorder"/> class.</summary>
    /// <param name="commands">The list recorded into.</param>
    /// <param name="diagnostics">The render's diagnostics.</param>
    /// <param name="cache">Where large paths are tessellated once and reused by later tiles, or null to tessellate every path per render.</param>
    public Recorder(CommandList commands, List<Diagnostic> diagnostics, GeometryCache? cache = null)
    {
        _commands = commands;
        _diagnostics = diagnostics;
        _cache = cache;
    }

    /// <summary>Gets the geometry cache, or null.</summary>
    public GeometryCache? Cache => _cache;

    /// <summary>Gets the culler of the paths this recorder tessellates directly (<see cref="PathCuller"/>); cached paths are tessellated whole.</summary>
    public PathCuller Culler => _culler;

    /// <summary>Gets the reason the recording stopped (the tile then needs the software rasterizer); null while it can continue.</summary>
    public Diagnostic? Fallback { get; private set; }

    /// <summary>Gets or sets the fewest samples per device pixel a reduced image keeps (issue #362), or 0 to draw images at their own resolution.</summary>
    public double ImageSamplesPerPixel { get; set; }

    public IReadOnlyList<int> TemporaryTextures => _temporary;

    public void Reset(PdfDocument document, in Matrix device, int width, int height, CancellationTokenSource stop)
    {
        _document = document;
        _device = device;
        _width = width;
        _height = height;
        _ctm = Matrix.Identity;
        _toDevice = device;
        _strokeAlpha = 1;
        _fillAlpha = 1;
        _depth = 0;
        _clipCount = 0;
        _appliedCount = 0;
        _stop = stop;
        _temporary.Clear();
        Fallback = null;
        _converter = null;
        _space = null;
        _defaults = null;
        _commands.Clear(width, height);
        _tessellator.Begin(_commands);
        _cache?.BeginRender();
    }

    public void SaveState()
    {
        if (_depth == _saved.Length)
        {
            Array.Resize(ref _saved, _depth * 2);
        }

        _saved[_depth++] = new Saved(_ctm, _clipCount, _strokeAlpha, _fillAlpha);
    }

    public void RestoreState()
    {
        if (_depth == 0)
        {
            return;
        }

        Saved saved = _saved[--_depth];
        _ctm = saved.Ctm;
        _toDevice = _ctm * _device;
        _clipCount = saved.ClipCount;
        _strokeAlpha = saved.StrokeAlpha;
        _fillAlpha = saved.FillAlpha;
    }

    public void SetTransform(in Matrix transform)
    {
        _ctm = transform;
        _toDevice = transform * _device;
    }

    public void FillPath(PathView path, FillRule rule, in DisplayColor color)
    {
        if (Fallback is not null || !TryGetColor(color, _fillAlpha))
        {
            return;
        }

        int stencil = rule == FillRule.EvenOdd ? CommandList.EvenOdd : CommandList.NonZero;
        _tessellator.Begin(_commands);
        if (TryCached(path, default, stroke: false, stencil))
        {
            return;
        }

        _tessellator.Flatten(_culler.Fill(path, _toDevice, 0, 0, _width, _height), _toDevice, 0.2);
        Fill(stencil, allowDirect: true);
        CheckFull();
    }

    public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
    {
        if (Fallback is not null || !TryGetColor(color, _strokeAlpha))
        {
            return;
        }

        _tessellator.Begin(_commands);
        if (TryCached(path, style, stroke: true, CommandList.Union))
        {
            return;
        }

        SyncClip();
        int first = _commands.VertexCount;
        Stroke(_culler.Stroke(path, style, _toDevice, 0, 0, _width, _height), Matrix.Identity, style, _toDevice);
        Cover(CommandList.Union, first);
        CheckFull();
    }

    public void IntersectClip(PathView path, FillRule rule)
    {
        if (Fallback is not null)
        {
            return;
        }

        _tessellator.Begin(_commands);
        _tessellator.Flatten(_culler.Clip(path, _toDevice, 0, 0, _width, _height), _toDevice, 0.2);
        int first = _commands.VertexCount;
        int count = _tessellator.EmitFill();
        if (_clipCount == _clips.Length)
        {
            Array.Resize(ref _clips, _clipCount * 2);
        }

        _clips[_clipCount++] = new ClipPath(first, count, rule == FillRule.EvenOdd ? CommandList.EvenOdd : CommandList.NonZero, ++_clipIds);
        CheckFull();
    }

    public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion)
    {
        if (Fallback is not null)
        {
            return;
        }

        // Mode B (#373): an image whose texture the browser decoded itself needs no samples, so it never decodes here.
        bool native = WebGLBackend.IsNativeImagePaint(image, conversion);
        bool bitmap = native && TextureCache.HasNativeImage(image);
        DisplayImageSamples? samples = null;
        DisplayImageSamples? softSamples = null;
        bool foldSoft = false;
        int reduction = 0;
        if (!bitmap)
        {
            reduction = Reduction(image, defaultColorSpaces, conversion);
        }

        // A texture kept at a finer reduction than asked needs no samples (issue #362: zooming out decodes nothing again).
        if (!bitmap && !(reduction > 0 && TextureCache.HasConverted(image, defaultColorSpaces, conversion, reduction)))
        {
            samples = image.GetSamplesAt(reduction);
            if (samples is null)
            {
                return;
            }

            foldSoft = ImageConverter.FoldsSoftMask(image, samples.Value, out softSamples);
            if (!foldSoft && reduction > 0 && softSamples is not null)
            {
                // A soft mask of the image's size reduces with it (issue #513), unless its codec delivered less than
                // its header promised: the image's own resolution then keeps both on the GPU. One that cannot be decoded
                // (null samples) folds at no resolution: the image is painted unmasked at its reduction (issue #515).
                reduction = 0;
                samples = image.GetSamplesAt(0);
                if (samples is null)
                {
                    return;
                }

                foldSoft = ImageConverter.FoldsSoftMask(image, samples.Value, out softSamples);
            }
        }

        bool unfoldedSoft = image.SoftMask is not null && !ImageConverter.FoldsSoftMask(image);
        bool unfoldedMask = image.SoftMask is null && image.Mask is not null && !ImageConverter.FoldsMask(image);
        if (unfoldedSoft || unfoldedMask)
        {
            Stop(
                "BackendImageMaskRasterized",
                "An image whose explicit or soft mask has another size than the image (ISO 32000-2 §8.9.6.3, §11.6.5.2) made the software rasterizer draw the tile.");
            return;
        }

        int texture = TextureCache.GetImage(image, _document, defaultColorSpaces, conversion, native, samples, foldSoft, softSamples, reduction, out TextureGrid grid);
        if (texture == 0)
        {
            Stop("BackendImageTooLarge", "An image larger than the largest WebGL texture (ISO 32000-2 §8.9.5) made the software rasterizer draw the tile.");
            return;
        }

        float a = (float)_fillAlpha;
        _color[0] = a;
        _color[1] = a;
        _color[2] = a;
        _color[3] = a;
        DrawUnitSquare(CommandList.Image, texture, grid.ExtentU(image.Geometry.Width), grid.ExtentV(image.Geometry.Height));
    }

    public void FillImageMask(DisplayImageMask mask, in DisplayColor color)
    {
        if (Fallback is not null || !TryGetColor(color, _fillAlpha))
        {
            return;
        }

        // A viewer samples a large stencil drawn small from its 8-bit coverage at a reduction (issue #362), not from every bit.
        int reduction = ImageSamplesPerPixel > 0 ? mask.GetReduction(_toDevice, ImageSamplesPerPixel) : 0;
        int texture = TextureCache.GetMask(mask, reduction, out TextureGrid grid);
        if (texture == 0)
        {
            Stop("BackendImageTooLarge", "A stencil mask larger than the largest WebGL texture (ISO 32000-2 §8.9.6.2) made the software rasterizer draw the tile.");
            return;
        }

        DrawUnitSquare(CommandList.Mask, texture, grid.ExtentU(mask.Width), grid.ExtentV(mask.Height));
    }

    /// <summary>
    /// The reduction an image is drawn at (issue #362): <see cref="DisplayImage.GetReduction"/> under the transform in force, capped by
    /// the image's conversion to RGB; 0 when images are drawn at their own resolution, and for an image with an explicit mask, which the
    /// GPU folds only at the image's own resolution.
    /// </summary>
    private int Reduction(DisplayImage image, PdfDefaultColorSpaces defaults, ColorConversion conversion)
    {
        if (ImageSamplesPerPixel <= 0 || image.MaxReduction == 0 || image.Mask is not null)
        {
            return 0;
        }

        PdfColorConverter converter = _document.GetColorConverter(image.ColorSpace, conversion with { Target = DeviceColorModel.Rgb }, defaults);
        return image.GetReduction(_toDevice, ImageSamplesPerPixel, converter);
    }

    public void BeginAnnotation(in DisplayAnnotation annotation)
    {
        if (Fallback is not null)
        {
            return;
        }

        if (annotation.Opacity < 1 || annotation.BlendMode != BlendMode.Normal)
        {
            Stop(
                "BackendAnnotationRasterized",
                "An annotation appearance composited with opacity or a blend mode (ISO 32000-2 §12.5.5, §11.6.4.4) made the software rasterizer draw the tile.");
            return;
        }

        SaveState();
    }

    public void EndAnnotation()
    {
        if (Fallback is null)
        {
            RestoreState();
        }
    }

    public void DrawGlyphs(in GlyphRun run)
    {
        if (Fallback is not null)
        {
            return;
        }

        ReadOnlySpan<DisplayGlyph> glyphs = run.Glyphs;
        if (run.Fills && TryGetColor(run.FillColor, _fillAlpha))
        {
            _tessellator.Begin(_commands);
            SyncClip();
            int first = _commands.VertexCount;
            for (int i = 0; i < glyphs.Length; i++)
            {
                PathView outline = run.GetOutline(i);
                if (outline.IsEmpty)
                {
                    continue;
                }

                // A run crosses many tiles: a glyph whose fill misses this one is neither flattened nor tessellated.
                Matrix toDevice = run.GetGlyphTransform(i) * _toDevice;
                if (_culler.MissesGlyph(outline, toDevice, 0, 0, _width, _height))
                {
                    continue;
                }

                if (run.Program is { } program)
                {
                    _tessellator.LoadContours(GlyphCache.Get(program, glyphs[i].GlyphId, outline, toDevice, _tessellator), toDevice);
                }
                else
                {
                    _tessellator.Flatten(outline, toDevice, 0.2);
                }

                _tessellator.EmitFill();
            }

            Cover(CommandList.NonZero, first);
        }

        if (run.Strokes && TryGetColor(run.StrokeColor, _strokeAlpha))
        {
            _tessellator.Begin(_commands);
            SyncClip();
            int first = _commands.VertexCount;
            StrokeStyle style = run.StrokeStyle;
            for (int i = 0; i < glyphs.Length; i++)
            {
                PathView outline = run.GetOutline(i);
                if (!outline.IsEmpty)
                {
                    Stroke(outline, run.GetGlyphTransform(i), style, _toDevice);
                }
            }

            Cover(CommandList.Union, first);
        }

        CheckFull();
    }

    public void DrawShading(in DisplayShading shading) =>
        Stop("BackendShadingRasterized", "A shading (ISO 32000-2 §8.7.4.5) made the software rasterizer draw the tile.");

    public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading) =>
        Stop("BackendShadingRasterized", "A shading pattern (ISO 32000-2 §8.7.4) made the software rasterizer draw the tile.");

    public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading) =>
        Stop("BackendShadingRasterized", "A shading pattern (ISO 32000-2 §8.7.4) made the software rasterizer draw the tile.");

    public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern) =>
        Stop("BackendTilingPatternRasterized", "A tiling pattern (ISO 32000-2 §8.7.3) made the software rasterizer draw the tile.");

    public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern) =>
        Stop("BackendTilingPatternRasterized", "A tiling pattern (ISO 32000-2 §8.7.3) made the software rasterizer draw the tile.");

    public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode)
    {
        if (blendMode != BlendMode.Normal)
        {
            Stop("BackendBlendModeRasterized", "A blend mode other than Normal (ISO 32000-2 §11.3.5) made the software rasterizer draw the tile.");
            return;
        }

        _strokeAlpha = Math.Clamp(strokeAlpha, 0, 1);
        _fillAlpha = Math.Clamp(fillAlpha, 0, 1);
    }

    public void SetDeviceParameters(in DisplayDeviceParameters parameters)
    {
        // A composite RGB backend ignores overprint and halftones (§8.6.7, §10.6).
    }

    public void SetSoftMask(in DisplaySoftMask mask)
    {
        if (!mask.IsNone)
        {
            Stop("BackendSoftMaskRasterized", "A soft mask in the graphics state (ISO 32000-2 §11.6.5.1) made the software rasterizer draw the tile.");
        }
    }

    public void DrawGroup(in DisplayGroup group)
    {
        if (Fallback is not null)
        {
            return;
        }

        if (group.BlendMode != BlendMode.Normal)
        {
            Stop("BackendBlendModeRasterized", "A transparency group composited in a blend mode other than Normal (ISO 32000-2 §11.3.5, §11.4) made the software rasterizer draw the tile.");
            return;
        }

        if (group.Opacity >= 1 && group.SoftMask.IsNone && !group.IsKnockout)
        {
            // A plain group composites like its content drawn directly: with only Normal blending (any other blend mode stops the
            // recording) source-over is associative, so isolation changes nothing (§11.4.5); like the Skia backend (#124), the group
            // colour space is left to content that blends (§11.4.7).
            SaveState();
            group.Replay(this);
            RestoreState();
            return;
        }

        _rasterizer ??= new SoftwareRasterizer();
        int length = _width * _height * 4;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            pixels.AsSpan(0, length).Clear();
            using (var layer = new Bitmap(pixels.AsMemory(0, length), _width, _height, _width * 4))
            {
                _rasterizer.Render(group, _document, layer, _device, _ctm, _strokeAlpha, _fillAlpha, BlendMode.Normal);
            }

            Span<byte> rgba = pixels.AsSpan(0, length);
            for (int i = 0; i < length; i += 4)
            {
                (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
            }

            int texture = TextureCache.UploadTemporary(rgba, _width, _height);
            _temporary.Add(texture);
            Report(GroupRasterized);
            SyncClip();
            int first = _commands.TexturedCount;
            _commands.Add(0, 0, 0, 0);
            _commands.Add(_width, 0, 1, 0);
            _commands.Add(_width, _height, 1, 1);
            _commands.Add(0, 0, 0, 0);
            _commands.Add(_width, _height, 1, 1);
            _commands.Add(0, _height, 0, 1);
            _color[0] = 1;
            _color[1] = 1;
            _color[2] = 1;
            _color[3] = 1;
            _commands.Texture(CommandList.Image, texture, first, 6, _color);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    public void DisposeRasterizer() => _rasterizer?.Dispose();

    private void Fill(int rule, bool allowDirect)
    {
        SyncClip();
        int first = _commands.VertexCount;
        if (allowDirect && _tessellator.IsSimpleConvex())
        {
            int count = _tessellator.EmitConvex();
            if (count > 0 && Visible())
            {
                _commands.Paint(CommandList.Solid, first, count, _color);
            }

            return;
        }

        _tessellator.EmitFill();
        Cover(rule, first);
    }

    /// <summary>Writes the triangles since <paramref name="first"/> to the stencil and covers their bounds with the current colour.</summary>
    private void Cover(int rule, int first)
    {
        int count = _commands.VertexCount - first;
        if (count == 0 || !Visible())
        {
            return;
        }

        _commands.Command(CommandList.Stencil, rule, first, count);
        int quad = _commands.VertexCount;
        float left = (float)Math.Max(0, Math.Floor(_tessellator.Left) - 1);
        float top = (float)Math.Max(0, Math.Floor(_tessellator.Top) - 1);
        float right = (float)Math.Min(_width, Math.Ceiling(_tessellator.Right) + 1);
        float bottom = (float)Math.Min(_height, Math.Ceiling(_tessellator.Bottom) + 1);
        _commands.AddQuad(left, top, right, bottom);
        _commands.Paint(CommandList.Cover, quad, 6, _color);
    }

    private bool Visible() =>
        _tessellator.Right >= 0 && _tessellator.Bottom >= 0 && _tessellator.Left <= _width && _tessellator.Top <= _height;

    /// <summary>
    /// Emits the stroke of <paramref name="path"/> (mapped by <paramref name="toUser"/> to user space, then by <paramref name="device"/>
    /// to the target) as union triangles.
    /// </summary>
    private void Stroke(PathView path, in Matrix toUser, in StrokeStyle style, in Matrix device)
    {
        Matrix m = device;
        double sx = Math.Sqrt((m.A * m.A) + (m.B * m.B));
        double sy = Math.Sqrt((m.C * m.C) + (m.D * m.D));
        double max = Math.Max(sx, sy);
        if (max == 0)
        {
            return;
        }

        double width = style.LineWidth;
        double deviceWidth = width * max;
        Matrix toDevice = toUser * device;
        if (!(width > 0) || (style.StrokeAdjustment && deviceWidth < 0.5))
        {
            // §8.4.3.2, §10.7.5: the thinnest line, one device pixel wide.
            _tessellator.Flatten(path, toDevice, 0.2);
            _tessellator.EmitStroke(style, 0.5, Matrix.Identity, 1, device: true);
            return;
        }

        if (style.StrokeAdjustment && double.IsFinite(deviceWidth) && device.TryInvert(out Matrix toPen))
        {
            // §10.7.5: a whole number of pixels, no more than half a pixel from the requested width, edges on pixel boundaries.
            double pixels = Math.Max(1, Math.Round(deviceWidth, MidpointRounding.AwayFromZero));
            _tessellator.Flatten(path, toDevice, 0.2);
            _tessellator.Snap(pixels % 2 == 1 ? 0.5 : 0, toPen);
            _tessellator.EmitStroke(style, pixels / (2 * max), device, max, device: false);
            return;
        }

        _tessellator.Flatten(path, toUser, 0.2 / max);
        _tessellator.EmitStroke(style, width / 2, device, max, device: false);
    }

    /// <summary>Leaves the render to the software rasterizer when its geometry reached the command list's cap.</summary>
    private void CheckFull()
    {
        if (_commands.IsFull)
        {
            Stop("BackendGeometryTooLarge", "A tile needing more vertices than one WebGL render holds made the software rasterizer draw it.");
        }
    }

    /// <summary>
    /// Draws a large fill or stroke from the geometry cache: tessellated once for this scale (without the translation) and reused by
    /// every tile, which draws only the chunks that reach it. False when the path is drawn directly: no cache, a small path, stroke
    /// adjustment (it snaps to this render's pixel grid), coordinates too large for the cache's precision, or not admitted.
    /// </summary>
    private bool TryCached(PathView path, in StrokeStyle style, bool stroke, int rule)
    {
        if (_cache is null || _cache.Budget == 0 || path.Points.Length < GeometryCache.MinPoints || (stroke && style.StrokeAdjustment))
        {
            return false;
        }

        Matrix m = _toDevice;
        ulong hash = stroke ? GeometryCache.Hash(path, style) : GeometryCache.Hash(path);
        var key = new GeometryKey(hash, path.Points.Length, path.Verbs.Length, stroke, m.A, m.B, m.C, m.D);
        GeometryCache.Entry? entry = _cache.Find(key, out bool rejected);
        if (rejected)
        {
            return false;
        }

        entry ??= Build(path, style, stroke, key);
        if (entry is null)
        {
            return false;
        }

        DrawCached(entry, rule);
        return true;
    }

    /// <summary>Tessellates a whole path relative to an anchor near its middle (for float precision) and offers it to the cache.</summary>
    private GeometryCache.Entry? Build(PathView path, in StrokeStyle style, bool stroke, in GeometryKey key)
    {
        GeometryCache cache = _cache!;
        PdfRectangle bounds = path.Bounds;
        var linear = new Matrix(_toDevice.A, _toDevice.B, _toDevice.C, _toDevice.D, 0, 0);
        PathPoint a = linear.Transform(bounds.Left, bounds.Bottom);
        PathPoint b = linear.Transform(bounds.Right, bounds.Top);
        PathPoint c = linear.Transform(bounds.Left, bounds.Top);
        PathPoint d = linear.Transform(bounds.Right, bounds.Bottom);
        double left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        double right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        double top = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        double bottom = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        if (!(right - left <= MaxCachedExtent && bottom - top <= MaxCachedExtent))
        {
            // Floats relative to the anchor would lose more than about 1/16 pixel.
            cache.Reject(key);
            return null;
        }

        double anchorX = Math.Round((left + right) / 2);
        double anchorY = Math.Round((top + bottom) / 2);
        var device = new Matrix(linear.A, linear.B, linear.C, linear.D, -anchorX, -anchorY);
        CommandList scratch = _scratch ??= new CommandList((int)Math.Clamp(cache.Budget / 64, CommandList.BlockVertices, 1 << 26));
        scratch.Reset();
        _tessellator.Begin(scratch);
        if (stroke)
        {
            Stroke(path, Matrix.Identity, style, device);
        }
        else
        {
            _tessellator.Flatten(path, device, 0.2);
            _tessellator.EmitFill();
        }

        _tessellator.Begin(_commands);
        GeometryCache.Entry? entry = null;
        if (scratch.IsFull)
        {
            cache.Reject(key);
        }
        else
        {
            entry = cache.Add(key, scratch, anchorX, anchorY);
        }

        scratch.Trim();
        return entry;
    }

    /// <summary>Draws the chunks of a cached path that reach this render, moved into place, then covers their bounds.</summary>
    private void DrawCached(GeometryCache.Entry entry, int rule)
    {
        SyncClip();
        double offsetX = entry.AnchorX + _toDevice.E;
        double offsetY = entry.AnchorY + _toDevice.F;
        float minX = (float)(-offsetX - 1);
        float minY = (float)(-offsetY - 1);
        float maxX = (float)(_width - offsetX + 1);
        float maxY = (float)(_height - offsetY + 1);
        float[] bounds = entry.Bounds;
        int chunks = bounds.Length / 4;
        int run = -1;
        float left = float.MaxValue;
        float top = float.MaxValue;
        float right = float.MinValue;
        float bottom = float.MinValue;
        bool any = false;
        for (int c = 0; c <= chunks; c++)
        {
            int i = 4 * c;
            if (c < chunks && bounds[i] <= maxX && bounds[i + 2] >= minX && bounds[i + 1] <= maxY && bounds[i + 3] >= minY)
            {
                run = run < 0 ? c : run;
                left = Math.Min(left, bounds[i]);
                top = Math.Min(top, bounds[i + 1]);
                right = Math.Max(right, bounds[i + 2]);
                bottom = Math.Max(bottom, bounds[i + 3]);
                continue;
            }

            if (run >= 0)
            {
                int first = run * GeometryCache.ChunkVertices;
                int count = Math.Min(c * GeometryCache.ChunkVertices, entry.Vertices) - first;
                _commands.StencilFromCache(rule, entry.Id, first, count, (float)offsetX, (float)offsetY);
                any = true;
                run = -1;
            }
        }

        if (!any)
        {
            return;
        }

        int quad = _commands.VertexCount;
        float coverLeft = (float)Math.Max(0, Math.Floor(left + offsetX) - 1);
        float coverTop = (float)Math.Max(0, Math.Floor(top + offsetY) - 1);
        float coverRight = (float)Math.Min(_width, Math.Ceiling(right + offsetX) + 1);
        float coverBottom = (float)Math.Min(_height, Math.Ceiling(bottom + offsetY) + 1);
        _commands.AddQuad(coverLeft, coverTop, coverRight, coverBottom);
        _commands.Paint(CommandList.Cover, quad, 6, _color);
    }

    /// <summary>
    /// Draws the unit square textured with <paramref name="texture"/>, whose first <paramref name="extentU"/> × <paramref name="extentV"/>
    /// it covers: 1 × 1 at the image's own resolution; less for reduced samples, whose last column and row reach past the unit square.
    /// </summary>
    private void DrawUnitSquare(int op, int texture, float extentU, float extentV)
    {
        SyncClip();
        int first = _commands.TexturedCount;
        PathPoint p00 = _toDevice.Transform(0, 0);
        PathPoint p10 = _toDevice.Transform(1, 0);
        PathPoint p11 = _toDevice.Transform(1, 1);
        PathPoint p01 = _toDevice.Transform(0, 1);
        double left = Math.Min(Math.Min(p00.X, p10.X), Math.Min(p11.X, p01.X));
        double right = Math.Max(Math.Max(p00.X, p10.X), Math.Max(p11.X, p01.X));
        double top = Math.Min(Math.Min(p00.Y, p10.Y), Math.Min(p11.Y, p01.Y));
        double bottom = Math.Max(Math.Max(p00.Y, p10.Y), Math.Max(p11.Y, p01.Y));
        if (right < 0 || bottom < 0 || left > _width || top > _height)
        {
            return;
        }

        // Image space: the first row is at the top of the unit square (§8.9.4), so user (x, y) samples the texture at (x, 1 - y).
        _commands.Add((float)p00.X, (float)p00.Y, 0, extentV);
        _commands.Add((float)p10.X, (float)p10.Y, extentU, extentV);
        _commands.Add((float)p11.X, (float)p11.Y, extentU, 0);
        _commands.Add((float)p00.X, (float)p00.Y, 0, extentV);
        _commands.Add((float)p11.X, (float)p11.Y, extentU, 0);
        _commands.Add((float)p01.X, (float)p01.Y, 0, 0);
        _commands.Texture(op, texture, first, 6, _color);
    }

    /// <summary>Brings the stencil's clip in line with the current state: appends new clip paths, or resets and replays them all.</summary>
    private void SyncClip()
    {
        int common = 0;
        while (common < _appliedCount && common < _clipCount && _applied[common] == _clips[common].Id)
        {
            common++;
        }

        if (common == _appliedCount && common == _clipCount)
        {
            return;
        }

        if (common < _appliedCount)
        {
            _commands.Command(CommandList.ClipReset);
            common = 0;
        }

        if (_applied.Length < _clipCount)
        {
            Array.Resize(ref _applied, Math.Max(_clipCount, _applied.Length * 2));
        }

        for (int i = common; i < _clipCount; i++)
        {
            ClipPath clip = _clips[i];
            _commands.Command(CommandList.Clip, clip.Rule, clip.First, clip.Count);
            _applied[i] = clip.Id;
        }

        _appliedCount = _clipCount;
    }

    /// <summary>Converts a colour to premultiplied RGBA with <paramref name="alpha"/>; false when it paints nothing (Separation None).</summary>
    private bool TryGetColor(in DisplayColor color, double alpha)
    {
        if (_converter is null || !ReferenceEquals(_space, color.ColorSpace) || !ReferenceEquals(_defaults, color.DefaultColorSpaces) || _conversion != color.Conversion)
        {
            _space = color.ColorSpace;
            _defaults = color.DefaultColorSpaces;
            _conversion = color.Conversion;
            _converter = _document.GetColorConverter(color.ColorSpace, color.Conversion with { Target = DeviceColorModel.Rgb }, color.DefaultColorSpaces);
        }

        if (_converter.PaintsNothing || alpha <= 0)
        {
            return false;
        }

        Span<float> rgb = stackalloc float[4];
        _converter.Convert(color.Components, rgb);
        float a = (float)alpha;
        _color[0] = Channel(rgb[0]) * a;
        _color[1] = Channel(rgb[1]) * a;
        _color[2] = Channel(rgb[2]) * a;
        _color[3] = a;
        return true;
    }

    // The software rasterizer paints 8-bit colours: quantize the same way so flat areas match exactly.
    private static float Channel(float value) => (byte)((Math.Clamp(value, 0f, 1f) * 255f) + 0.5f) / 255f;

    private void Stop(string code, string message)
    {
        if (Fallback is not null)
        {
            return;
        }

        Fallback = new Diagnostic(code, DiagnosticSeverity.Information, message);
        _stop.Cancel();
    }

    private void Report(Diagnostic diagnostic)
    {
        foreach (Diagnostic known in _diagnostics)
        {
            if (known.Code == diagnostic.Code)
            {
                return;
            }
        }

        _diagnostics.Add(diagnostic);
    }

    /// <summary>The widest a cached path may be in device pixels: its float coordinates then keep about 1/16 pixel.</summary>
    private const double MaxCachedExtent = 1 << 20;

    private readonly record struct Saved(Matrix Ctm, int ClipCount, double StrokeAlpha, double FillAlpha);

    private readonly record struct ClipPath(int First, int Count, int Rule, int Id);
}
