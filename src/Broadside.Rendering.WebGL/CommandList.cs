using System.Runtime.InteropServices;

namespace Broadside.Rendering.WebGL;

/// <summary>
/// The vertices and commands of one render, built by <see cref="Recorder"/> and executed by <c>broadside-webgl.js</c>. Two vertex
/// streams: geometry (two floats per vertex, device x and y with y down), whose first six vertices are always the whole-viewport quad
/// that resolves a clip, and textured vertices (four floats: x, y, u, v) for images and masks. Geometry is kept in fixed-size blocks,
/// never one array that doubles, and is uploaded block by block, so a large render neither copies its vertices to grow nor sends them
/// to the GPU in one piece; a render that would hold more than <see cref="MaxVertices"/> is <see cref="IsFull"/> (the recorder then
/// leaves it to the software rasterizer). Kept across renders, so a warm render allocates nothing here.
/// </summary>
internal sealed class CommandList
{
    public const int Stencil = 1;
    public const int Cover = 2;
    public const int Solid = 3;
    public const int Clip = 4;
    public const int ClipReset = 5;
    public const int Image = 6;
    public const int Mask = 7;

    /// <summary>Writes the stencil from a range of a cached geometry buffer drawn with an offset: <c>[op, rule, buffer, first, count, x, y]</c>.</summary>
    public const int StencilCached = 8;

    public const int NonZero = 0;
    public const int EvenOdd = 1;
    public const int Union = 2;

    /// <summary>The geometry vertices in one block (2 floats each): 1 MiB.</summary>
    public const int BlockVertices = 1 << 17;

    /// <summary>The blocks a list keeps between renders; the rest are released after a large render.</summary>
    private const int KeptBlocks = 2;

    private readonly List<float[]> _blocks = [];
    private float[] _block;
    private int _blockIndex;
    private int _inBlock;
    private float[] _textured = new float[1024];
    private int _texturedFloats;
    private int[] _commands = new int[4096];
    private int _count;

    public CommandList(int maxVertices = 1 << 22)
    {
        MaxVertices = maxVertices;
        _block = new float[2 * BlockVertices];
        _blocks.Add(_block);
    }

    /// <summary>Gets the most geometry vertices one render holds (4 Mi, 32 MiB, by default), counted when a block fills.</summary>
    public int MaxVertices { get; }

    /// <summary>Gets the number of geometry vertices.</summary>
    public int VertexCount => (_blockIndex * BlockVertices) + _inBlock;

    /// <summary>Gets the number of textured vertices.</summary>
    public int TexturedCount => _texturedFloats / 4;

    /// <summary>Gets a value indicating whether the geometry reached <see cref="MaxVertices"/> (rounded up to whole blocks); later vertices are dropped.</summary>
    public bool IsFull => VertexCount >= MaxVertices;

    /// <summary>Gets the number of blocks holding geometry.</summary>
    public int BlockCount => _blockIndex + 1;

    /// <summary>Gets the number of blocks allocated (for tests).</summary>
    internal int AllocatedBlocks => _blocks.Count;

    public Span<int> Commands => _commands.AsSpan(0, _count);

    public int CommandCount => _count;

    public Span<byte> TexturedBytes => MemoryMarshal.AsBytes(_textured.AsSpan(0, _texturedFloats));

    /// <summary>Gets the bytes of geometry block <paramref name="index"/> that hold vertices.</summary>
    public Span<byte> GetBlockBytes(int index)
    {
        int vertices = index < _blockIndex ? BlockVertices : _inBlock;
        return MemoryMarshal.AsBytes(_blocks[index].AsSpan(0, 2 * vertices));
    }

    /// <summary>Gets the vertices of geometry block <paramref name="index"/> (x, y pairs).</summary>
    public ReadOnlySpan<float> GetBlock(int index)
    {
        int vertices = index < _blockIndex ? BlockVertices : _inBlock;
        return _blocks[index].AsSpan(0, 2 * vertices);
    }

    /// <summary>Starts a render of <paramref name="width"/> × <paramref name="height"/>: the clip-resolving quad first.</summary>
    public void Clear(float width, float height)
    {
        Reset();
        AddQuad(0, 0, width, height);
    }

    /// <summary>Empties the list without the viewport quad (a scratch list for cached geometry).</summary>
    public void Reset()
    {
        _blockIndex = 0;
        _inBlock = 0;
        _block = _blocks[0];
        _texturedFloats = 0;
        _count = 0;
    }

    /// <summary>Empties the list and releases the blocks past the few kept between renders (after a large render).</summary>
    public void Trim()
    {
        Reset();
        if (_blocks.Count > KeptBlocks)
        {
            _blocks.RemoveRange(KeptBlocks, _blocks.Count - KeptBlocks);
        }
    }

    public void Add(float x, float y)
    {
        if (_inBlock == BlockVertices)
        {
            if (IsFull)
            {
                // Past the cap nothing more is kept: the render (or the cache entry) is abandoned.
                return;
            }

            NextBlock();
        }

        int i = 2 * _inBlock;
        _block[i] = x;
        _block[i + 1] = y;
        _inBlock++;
    }

    /// <summary>Adds a textured vertex.</summary>
    public void Add(float x, float y, float u, float v)
    {
        if (_texturedFloats + 4 > _textured.Length)
        {
            Array.Resize(ref _textured, _textured.Length * 2);
        }

        _textured[_texturedFloats] = x;
        _textured[_texturedFloats + 1] = y;
        _textured[_texturedFloats + 2] = u;
        _textured[_texturedFloats + 3] = v;
        _texturedFloats += 4;
    }

    /// <summary>Adds an axis-aligned rectangle as two geometry triangles.</summary>
    public void AddQuad(float left, float top, float right, float bottom)
    {
        Add(left, top);
        Add(right, top);
        Add(right, bottom);
        Add(left, top);
        Add(right, bottom);
        Add(left, bottom);
    }

    public void Command(int op, int a, int b, int c)
    {
        Reserve(4);
        _commands[_count++] = op;
        _commands[_count++] = a;
        _commands[_count++] = b;
        _commands[_count++] = c;
    }

    public void Command(int op)
    {
        Reserve(1);
        _commands[_count++] = op;
    }

    /// <summary>Writes the stencil from <paramref name="count"/> vertices of cached buffer <paramref name="buffer"/> moved by (x, y).</summary>
    public void StencilFromCache(int rule, int buffer, int first, int count, float x, float y)
    {
        Reserve(7);
        _commands[_count++] = StencilCached;
        _commands[_count++] = rule;
        _commands[_count++] = buffer;
        _commands[_count++] = first;
        _commands[_count++] = count;
        _commands[_count++] = BitConverter.SingleToInt32Bits(x);
        _commands[_count++] = BitConverter.SingleToInt32Bits(y);
    }

    public void Paint(int op, int first, int count, ReadOnlySpan<float> color)
    {
        Reserve(7);
        _commands[_count++] = op;
        _commands[_count++] = first;
        _commands[_count++] = count;
        for (int i = 0; i < 4; i++)
        {
            _commands[_count++] = BitConverter.SingleToInt32Bits(color[i]);
        }
    }

    /// <summary>Draws <paramref name="count"/> textured vertices from <paramref name="first"/> with a texture.</summary>
    public void Texture(int op, int texture, int first, int count, ReadOnlySpan<float> color)
    {
        Reserve(8);
        _commands[_count++] = op;
        _commands[_count++] = texture;
        _commands[_count++] = first;
        _commands[_count++] = count;
        for (int i = 0; i < 4; i++)
        {
            _commands[_count++] = BitConverter.SingleToInt32Bits(color[i]);
        }
    }

    private void NextBlock()
    {
        _blockIndex++;
        if (_blockIndex == _blocks.Count)
        {
            _blocks.Add(new float[2 * BlockVertices]);
        }

        _block = _blocks[_blockIndex];
        _inBlock = 0;
    }

    private void Reserve(int count)
    {
        if (_count + count > _commands.Length)
        {
            Array.Resize(ref _commands, Math.Max(_commands.Length * 2, _count + count));
        }
    }
}
