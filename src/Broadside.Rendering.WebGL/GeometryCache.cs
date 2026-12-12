using System.Numerics;
using System.Runtime.InteropServices;
using Broadside.Graphics;

namespace Broadside.Rendering.WebGL;

/// <summary>
/// Where cached geometry lives: GPU buffers in the browser (<see cref="WebGLGeometryStore"/>), a fake in tests.
/// </summary>
internal interface IGeometryStore
{
    /// <summary>Creates buffer <paramref name="id"/> of <paramref name="bytes"/> bytes.</summary>
    void Create(int id, int bytes);

    /// <summary>Writes <paramref name="data"/> into buffer <paramref name="id"/> at <paramref name="offset"/> bytes.</summary>
    void Write(int id, int offset, Span<byte> data);

    /// <summary>Releases buffer <paramref name="id"/>.</summary>
    void Release(int id);
}

/// <summary>
/// Tessellated paths kept across tiles and frames: a large fill or stroke is tessellated once for a scale (the linear part of its
/// device transform, which every tile of a zoom level shares) without the translation, kept in a GPU buffer, and drawn by every
/// tile with an offset. The triangles are kept in chunks with their bounds, so a tile draws only the chunks that reach it. Entries
/// are found by the path's content (a 64-bit hash of its verbs, points and pen, with the counts and the scale), so the same path in
/// another display list or another render of the page finds them too.
/// </summary>
/// <remarks>
/// <para>
/// Bounded by <see cref="Budget"/> bytes of GPU memory (64 MiB by default): an entry that would pass it evicts the least recently used
/// entries that neither this render nor the previous one drew, and when there are none it is not admitted (the path is then drawn
/// without the cache, like a path too large to cache). So a page whose geometry does not fit keeps a stable part cached instead of
/// tessellating every path again for each tile. A path left out is remembered, so it is not tessellated twice per tile.
/// </para>
/// <para>
/// Safe for concurrent use (one lock): renders that share a document may run on several threads where the platform allows it; in the
/// browser everything runs on the thread that owns the WebGL context. ISO 32000-2 §8.5.3 (painting) through the display list.
/// </para>
/// </remarks>
internal sealed class GeometryCache(IGeometryStore store)
{
    /// <summary>The vertices of one chunk: a multiple of 3, so a chunk never splits a triangle.</summary>
    public const int ChunkVertices = 384;

    /// <summary>The fewest path points worth caching: smaller paths are tessellated directly.</summary>
    public const int MinPoints = 64;

    /// <summary>The share of the budget one entry may take at most (an eighth).</summary>
    private const int EntryShare = 8;

    /// <summary>The most paths remembered as left out before the list is forgotten.</summary>
    private const int MaxRejected = 4096;

    private readonly Lock _lock = new();
    private readonly Dictionary<GeometryKey, Entry> _entries = [];
    private readonly HashSet<GeometryKey> _rejected = [];
    private int _next;
    private long _clock = 1;
    private long _budget = 64L << 20;

    /// <summary>Gets or sets the most bytes of geometry kept.</summary>
    public long Budget
    {
        get => Interlocked.Read(ref _budget);
        set
        {
            lock (_lock)
            {
                _budget = Math.Max(0, value);
                Evict(0, protect: false);
            }
        }
    }

    /// <summary>Gets the bytes of geometry kept.</summary>
    public long Bytes { get; private set; }

    /// <summary>Gets the number of entries kept.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Starts a render: entries drawn from now on, and those drawn by the previous render, are not evicted to admit others.</summary>
    public void BeginRender() => Interlocked.Increment(ref _clock);

    /// <summary>Finds the entry for <paramref name="key"/> and marks it used; <paramref name="rejected"/> tells that the path is not cached.</summary>
    public Entry? Find(in GeometryKey key, out bool rejected)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(key, out Entry? entry))
            {
                entry.LastUse = _clock;
                rejected = false;
                return entry;
            }

            rejected = _rejected.Contains(key);
            return null;
        }
    }

    /// <summary>
    /// Caches the geometry vertices of <paramref name="scratch"/> (two floats each, relative to the anchor) for <paramref name="key"/>,
    /// with chunk bounds; returns null when it is not admitted (too large, or the budget is held by recently drawn entries).
    /// </summary>
    public Entry? Add(in GeometryKey key, CommandList scratch, double anchorX, double anchorY)
    {
        int vertices = scratch.VertexCount;
        long bytes = vertices * 8L;
        lock (_lock)
        {
            if (vertices == 0 || bytes > _budget / EntryShare || bytes > int.MaxValue || !Evict(bytes, protect: true))
            {
                Reject(key);
                return null;
            }

            int id = ++_next;
            store.Create(id, (int)bytes);
            int offset = 0;
            for (int b = 0; b < scratch.BlockCount; b++)
            {
                Span<byte> part = scratch.GetBlockBytes(b);
                if (part.Length > 0)
                {
                    store.Write(id, offset, part);
                    offset += part.Length;
                }
            }

            var entry = new Entry(id, vertices, bytes, anchorX, anchorY, ChunkBounds(scratch)) { LastUse = _clock };
            _entries[key] = entry;
            Bytes += bytes;
            return entry;
        }
    }

    /// <summary>Remembers that <paramref name="key"/> is drawn without the cache.</summary>
    public void Reject(in GeometryKey key)
    {
        lock (_lock)
        {
            if (_rejected.Count >= MaxRejected)
            {
                _rejected.Clear();
            }

            _rejected.Add(key);
        }
    }

    /// <summary>Releases every entry.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            foreach (Entry entry in _entries.Values)
            {
                store.Release(entry.Id);
            }

            _entries.Clear();
            _rejected.Clear();
            Bytes = 0;
        }
    }

    /// <summary>Hashes a filled path: 64 bits over its verbs and the bits of its points.</summary>
    public static ulong Hash(PathView path)
    {
        HashPath(path, out ulong a, out ulong b);
        return Mix(a, b);
    }

    /// <summary>Hashes a stroked path and its pen: the path's verbs and points and the pen's values.</summary>
    public static ulong Hash(PathView path, in StrokeStyle style)
    {
        HashPath(path, out ulong a, out ulong b);
        a = Mix(a, BitConverter.DoubleToUInt64Bits(style.LineWidth));
        a = Mix(a, (ulong)style.LineCap | ((ulong)style.LineJoin << 8) | (style.StrokeAdjustment ? 1UL << 16 : 0));
        a = Mix(a, BitConverter.DoubleToUInt64Bits(style.MiterLimit));
        a = Mix(a, BitConverter.DoubleToUInt64Bits(style.DashPhase));
        foreach (double dash in style.DashArray)
        {
            b = Mix(b, BitConverter.DoubleToUInt64Bits(dash));
        }

        return Mix(a, Mix(b, 0x5354524F4B45UL));
    }

    private static void HashPath(PathView path, out ulong first, out ulong second)
    {
        ulong a = 0x243F6A8885A308D3;
        ulong b = 0x13198A2E03707344;
        ReadOnlySpan<ulong> points = MemoryMarshal.Cast<PathPoint, ulong>(path.Points);
        int i = 0;
        for (; i + 1 < points.Length; i += 2)
        {
            a = Mix(a, points[i]);
            b = Mix(b, points[i + 1]);
        }

        if (i < points.Length)
        {
            a = Mix(a, points[i]);
        }

        ReadOnlySpan<byte> verbs = MemoryMarshal.AsBytes(path.Verbs);
        ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(verbs);
        foreach (ulong word in words)
        {
            b = Mix(b, word);
        }

        for (int v = words.Length * 8; v < verbs.Length; v++)
        {
            b = Mix(b, verbs[v]);
        }

        first = a;
        second = b;
    }

    private static ulong Mix(ulong h, ulong value) => BitOperations.RotateLeft((h ^ value) * 0x9E3779B97F4A7C15UL, 31) * 0xBF58476D1CE4E5B9UL;

    private static float[] ChunkBounds(CommandList scratch)
    {
        int vertices = scratch.VertexCount;
        int chunks = (vertices + ChunkVertices - 1) / ChunkVertices;
        float[] bounds = new float[4 * chunks];
        int chunk = 0;
        int inChunk = 0;
        float left = float.MaxValue;
        float top = float.MaxValue;
        float right = float.MinValue;
        float bottom = float.MinValue;
        for (int b = 0; b < scratch.BlockCount; b++)
        {
            ReadOnlySpan<float> block = scratch.GetBlock(b);
            for (int i = 0; i < block.Length; i += 2)
            {
                float x = block[i];
                float y = block[i + 1];
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                if (++inChunk == ChunkVertices)
                {
                    Store(bounds, chunk++, left, top, right, bottom);
                    inChunk = 0;
                    left = top = float.MaxValue;
                    right = bottom = float.MinValue;
                }
            }
        }

        if (inChunk > 0)
        {
            Store(bounds, chunk, left, top, right, bottom);
        }

        return bounds;

        static void Store(float[] bounds, int chunk, float left, float top, float right, float bottom)
        {
            bounds[4 * chunk] = left;
            bounds[(4 * chunk) + 1] = top;
            bounds[(4 * chunk) + 2] = right;
            bounds[(4 * chunk) + 3] = bottom;
        }
    }

    /// <summary>Frees room for <paramref name="bytes"/> more; with <paramref name="protect"/>, never entries drawn by this render or the previous one.</summary>
    private bool Evict(long bytes, bool protect)
    {
        while (Bytes + bytes > _budget)
        {
            Entry? oldest = null;
            GeometryKey oldestKey = default;
            foreach (KeyValuePair<GeometryKey, Entry> pair in _entries)
            {
                if ((!protect || pair.Value.LastUse < _clock - 1) && (oldest is null || pair.Value.LastUse < oldest.LastUse))
                {
                    oldest = pair.Value;
                    oldestKey = pair.Key;
                }
            }

            if (oldest is null)
            {
                return false;
            }

            _entries.Remove(oldestKey);
            Bytes -= oldest.Bytes;
            store.Release(oldest.Id);
        }

        return true;
    }

    /// <summary>A cached path: buffer <see cref="Id"/> holds <see cref="Vertices"/> vertices relative to the anchor, in chunks.</summary>
    internal sealed class Entry(int id, int vertices, long bytes, double anchorX, double anchorY, float[] bounds)
    {
        public int Id { get; } = id;

        public int Vertices { get; } = vertices;

        public long Bytes { get; } = bytes;

        /// <summary>Gets the anchor: the vertices are device coordinates (without the transform's translation) minus it.</summary>
        public double AnchorX { get; } = anchorX;

        public double AnchorY { get; } = anchorY;

        /// <summary>Gets the bounds of each chunk of <see cref="ChunkVertices"/> vertices: left, top, right, bottom.</summary>
        public float[] Bounds { get; } = bounds;

        public long LastUse { get; set; }
    }
}

/// <summary>
/// What identifies a cached path: its content hash and counts, whether it is a fill or a stroke, and the linear part of the device
/// transform it was tessellated for.
/// </summary>
internal readonly record struct GeometryKey(ulong Hash, int Points, int Verbs, bool Stroke, double A, double B, double C, double D);
