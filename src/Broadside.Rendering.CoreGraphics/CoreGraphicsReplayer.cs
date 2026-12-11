using System.Runtime.InteropServices;
using Broadside.Diagnostics;
using Broadside.Graphics;
using CoreGraphics;

namespace Broadside.Rendering.CoreGraphics;

/// <summary>
/// The backend <see cref="CoreGraphicsBackend"/> replays display lists through: the PDF graphics state kept beside the context's,
/// paths handed to CoreGraphics, colours converted by the document's colour management.
/// </summary>
/// <remarks>
/// <para>
/// Transforms: <see cref="SetTransform"/> replaces the CTM, which CoreGraphics cannot do (its transform only concatenates), so the
/// CTM is kept here. Fills and clips are built from points mapped to the context's user space here, under the context's own
/// transform; strokes concatenate the CTM for the one stroke inside a saved state, because the pen is in the stroke's user space.
/// </para>
/// <para>
/// Nothing is allocated per operation: points go to the context one call at a time, colours through a buffer kept for the
/// backend's lifetime, strokes through <see cref="CoreGraphicsStroker"/>'s kept arrays.
/// </para>
/// </remarks>
internal sealed partial class CoreGraphicsReplayer : IRenderingBackend, IDisposable
{
    /// <summary>Mapped coordinates are kept within ±2^40 units, as the software rasterizer keeps its device coordinates.</summary>
    internal const double CoordinateLimit = 1099511627776.0;

    private static readonly CGColorSpace Srgb = CGColorSpace.CreateSrgb() ?? throw new PlatformNotSupportedException("CoreGraphics has no sRGB colour space.");

    private readonly nfloat[] _color = new nfloat[4];
    private readonly CoreGraphicsStroker _stroker = new();
    private readonly PathCuller _culler = new();
    private SavedState[] _stack = new SavedState[16];
    private int _depth;
    private Matrix _device;
    private Matrix _ctm;
    private Matrix _toDevice;
    private CGContext? _context;
    private PdfDocument? _document;

    private PdfColorSpace? _space;
    private ColorConversion _conversion;
    private PdfDefaultColorSpaces? _defaults;
    private PdfColorConverter? _converter;
    private ReportedKinds _reported;

    /// <summary>Initializes a backend with its own image and shading caches.</summary>
    public CoreGraphicsReplayer()
    {
        _images = new ImageCache();
        _shadings = new ShadingCache();
    }

    /// <summary>The kinds of diagnostic a replay reports once each.</summary>
    [Flags]
    private enum ReportedKinds
    {
        None = 0,
        ImageTooLarge = 1,
        ShadingUnsupported = 2,
        MeshRasterized = 4,
        TilingApproximated = 8,
        KnockoutRasterized = 16,
        ColorSpaceRasterized = 32,
        NonIsolatedRasterized = 64,
        NonIsolatedApproximated = 128,
        SoftMaskRasterized = 256,
        GroupApproximated = 512,
    }

    /// <summary>Replays <paramref name="list"/> onto <paramref name="context"/>, leaving its graphics state as it was.</summary>
    public void Replay(DisplayList list, CGContext context, in Matrix device)
    {
        _context = context;
        _document = list.Document;
        _device = device;
        _ctm = Matrix.Identity;
        _toDevice = device;
        _depth = 0;
        BeginCompositing();
        BeginImages(context, list.Document);
        BeginShadings(context);

        // The text matrix is the context's but not part of its graphics state: kept here and put back, as glyphs replace it.
        CGAffineTransform textMatrix = context.TextMatrix;
        context.SaveState();
        try
        {
            context.SetFillColorSpace(Srgb);
            context.SetStrokeColorSpace(Srgb);
            context.SetShouldAntialias(true);

            // Glyphs drawn natively are anti-aliased like paths: grey-scale coverage (no LCD smoothing, which also thickens stems) at
            // their exact position (no quantization of the origin to a fraction of a pixel).
            context.SetShouldSmoothFonts(false);
            context.SetShouldSubpixelPositionFonts(true);
            SetShouldSubpixelQuantizeFonts(context.Handle, false);
            list.Replay(this);
        }
        finally
        {
            EndMaskedPaint();
            for (; _depth > 0; _depth--)
            {
                EndLayerAt(_depth);
                context.RestoreState();
            }

            context.RestoreState();
            context.TextMatrix = textMatrix;
            _context = null;
            _document = null;
            _space = null;
            _defaults = null;
            _converter = null;
        }
    }

    public void SaveState()
    {
        if (_depth == _stack.Length)
        {
            Array.Resize(ref _stack, _stack.Length * 2);
        }

        _stack[_depth++] = new SavedState(_ctm, _toDevice, _compositing, _softMask);
        _context!.SaveState();
    }

    public void RestoreState()
    {
        if (_depth > 0)
        {
            SavedState saved = _stack[--_depth];
            _ctm = saved.Ctm;
            _toDevice = saved.ToDevice;
            _compositing = saved.Compositing;
            _softMask = saved.Mask;
            _context!.RestoreState();
        }
    }

    public void SetTransform(in Matrix transform)
    {
        _ctm = transform;
        _toDevice = transform * _device;
    }

    private void FillPathCore(PathView path, FillRule rule, in DisplayColor color)
    {
        if (path.IsEmpty || _compositing.FillAlpha == 0 || !TryLoadColor(color, _compositing.FillAlpha))
        {
            return;
        }

        CGContext context = _context!;
        path = CullFill(context, path);
        if (path.IsEmpty)
        {
            return;
        }

        context.SetFillColor(_color);
        context.BeginPath();
        AddMappedPath(context, path);
        if (rule == FillRule.EvenOdd)
        {
            context.EOFillPath();
        }
        else
        {
            context.FillPath();
        }
    }

    private void StrokePathCore(PathView path, in StrokeStyle style, in DisplayColor color)
    {
        if (path.IsEmpty || _compositing.StrokeAlpha == 0 || !TryLoadColor(color, _compositing.StrokeAlpha))
        {
            return;
        }

        _context!.SetStrokeColor(_color);
        _stroker.Stroke(_context, CullStroke(_context, path, style), style, _toDevice);
    }

    public void IntersectClip(PathView path, FillRule rule)
    {
        CGContext context = _context!;
        path = CullClip(context, path);
        context.BeginPath();
        if (!AddMappedPath(context, path))
        {
            // §8.5.4: a path that encloses nothing leaves nothing inside the clip.
            context.ClipToRect(CGRect.Empty);
            return;
        }

        if (rule == FillRule.EvenOdd)
        {
            context.EOClip();
        }
        else
        {
            context.Clip();
        }
    }

    /// <summary>Gets the culler of this backend's paths.</summary>
    public PathCuller Culler => _culler;

    /// <summary>
    /// Gets the transform from user space to the context's device pixels and the device bounds of its clip, for
    /// <see cref="PathCuller"/>; false when the clip is not bounded.
    /// </summary>
    private bool TryGetCullFrame(CGContext context, out Matrix toPixels, out double left, out double top, out double right, out double bottom)
    {
        CGRect clip = context.GetClipBoundingBox();
        CGAffineTransform ctm = context.GetCTM();
        var device = new Matrix(ctm.A, ctm.B, ctm.C, ctm.D, ctm.Tx, ctm.Ty);
        toPixels = _toDevice * device;
        PathPoint a = device.Transform(clip.Left, clip.Top);
        PathPoint b = device.Transform(clip.Right, clip.Top);
        PathPoint c = device.Transform(clip.Right, clip.Bottom);
        PathPoint d = device.Transform(clip.Left, clip.Bottom);
        left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        top = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        bottom = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        return !clip.IsNull() && !clip.IsInfinite() && double.IsFinite(left + top + right + bottom);
    }

    /// <summary>Returns the subpaths of <paramref name="path"/> whose fill can reach the clip (<see cref="PathCuller.Fill"/>).</summary>
    private PathView CullFill(CGContext context, PathView path) =>
        TryGetCullFrame(context, out Matrix toPixels, out double left, out double top, out double right, out double bottom)
            ? _culler.Fill(path, toPixels, left, top, right, bottom)
            : path;

    /// <summary>Returns the subpaths of <paramref name="path"/> that can reach the clip, for a clip (<see cref="PathCuller.Clip"/>).</summary>
    private PathView CullClip(CGContext context, PathView path) =>
        TryGetCullFrame(context, out Matrix toPixels, out double left, out double top, out double right, out double bottom)
            ? _culler.Clip(path, toPixels, left, top, right, bottom)
            : path;

    /// <summary>Returns the pieces of <paramref name="path"/> whose stroke can reach the clip (<see cref="PathCuller.Stroke"/>).</summary>
    private PathView CullStroke(CGContext context, PathView path, in StrokeStyle style) =>
        TryGetCullFrame(context, out Matrix toPixels, out double left, out double top, out double right, out double bottom)
            ? _culler.Stroke(path, style, toPixels, left, top, right, bottom)
            : path;

    /// <summary>Releases the fonts, kept images, shadings and pattern tiles; the backend can render again afterwards.</summary>
    public void Dispose()
    {
        ClearFonts();
        ClearTiles();
        _cellBackend?.Dispose();
        if (_owner is null)
        {
            DisposeTransparency();
            _images.Dispose();
            _shadings.Dispose();
        }
    }

    /// <summary>Adds <paramref name="diagnostic"/> the first time a replay meets its kind (never silently).</summary>
    private void Report(ReportedKinds kind, Diagnostic diagnostic)
    {
        if ((_reported & kind) == 0)
        {
            _reported |= kind;
            Diagnostics.Add(diagnostic);
        }
    }

    private static nfloat Quantize(float value) => (nfloat)(MathF.Round(Math.Clamp(value, 0f, 1f) * 255f) / 255f);

    /// <summary>
    /// Converts <paramref name="color"/> to sRGB into the colour buffer, with <paramref name="alpha"/> (the constant alpha, 0 to 255) as
    /// its alpha (§11.6.4.4); false when it paints nothing (Separation None).
    /// </summary>
    private bool TryLoadColor(in DisplayColor color, byte alpha)
    {
        if (_converter is null || !ReferenceEquals(_space, color.ColorSpace) || !ReferenceEquals(_defaults, color.DefaultColorSpaces) || _conversion != color.Conversion)
        {
            _space = color.ColorSpace;
            _defaults = color.DefaultColorSpaces;
            _conversion = color.Conversion;
            _converter = _document!.GetColorConverter(color.ColorSpace, color.Conversion with { Target = DeviceColorModel.Rgb }, color.DefaultColorSpaces);
        }

        if (_converter.PaintsNothing)
        {
            return false;
        }

        Span<float> rgb = stackalloc float[4];
        _converter.Convert(color.Components, rgb);

        // The golden images hold 8-bit colours; giving CoreGraphics the same 8-bit values keeps its rounding out of the comparison.
        _color[0] = Quantize(rgb[0]);
        _color[1] = Quantize(rgb[1]);
        _color[2] = Quantize(rgb[2]);
        _color[3] = (nfloat)(alpha / 255.0);
        return true;
    }

    /// <summary>
    /// Adds <paramref name="path"/> to the context's current path for a fill or clip, mapped by the current transform to the context's
    /// user space. A lone moveto adds nothing; a degenerate subpath (one point, with at least one segment or a close) adds the device
    /// pixel under that point instead (§8.5.3.3.1).
    /// </summary>
    /// <returns>Whether anything was added.</returns>
    private bool AddMappedPath(CGContext context, PathView path) => AddMappedPath(context, path, _toDevice, degenerateDots: true);

    /// <summary>
    /// Adds <paramref name="path"/> mapped by <paramref name="m"/>; a degenerate subpath adds its device pixel only when
    /// <paramref name="degenerateDots"/> (path objects, §8.5.3.3.1), and nothing for a glyph outline, whose single-point contours
    /// (TrueType anchors) paint nothing.
    /// </summary>
    /// <returns>Whether anything was added.</returns>
    private static bool AddMappedPath(CGContext context, PathView path, in Matrix m, bool degenerateDots)
    {
        ReadOnlySpan<PathVerb> verbs = path.Verbs;
        ReadOnlySpan<PathPoint> points = path.Points;
        bool added = false;
        int verb = 0;
        int p = 0;
        while (verb < verbs.Length)
        {
            if (verbs[verb] != PathVerb.MoveTo)
            {
                // A path begins with a moveto; anything before one is skipped.
                p += PointCount(verbs[verb++]);
                continue;
            }

            int start = p;
            int end = verb + 1;
            int q = p + 1;
            bool degenerate = true;
            while (end < verbs.Length && verbs[end] != PathVerb.MoveTo)
            {
                int count = PointCount(verbs[end]);
                for (int k = 0; k < count; k++)
                {
                    degenerate &= points[q + k] == points[start];
                }

                q += count;
                end++;
            }

            bool segments = end > verb + 1;
            if (!degenerate)
            {
                PathPoint first = Map(m, points[start]);
                context.MoveTo((nfloat)first.X, (nfloat)first.Y);
                for (int index = verb + 1, r = p + 1; index < end; r += PointCount(verbs[index]), index++)
                {
                    Emit(context, verbs[index], points, r, m);
                }

                added = true;
            }
            else if (segments && degenerateDots)
            {
                PathPoint point = Map(m, points[start]);
                context.AddRect(new CGRect(Math.Floor(point.X), Math.Floor(point.Y), 1, 1));
                added = true;
            }

            verb = end;
            p = q;
        }

        return added;
    }

    /// <summary>Maps a point to the context's space, clamped to <see cref="CoordinateLimit"/> (NaN, from infinite input, to 0).</summary>
    internal static PathPoint Map(in Matrix m, PathPoint point)
    {
        PathPoint mapped = m.Transform(point);
        return new PathPoint(Clamp(mapped.X), Clamp(mapped.Y));
    }

    private static double Clamp(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, -CoordinateLimit, CoordinateLimit);

    private static int PointCount(PathVerb verb) => verb switch
    {
        PathVerb.MoveTo or PathVerb.LineTo => 1,
        PathVerb.QuadTo => 2,
        PathVerb.CubicTo => 3,
        _ => 0,
    };

    private static void Emit(CGContext context, PathVerb verb, ReadOnlySpan<PathPoint> points, int p, in Matrix m)
    {
        switch (verb)
        {
            case PathVerb.LineTo:
                PathPoint point = Map(m, points[p]);
                context.AddLineToPoint((nfloat)point.X, (nfloat)point.Y);
                break;
            case PathVerb.QuadTo:
                PathPoint control = Map(m, points[p]);
                PathPoint end = Map(m, points[p + 1]);
                context.AddQuadCurveToPoint((nfloat)control.X, (nfloat)control.Y, (nfloat)end.X, (nfloat)end.Y);
                break;
            case PathVerb.CubicTo:
                PathPoint c1 = Map(m, points[p]);
                PathPoint c2 = Map(m, points[p + 1]);
                PathPoint to = Map(m, points[p + 2]);
                context.AddCurveToPoint((nfloat)c1.X, (nfloat)c1.Y, (nfloat)c2.X, (nfloat)c2.Y, (nfloat)to.X, (nfloat)to.Y);
                break;
            case PathVerb.Close:
                context.ClosePath();
                break;
        }
    }
}
