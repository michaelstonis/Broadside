using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Broadside.Graphics;
using Broadside.Rendering;

namespace Broadside.Benchmarks;

/// <summary>One backend drawing 256-pixel tiles of a cached display list, with its path culling switchable (docs/benchmarks/huge-vector-page.md).</summary>
internal interface ITileRenderer
{
    /// <summary>Gets the backend's name, as the tables print it.</summary>
    string Name { get; }

    /// <summary>Sets whether the backend culls paths to the tile (<c>PathCuller</c>): off is the "before", on the "after".</summary>
    bool Cull { set; }

    /// <summary>Clears the tile and draws the list under <paramref name="tileTransform"/> (default user space to the tile's pixels).</summary>
    void Render(in Matrix tileTransform);

    /// <summary>Gets the tile's pixels after the last <see cref="Render"/>.</summary>
    ReadOnlySpan<byte> Pixels { get; }
}

/// <summary>
/// The tile set of the huge-vector-page harness, shared by <c>bench/Broadside.HugeVectorPage</c> (software, Skia) and the CoreGraphics
/// benchmark app (linked as source): every 256-pixel tile a 1280 x 900 CSS-pixel viewport at device pixel ratio 2 shows, centered on
/// the page, at the placeholder scale, fit, 100 %, 400 % and 1600 %.
/// </summary>
internal static class HugeVectorTiles
{
    public const int TileSize = 256;
    public const int ViewportWidth = 2560;
    public const int ViewportHeight = 1800;

    /// <summary>The zoom levels: name and scale in pixels per point.</summary>
    public static (string Name, double Scale)[] Zooms(PdfPage page)
    {
        double fit = Math.Min(ViewportWidth / page.CropBox.Width, ViewportHeight / page.CropBox.Height);
        return [("placeholder (0.25 px/pt)", 0.25), ("fit", fit), ("1x (100 %)", 96.0 / 72 * 2), ("4x", 4 * 96.0 / 72 * 2), ("16x", 16 * 96.0 / 72 * 2)];
    }

    /// <summary>The device transform of an unrotated page at <paramref name="scale"/>, built here because a 16x page is larger than a bitmap may be.</summary>
    public static Matrix PageDevice(PdfPage page, double scale) =>
        new(scale, 0, 0, -scale, -page.CropBox.Left * scale, page.CropBox.Top * scale);

    public static PixelSize PageSize(PdfPage page, double scale) =>
        new((int)Math.Ceiling(page.CropBox.Width * scale), (int)Math.Ceiling(page.CropBox.Height * scale));

    public static Matrix TileTransform(in Matrix device, (int Column, int Row) tile) =>
        device * Matrix.CreateTranslation(-tile.Column * TileSize, -tile.Row * TileSize);

    /// <summary>The viewport centered on the page; every tile of the page grid it meets.</summary>
    public static List<(int Column, int Row)> VisibleTiles(PixelSize page)
    {
        double left = Math.Max(0, (page.Width - ViewportWidth) / 2.0);
        double top = Math.Max(0, (page.Height - ViewportHeight) / 2.0);
        double right = Math.Min(page.Width, left + ViewportWidth);
        double bottom = Math.Min(page.Height, top + ViewportHeight);
        var tiles = new List<(int, int)>();
        for (int row = (int)(top / TileSize); row * TileSize < bottom; row++)
        {
            for (int column = (int)(left / TileSize); column * TileSize < right; column++)
            {
                tiles.Add((column, row));
            }
        }

        return tiles;
    }

    /// <summary>Every tile of the page grid within a 12 x 12 block around the viewport, page edges included at fit.</summary>
    public static List<(int Column, int Row)> HashedTiles(PixelSize size, List<(int Column, int Row)> visible)
    {
        int columns = (size.Width + TileSize - 1) / TileSize;
        int rows = (size.Height + TileSize - 1) / TileSize;
        int c0 = Math.Max(0, visible[0].Column - 2);
        int r0 = Math.Max(0, visible[0].Row - 2);
        var tiles = new List<(int, int)>();
        for (int r = r0; r < Math.Min(rows, r0 + 12); r++)
        {
            for (int c = c0; c < Math.Min(columns, c0 + 12); c++)
            {
                tiles.Add((c, r));
            }
        }

        return tiles;
    }

    public static double Median(int runs, Action action)
    {
        action();
        double[] times = new double[runs];
        for (int i = 0; i < runs; i++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        Array.Sort(times);
        return times[runs / 2];
    }

    /// <summary>
    /// Times the visible tiles of every zoom with culling off and on, back to back, and renders every hashed tile both ways to
    /// count the tiles whose pixels differ; prints one Markdown table. With <paramref name="hashFile"/>, also appends the culled
    /// tiles' SHA-256 hashes to it, to compare two builds.
    /// </summary>
    /// <returns>The number of hashed tiles whose pixels differ with and without culling.</returns>
    public static int Run(TextWriter output, PdfPage page, int runs, ITileRenderer renderer, string? hashFile, ITileRenderer? oracle = null)
    {
        output.WriteLine();
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"### {renderer.Name}: culling off (before) and on (after), median of {runs}"));
        output.WriteLine();
        output.WriteLine("| Zoom | Tiles | Before: viewport (ms) | Before: per tile mean / max (ms) | After: viewport (ms) | After: per tile mean / max (ms) | Gain | Hashed tiles identical | Differing pixels, largest channel difference | Mean channel difference from the software rasterizer, before / after |");
        output.WriteLine("|---|---:|---:|---|---:|---|---:|---:|---:|---:|");
        int differing = 0;
        foreach ((string name, double scale) in Zooms(page))
        {
            PixelSize size = PageSize(page, scale);
            Matrix device = PageDevice(page, scale);
            List<(int Column, int Row)> tiles = VisibleTiles(size);
            double[] before = new double[tiles.Count];
            double[] after = new double[tiles.Count];
            renderer.Cull = false;
            double beforeTotal = Median(runs, () => Time(renderer, device, tiles, before));
            renderer.Cull = true;
            double afterTotal = Median(runs, () => Time(renderer, device, tiles, after));

            List<(int Column, int Row)> hashed = HashedTiles(size, visible: tiles);
            int identical = 0;
            long pixels = 0;
            int largest = 0;
            double fromOracleBefore = 0;
            double fromOracleAfter = 0;
            var lines = new List<string>();
            foreach ((int Column, int Row) tile in hashed)
            {
                Matrix transform = TileTransform(device, tile);
                renderer.Cull = false;
                renderer.Render(transform);
                byte[] reference = renderer.Pixels.ToArray();
                renderer.Cull = true;
                renderer.Render(transform);
                if (oracle is not null)
                {
                    oracle.Render(transform);
                    fromOracleBefore += MeanDifference(oracle.Pixels, reference) / hashed.Count;
                    fromOracleAfter += MeanDifference(oracle.Pixels, renderer.Pixels) / hashed.Count;
                }

                if (renderer.Pixels.SequenceEqual(reference))
                {
                    identical++;
                }
                else
                {
                    differing++;
                    ReadOnlySpan<byte> culled = renderer.Pixels;
                    for (int i = 0; i < reference.Length; i += 4)
                    {
                        int d = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            d = Math.Max(d, Math.Abs(culled[i + k] - reference[i + k]));
                        }

                        pixels += d > 0 ? 1 : 0;
                        largest = Math.Max(largest, d);
                    }
                }

                lines.Add($"{renderer.Name} {name} {tile.Column} {tile.Row} {Convert.ToHexString(SHA256.HashData(renderer.Pixels))}");
            }

            if (hashFile is not null)
            {
                File.AppendAllLines(hashFile, lines);
            }

            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {name} | {tiles.Count} | {beforeTotal:0} | {before.Average():0.0} / {before.Max():0.0} | {afterTotal:0} | {after.Average():0.0} / {after.Max():0.0} | {beforeTotal / afterTotal:0.0}x | {identical} / {hashed.Count} | {pixels:N0}, {largest} | {(oracle is null ? "-" : string.Create(CultureInfo.InvariantCulture, $"{fromOracleBefore:0.000} / {fromOracleAfter:0.000}"))} |"));
        }

        return differing;
    }

    private static double MeanDifference(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        long sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            sum += Math.Abs(a[i] - b[i]);
        }

        return (double)sum / a.Length;
    }

    private static void Time(ITileRenderer renderer, in Matrix device, List<(int Column, int Row)> tiles, double[] perTile)
    {
        for (int t = 0; t < tiles.Count; t++)
        {
            long start = Stopwatch.GetTimestamp();
            renderer.Render(TileTransform(device, tiles[t]));
            perTile[t] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
    }
}
