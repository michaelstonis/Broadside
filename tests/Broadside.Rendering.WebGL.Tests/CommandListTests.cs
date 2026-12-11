using Broadside.Rendering.WebGL;

namespace Broadside.Rendering.WebGL.Tests;

/// <summary>The command list keeps geometry in fixed blocks up to a cap, and gives large blocks back after a large render.</summary>
public sealed class CommandListTests
{
    [Fact]
    public void Geometry_grows_by_blocks_without_copying_and_keeps_its_order()
    {
        var list = new CommandList();
        list.Clear(256, 256);
        int count = (2 * CommandList.BlockVertices) + 10;
        for (int i = 6; i < count; i++)
        {
            list.Add(i, -i);
        }

        Assert.Equal(count, list.VertexCount);
        Assert.Equal(3, list.BlockCount);
        Assert.Equal(2 * CommandList.BlockVertices, list.GetBlock(0).Length);
        Assert.Equal(20, list.GetBlock(2).Length);
        Assert.Equal(CommandList.BlockVertices, list.GetBlock(1)[0]);
        Assert.Equal(80, list.GetBlockBytes(2).Length);
    }

    [Fact]
    public void Past_the_cap_the_list_is_full_and_drops_vertices()
    {
        var list = new CommandList(maxVertices: CommandList.BlockVertices);
        list.Reset();
        for (int i = 0; i < 3 * CommandList.BlockVertices; i++)
        {
            list.Add(i, i);
        }

        Assert.True(list.IsFull);
        Assert.Equal(CommandList.BlockVertices, list.VertexCount);
        Assert.Equal(1, list.AllocatedBlocks);
    }

    [Fact]
    public void Trimming_after_a_large_render_releases_the_blocks_past_two()
    {
        var list = new CommandList();
        list.Reset();
        for (int i = 0; i < 5 * CommandList.BlockVertices; i++)
        {
            list.Add(i, i);
        }

        Assert.Equal(5, list.AllocatedBlocks);
        list.Trim();
        Assert.Equal(2, list.AllocatedBlocks);
        Assert.Equal(0, list.VertexCount);
    }

    [Fact]
    public void Textured_vertices_and_cached_stencils_are_kept_apart_from_the_geometry()
    {
        var list = new CommandList();
        list.Clear(10, 10);
        list.Add(1, 2, 0.5f, 0.25f);
        list.StencilFromCache(CommandList.Union, 7, 384, 768, 1.5f, -2);
        Assert.Equal(6, list.VertexCount);
        Assert.Equal(1, list.TexturedCount);
        Assert.Equal(16, list.TexturedBytes.Length);
        Assert.Equal([CommandList.StencilCached, CommandList.Union, 7, 384, 768, BitConverter.SingleToInt32Bits(1.5f), BitConverter.SingleToInt32Bits(-2f)], list.Commands.ToArray());
    }
}
