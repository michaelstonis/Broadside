using Broadside.Graphics;
using Broadside.Rendering;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>rasterize-page</c> target (issue #109): opens the input as a whole file and renders its first two pages' display lists
/// with the software rasterizer into small transparent bitmaps, twice and once more from a list built again, at a scale and
/// quarter turn chosen from the input length.
/// Unlike <c>rasterize</c>, whose content has no resources, names resolve here, so the shadings of <c>sh</c> and shading patterns
/// (their coordinates, radii, Domain, Extend, Background, BBox and functions, mutated from the <c>shading-*</c> and
/// <c>pattern-*</c> corpus files; since #110 also function-based shadings and triangle meshes, since #111 patch meshes, their
/// Matrix, mesh data and Decode), forms, image XObjects and Type 3 glyph descriptions (issue #108, from the <c>text-type3*</c>
/// files: each description built once per list and replayed at every show) reach the rasterizer, and so do the annotation and
/// form-field layers (issue #98: appearances, flags, NoZoom/NoRotate placement, opacity layers) for the view or the print intent,
/// for half the inputs with images decoded at the resolution drawn (issue #362).
/// The first page is also rendered with overprint preview (issue #227: colourant planes, spot colourants, OP/op/OPM), twice.
/// Invariants: nothing throws besides an unreadable input; no colour channel exceeds its alpha; a list rendered twice, and a second
/// list built from the same page (the display-list cache is off, issue #103), render identically.
/// </summary>
/// <remarks>ADR 0006; ISO 32000-2 §9.6.4, §8.7.4.1, §8.7.4.3, §8.7.4.5.2 to §8.7.4.5.8, §8.9.4, §10.7.4.</remarks>
internal static class RasterizePageTarget
{
    private const int Size = 48;

    // Small limits keep a mutated image, stream or mesh from costing gigabytes.
    private static readonly PdfEngine Engine = new(new PdfOptions().WithMaxImagePixels(1 << 16).WithMaxDecodedLength(1 << 20).WithMaxMeshVertices(1 << 14).WithDisplayListCacheBudget(0));
    // Forms that paint each other many times run at most 1 MiB of nested content, like the 1 MiB stream limit: at the 64 MiB default a
    // 120 KB file of text and inline images in such forms takes seconds per list and over a gigabyte of memory (fifth 1.1.0-rc.1 run).
    // Round 7 (issue #989) lowered it to 128 KiB: a 127 KB file of 37 forms painted 108 times, shown in clipping and stroking text
    // modes, builds up to five lists per input, each with its full nested limit of text, in 2 s uninstrumented at 1 MiB. That work is
    // linear in the glyphs and within every library limit, so it is the harness that runs less of it.
    private static readonly Content.ContentOptions Options = new Content.ContentOptions().WithMaxNestedContentLength(1 << 17);

    /// <summary>
    /// The most glyphs, over the pages drawn, past which the target renders nothing more after the first list (fuzz round 7, issue
    /// #989): the second render, the rebuilt list and the overprint preview each cost as much again, linearly in the glyphs.
    /// </summary>
    private const long MaxGlyphs = 1 << 16;

    public static void Target(ReadOnlySpan<byte> data)
    {
        using PdfDocument? document = FuzzTargets.OpenOrNull(data, Engine);
        if (document is null)
        {
            return;
        }

        double scale = (1 + (data.Length % 8)) / 32.0;
        Matrix device = (data.Length / 8 % 4) switch
        {
            1 => new Matrix(0, scale, scale, 0, 0, 0),
            2 => new Matrix(-scale, 0, 0, scale, Size, 0),
            3 => new Matrix(0, -scale, -scale, 0, Size, Size),
            _ => new Matrix(scale, 0, 0, -scale, 0, Size),
        };

        // Issue #98: the annotation and form-field layers too, for the screen or for printing; NoZoom/NoRotate pivot them.
        DisplayIntent intent = data.Length / 32 % 2 == 0 ? DisplayIntent.View : DisplayIntent.Print;

        // Issue #104: any combination of the anti-aliasing switches (print lists also select DefaultForPrinting alternates).
        var antiAliasing = (AntiAliasing)(data.Length / 64 % 8);
        // Issue #362: half the inputs render as a viewer does, decoding images that reduce at the resolution drawn (the lists are
        // the same; each reduction is decoded once and the renders still agree).
        using var rasterizer = new SoftwareRasterizer { ScaledImageDecode = data.Length / 512 % 2 == 1 };
        using var first = new Bitmap(Size, Size);
        using var second = new Bitmap(Size, Size);
        using var rebuilt = new Bitmap(Size, Size);
        long glyphs = 0;
        for (int index = 0; index < Math.Min(2, document.Pages.Count); index++)
        {
            DisplayList list = document.Pages[index].CreateDisplayList(DisplayLayers.All, intent, Options);
            rasterizer.Render(list, first, device, antiAliasing);
            glyphs += list.Glyphs.Length;
            if (glyphs > MaxGlyphs)
            {
                return;
            }

            rasterizer.Render(list, second, device, antiAliasing);
            rasterizer.Render(document.Pages[index].CreateDisplayList(DisplayLayers.All, intent, Options), rebuilt, device, antiAliasing);
        }

        ReadOnlySpan<byte> pixels = first.Pixels;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte alpha = pixels[i + 3];
            Check(pixels[i] <= alpha && pixels[i + 1] <= alpha && pixels[i + 2] <= alpha, "a colour channel exceeds its alpha");
        }

        Check(pixels.SequenceEqual(second.Pixels), "two renders of one list differ");
        Check(pixels.SequenceEqual(rebuilt.Pixels), "two lists built from one page render differently");

        // Issue #227: the first page again with overprint preview (colourant planes, spot colourants, the OP/op/OPM state), scaled
        // to fit the bitmap; the result is opaque and the same twice.
        if (document.Pages.Count > 0 && PreviewOptions(document.Pages[0]) is { } preview)
        {
            rasterizer.Render(document.Pages[0], first, preview);
            rasterizer.Render(document.Pages[0], second, preview);
            Check(first.Pixels.SequenceEqual(second.Pixels), "two overprint previews of one page differ");
        }
    }

    private static RenderOptions? PreviewOptions(PdfPage page)
    {
        PdfRectangle crop = page.CropBox;
        double extent = Math.Max(crop.Width, crop.Height) * page.UserUnit;
        double scale = Size / 2.0 / extent;
        if (!(extent > 0) || !double.IsFinite(extent) || !double.IsFinite(scale) || !(scale > 0))
        {
            return null;
        }

        // The preview's build runs at most the nested content of the lists above: at the 64 MiB default a 130 KB file of text clips and
        // inline images in forms painted many times took two seconds and a gigabyte per preview (sixth 1.1.0-rc.1 run).
        var options = new RenderOptions { Scale = scale, OverprintPreview = true, MaxNestedContentLength = Options.MaxNestedContentLength };
        PixelSize size = options.GetPixelSize(page);
        return size.Width <= Size && size.Height <= Size ? options : null;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
