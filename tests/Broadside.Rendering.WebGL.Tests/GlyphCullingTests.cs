using System.Globalization;
using System.Text;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.WebGL;
using Broadside.TestSupport;

namespace Broadside.Rendering.WebGL.Tests;

/// <summary>
/// The recorder culls glyphs per tile (ISO 32000-2 §9.2.4, §9.3.6; the profile of #913, fix 3): a filled glyph
/// whose outline lies wholly outside the tile is neither flattened nor tessellated, and every stencil triangle that reaches the tile is
/// still recorded, so the tile's pixels do not change.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class GlyphCullingTests
{
    private const int TileSize = 64;

    [Fact]
    public void Tiles_record_the_stencil_triangles_that_reach_them_and_only_the_glyphs_near_them()
    {
        // Lines of 24 pt text at 4 px/pt cross many 64-pixel tiles; each tile shows a few glyphs of each run.
        var content = new StringBuilder();
        for (int line = 0; line < 6; line++)
        {
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 24 Tf 20 {700 - (line * 30)} Td (Culling glyphs per tile keeps the recorder cheap) Tj ET\n");
        }

        using PdfDocument document = PdfDocument.Open(ContentSamples.OnePage(
            Encoding.ASCII.GetBytes(content.ToString()),
            "/Font << /F1 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
        PdfPage page = document.Pages[0];
        DisplayList list = page.CreateDisplayList();
        Matrix device = new RenderOptions().WithScale(4).GetDeviceTransform(page);
        using var stop = new CancellationTokenSource();
        long culledVertices = 0;
        long wholeVertices = 0;
        int tilesWithText = 0;
        for (int y = 0; y < 1200; y += TileSize)
        {
            for (int x = 0; x < 2400; x += TileSize)
            {
                Matrix tile = device * Matrix.CreateTranslation(-x, -y);
                (List<string> culled, int culledCount) = Record(list, tile, cull: true, stop);
                (List<string> whole, int wholeCount) = Record(list, tile, cull: false, stop);
                Assert.Equal(whole, culled);
                culledVertices += culledCount;
                wholeVertices += wholeCount;
                tilesWithText += culled.Count > 0 ? 1 : 0;
            }
        }

        Assert.True(tilesWithText > 50, $"{tilesWithText} tiles show text");
        Assert.True(culledVertices * 5 < wholeVertices, $"{culledVertices} vertices culled, {wholeVertices} whole");
    }

    [Fact]
    public void Recording_the_glyphs_of_a_tile_allocates_nothing_per_glyph()
    {
        // About 2,000 glyphs of an embedded TrueType program; the tile in the middle of the page at 4 px/pt culls most of them.
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(ContentSamples.TextHeavy(2000)));
        DisplayList list = document.Pages[0].CreateDisplayList();
        Matrix tile = new RenderOptions().WithScale(4).GetDeviceTransform(document.Pages[0]) * Matrix.CreateTranslation(-1100, -1500);
        var commands = new CommandList();
        var recorder = new Recorder(commands, []);
        using var stop = new CancellationTokenSource();
        Action record = () =>
        {
            recorder.Reset(document, tile, 256, 256, stop);
            list.Replay(recorder);
        };

        long allocated = Allocations.Measure(record);

        Assert.Equal(0, allocated);
        Assert.True(commands.VertexCount > 0);
    }

    /// <summary>Records a tile; returns the stencil triangles that reach it, sorted, and the vertices recorded.</summary>
    private static (List<string> Triangles, int Vertices) Record(DisplayList list, in Matrix tile, bool cull, CancellationTokenSource stop)
    {
        var commands = new CommandList();
        var recorder = new Recorder(commands, []);
        recorder.Culler.Enabled = cull;
        recorder.Reset(list.Document, tile, TileSize, TileSize, stop);
        list.Replay(recorder);
        Assert.Null(recorder.Fallback);
        var triangles = new List<string>();
        ReadOnlySpan<int> ops = commands.Commands;
        for (int i = 0; i < ops.Length;)
        {
            switch (ops[i])
            {
                case CommandList.Stencil:
                    for (int v = ops[i + 2]; v < ops[i + 2] + ops[i + 3]; v += 3)
                    {
                        Triangle(commands, v, triangles);
                    }

                    i += 4;
                    break;
                case CommandList.Cover or CommandList.Solid or CommandList.StencilCached:
                    i += 7;
                    break;
                case CommandList.Clip:
                    i += 4;
                    break;
                case CommandList.ClipReset:
                    i += 1;
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected command {ops[i]}.");
            }
        }

        triangles.Sort(StringComparer.Ordinal);
        return (triangles, commands.VertexCount);
    }

    /// <summary>Adds the triangle starting at vertex <paramref name="first"/> when its bounds reach the tile.</summary>
    private static void Triangle(CommandList commands, int first, List<string> triangles)
    {
        Span<float> xy = stackalloc float[6];
        for (int k = 0; k < 3; k++)
        {
            int v = first + k;
            ReadOnlySpan<float> block = commands.GetBlock(v / CommandList.BlockVertices);
            xy[2 * k] = block[2 * (v % CommandList.BlockVertices)];
            xy[(2 * k) + 1] = block[(2 * (v % CommandList.BlockVertices)) + 1];
        }

        float left = Math.Min(xy[0], Math.Min(xy[2], xy[4]));
        float right = Math.Max(xy[0], Math.Max(xy[2], xy[4]));
        float top = Math.Min(xy[1], Math.Min(xy[3], xy[5]));
        float bottom = Math.Max(xy[1], Math.Max(xy[3], xy[5]));
        if (right < 0 || left > TileSize || bottom < 0 || top > TileSize)
        {
            return;
        }

        triangles.Add(string.Join(" ", xy.ToArray().Select(f => f.ToString("R", CultureInfo.InvariantCulture))));
    }
}
