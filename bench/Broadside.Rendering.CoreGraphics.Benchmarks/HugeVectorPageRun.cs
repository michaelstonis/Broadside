using System.Runtime.InteropServices;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.CoreGraphics;
using CoreGraphics;

namespace Broadside.Benchmarks;

/// <summary>
/// The huge-vector-page tile run (docs/benchmarks/huge-vector-page.md) for the CoreGraphics backend, which only runs in a macOS app:
/// <c>--huge-vector-page path/to/contour-map.pdf [--runs 5] [--hash file]</c> times the tile set with path culling off and on and
/// compares every hashed tile both ways, through the harness's shared <see cref="HugeVectorTiles"/>.
/// </summary>
internal static class HugeVectorPageRun
{
    public static int Run(string[] args)
    {
        string file = args[1];
        int runs = 5;
        string? hashFile = null;
        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--runs":
                    runs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "--hash":
                    hashFile = args[++i];
                    break;
            }
        }

        using PdfDocument document = PdfDocument.Open(File.ReadAllBytes(file));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        using var renderer = new CoreGraphicsTiles(list);
        using var oracle = new SoftwareOracle(list);
        int differing = HugeVectorTiles.Run(Console.Out, page, runs, renderer, hashFile, oracle);
        Console.WriteLine();
        Console.WriteLine(differing == 0 ? "Every hashed tile is identical with and without culling." : $"{differing} hashed tiles differ with and without culling.");
        return 0;
    }

    /// <summary>The CoreGraphics backend drawing a tile into a BGRA bitmap context with y down, cleared to white.</summary>
    private sealed class CoreGraphicsTiles : ITileRenderer, IDisposable
    {
        private readonly DisplayList _list;
        private readonly CoreGraphicsBackend _backend = new();
        private readonly byte[] _pixels = new byte[HugeVectorTiles.TileSize * HugeVectorTiles.TileSize * 4];
        private readonly GCHandle _pin;
        private readonly CGBitmapContext _context;

        public CoreGraphicsTiles(DisplayList list)
        {
            _list = list;
            _pin = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
            using CGColorSpace space = CGColorSpace.CreateSrgb()!;
            const int Size = HugeVectorTiles.TileSize;
            _context = new CGBitmapContext(_pin.AddrOfPinnedObject(), Size, Size, 8, Size * 4, space, CGBitmapFlags.PremultipliedFirst | CGBitmapFlags.ByteOrder32Little);
            _context.ConcatCTM(new CGAffineTransform(1, 0, 0, -1, 0, Size));
        }

        public string Name => "coregraphics";

        public bool Cull
        {
            set => _backend.CullPaths = value;
        }

        public ReadOnlySpan<byte> Pixels => _pixels;

        public void Render(in Matrix tileTransform)
        {
            _pixels.AsSpan().Fill(255);
            _backend.Render(_list, _context, tileTransform);
            _context.Flush();
        }

        public void Dispose()
        {
            _context.Dispose();
            _backend.Dispose();
            _pin.Free();
        }
    }

    /// <summary>The software rasterizer, the reference the CoreGraphics tiles are compared with.</summary>
    private sealed class SoftwareOracle(DisplayList list) : ITileRenderer, IDisposable
    {
        private readonly SoftwareRasterizer _rasterizer = new();
        private readonly Bitmap _tile = new(HugeVectorTiles.TileSize, HugeVectorTiles.TileSize);

        public string Name => "software";

        public bool Cull
        {
            set
            {
            }
        }

        public ReadOnlySpan<byte> Pixels => _tile.Pixels;

        public void Render(in Matrix tileTransform)
        {
            _tile.Pixels.Fill(255);
            _rasterizer.Render(list, _tile, tileTransform);
        }

        public void Dispose()
        {
            _rasterizer.Dispose();
            _tile.Dispose();
        }
    }
}
