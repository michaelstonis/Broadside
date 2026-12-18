using System.Runtime.InteropServices;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.CoreGraphics;
using CoreGraphics;

namespace Broadside.Benchmarks;

/// <summary>
/// The text- and image-heavy page tile run (docs/benchmarks/text-and-image-pages.md) for the CoreGraphics backend, which only runs in a
/// macOS app: <c>--text-image-pages file.pdf#index ... [--runs 3] [--image-cache-mib 64]</c> times the viewport at each zoom when the document is opened, when
/// zooming in and on a redraw, through the harness's shared <see cref="PageTileRun"/>. The paints are not timed by kind here.
/// </summary>
internal static class TextImagePagesRun
{
    public static int Run(string[] args)
    {
        int runs = 3;
        var pages = new List<PageSpec>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--runs")
            {
                runs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            }
            else if (args[i] == "--image-cache-mib")
            {
                PageTileRun.Options = new PdfOptions().WithImageCacheBudget(
                    long.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture) << 20);
            }
            else
            {
                pages.Add(PageSpec.Parse(args[i]));
            }
        }

        PageTileRun.WriteHeader(Console.Out);
        foreach (PageSpec spec in pages)
        {
            PageTileRun.Run(Console.Out, spec, runs, static list => new CoreGraphicsPageTiles(list));
        }

        return 0;
    }

    /// <summary>The CoreGraphics backend drawing a tile into a BGRA bitmap context with y down, cleared to white, images decoded at the size drawn.</summary>
    private sealed class CoreGraphicsPageTiles : IPageTiles
    {
        private readonly DisplayList _list;
        private readonly CoreGraphicsBackend _backend = new() { ScaledImageDecode = true };
        private readonly byte[] _pixels = new byte[HugeVectorTiles.TileSize * HugeVectorTiles.TileSize * 4];
        private readonly GCHandle _pin;
        private readonly CGBitmapContext _context;

        public CoreGraphicsPageTiles(DisplayList list)
        {
            _list = list;
            _pin = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
            using CGColorSpace space = CGColorSpace.CreateSrgb()!;
            const int size = HugeVectorTiles.TileSize;
            _context = new CGBitmapContext(_pin.AddrOfPinnedObject(), size, size, 8, size * 4, space, CGBitmapFlags.PremultipliedFirst | CGBitmapFlags.ByteOrder32Little);
            _context.ConcatCTM(new CGAffineTransform(1, 0, 0, -1, 0, size));
        }

        public string Name => "coregraphics";

        public bool HasStages => false;

        public void Render(in Matrix tileTransform)
        {
            _pixels.AsSpan().Fill(255);
            _backend.Render(_list, _context, tileTransform);
            _context.Flush();
        }

        public void RenderStaged(in Matrix tileTransform, StageTimer timer) => Render(tileTransform);

        public string TakeCounters() => "-";

        public void Dispose()
        {
            _context.Dispose();
            _backend.Dispose();
            _pin.Free();
        }
    }
}
