using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.WebGL;

namespace Broadside.Rendering.WebGL.Tests;

/// <summary>
/// The geometry cache that lets every tile of a zoom level reuse a path's tessellation: bounded by its budget, least recently used
/// first, never evicting what the current or previous render drew, and remembering what it did not admit.
/// </summary>
public sealed class GeometryCacheTests
{
    private const int Vertices = 1536; // four chunks

    [Fact]
    public void An_entry_is_kept_on_the_GPU_with_the_bounds_of_each_chunk()
    {
        var store = new FakeStore();
        var cache = new GeometryCache(store) { Budget = 1L << 20 };
        CommandList scratch = Scratch(Vertices, x: 0);
        GeometryCache.Entry? entry = cache.Add(Key(1), scratch, 10, 20);
        Assert.NotNull(entry);
        Assert.Equal(Vertices * 8L, cache.Bytes);
        Assert.Equal(Vertices * 8, store.Bytes[entry.Id]);
        Assert.Equal(Vertices, entry.Vertices);
        Assert.Equal(4 * 4, entry.Bounds.Length);

        // Chunk 1 holds vertices 384 to 767: x from 384 to 767, y 0 and 1.
        Assert.Equal(384, entry.Bounds[4]);
        Assert.Equal(0, entry.Bounds[5]);
        Assert.Equal(767, entry.Bounds[6]);
        Assert.Equal(1, entry.Bounds[7]);
        Assert.Same(entry, cache.Find(Key(1), out bool rejected));
        Assert.False(rejected);
    }

    [Fact]
    public void Entries_over_the_budget_evict_the_least_recently_used_that_no_recent_render_drew()
    {
        var store = new FakeStore();
        var cache = new GeometryCache(store) { Budget = 8 * Vertices * 8L };
        CommandList scratch = Scratch(Vertices, x: 0);
        cache.BeginRender();
        for (int i = 0; i < 8; i++)
        {
            Assert.NotNull(cache.Add(Key(i), scratch, 0, 0));
        }

        // Two renders later only entries 0 to 3 are drawn again; a new path then replaces one of 4 to 7.
        cache.BeginRender();
        cache.BeginRender();
        for (int i = 0; i < 4; i++)
        {
            Assert.NotNull(cache.Find(Key(i), out _));
        }

        Assert.NotNull(cache.Add(Key(100), scratch, 0, 0));
        Assert.Equal(8, cache.Count);
        Assert.Equal(1, store.Released);
        Assert.True(cache.Bytes <= cache.Budget);
        for (int i = 0; i < 4; i++)
        {
            Assert.NotNull(cache.Find(Key(i), out _));
        }

        int left = 0;
        for (int i = 4; i < 8; i++)
        {
            left += cache.Find(Key(i), out _) is null ? 0 : 1;
        }

        Assert.Equal(3, left);
    }

    [Fact]
    public void A_path_that_would_evict_what_this_render_or_the_last_drew_is_not_admitted_and_is_remembered()
    {
        // A page whose geometry does not fit keeps the paths cached first, instead of tessellating every path again for each tile.
        var store = new FakeStore();
        var cache = new GeometryCache(store) { Budget = 8 * Vertices * 8L };
        CommandList scratch = Scratch(Vertices, x: 0);
        cache.BeginRender();
        for (int i = 0; i < 8; i++)
        {
            Assert.NotNull(cache.Add(Key(i), scratch, 0, 0));
        }

        Assert.Null(cache.Add(Key(8), scratch, 0, 0));
        Assert.Null(cache.Find(Key(8), out bool rejected));
        Assert.True(rejected);

        // The next render drew the same paths: still nothing to evict.
        cache.BeginRender();
        for (int i = 0; i < 8; i++)
        {
            Assert.NotNull(cache.Find(Key(i), out _));
        }

        Assert.Null(cache.Add(Key(9), scratch, 0, 0));
        Assert.Equal(0, store.Released);
        Assert.Equal(8, cache.Count);
    }

    [Fact]
    public void An_entry_larger_than_an_eighth_of_the_budget_is_not_admitted()
    {
        var store = new FakeStore();
        var cache = new GeometryCache(store) { Budget = (Vertices * 8L * 8) - 1 };
        Assert.Null(cache.Add(Key(1), Scratch(Vertices, x: 0), 0, 0));
        Assert.Empty(store.Bytes);
        Assert.Null(cache.Find(Key(1), out bool rejected));
        Assert.True(rejected);
    }

    [Fact]
    public void A_smaller_budget_releases_entries_and_clearing_releases_them_all()
    {
        var store = new FakeStore();
        var cache = new GeometryCache(store) { Budget = 8 * Vertices * 8L };
        CommandList scratch = Scratch(Vertices, x: 0);
        for (int i = 0; i < 8; i++)
        {
            cache.Add(Key(i), scratch, 0, 0);
        }

        cache.Budget = 4 * Vertices * 8L;
        Assert.Equal(4, cache.Count);
        Assert.Equal(4 * Vertices * 8L, cache.Bytes);
        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
        Assert.Empty(store.Bytes);
    }

    [Fact]
    public void The_hash_follows_the_content_not_the_storage()
    {
        (PathVerb[] verbs, PathPoint[] points) = Pens.Polyline(false, 0, 0, 10, 0, 10, 10, 0, 10);
        (PathVerb[] verbs2, PathPoint[] points2) = Pens.Polyline(false, 0, 0, 10, 0, 10, 10, 0, 10);
        (PathVerb[] verbs3, PathPoint[] points3) = Pens.Polyline(false, 0, 0, 10, 0, 10, 10, 0, 10.000000001);
        (PathVerb[] verbs4, PathPoint[] points4) = Pens.Polyline(true, 0, 0, 10, 0, 10, 10, 0, 10);
        ulong hash = GeometryCache.Hash(new PathView(verbs, points));
        Assert.Equal(hash, GeometryCache.Hash(new PathView(verbs2, points2)));
        Assert.NotEqual(hash, GeometryCache.Hash(new PathView(verbs3, points3)));
        Assert.NotEqual(hash, GeometryCache.Hash(new PathView(verbs4, points4)));
        ulong thin = GeometryCache.Hash(new PathView(verbs, points), Pens.Pen(1, LineCap.Butt, LineJoin.Round));
        Assert.NotEqual(hash, thin);
        Assert.NotEqual(thin, GeometryCache.Hash(new PathView(verbs, points), Pens.Pen(2, LineCap.Butt, LineJoin.Round)));
        Assert.NotEqual(thin, GeometryCache.Hash(new PathView(verbs, points), Pens.Pen(1, LineCap.Round, LineJoin.Round)));
    }

    [Fact]
    public void Finding_an_entry_and_hashing_a_path_allocate_nothing()
    {
        var cache = new GeometryCache(new FakeStore()) { Budget = 1L << 20 };
        cache.Add(Key(1), Scratch(Vertices, x: 0), 0, 0);
        var coordinates = new double[2000];
        for (int i = 0; i < coordinates.Length; i++)
        {
            coordinates[i] = i * 0.5;
        }

        (PathVerb[] verbs, PathPoint[] points) = Pens.Polyline(false, coordinates);
        long allocated = 0;
        ulong hash = 0;
        for (int run = 0; run < 3; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            hash ^= Look(cache, verbs, points);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);
        Assert.NotEqual(0UL, hash);

        static ulong Look(GeometryCache cache, PathVerb[] verbs, PathPoint[] points)
        {
            ulong hash = GeometryCache.Hash(new PathView(verbs, points), Pens.Pen(1, LineCap.Round, LineJoin.Round));
            cache.Find(Key(1), out _);
            cache.Find(new GeometryKey(hash, points.Length, verbs.Length, true, 1, 0, 0, 1), out _);
            return hash;
        }
    }

    private static GeometryKey Key(int i) => new((ulong)i, 100, 100, true, 2, 0, 0, -2);

    private static CommandList Scratch(int vertices, float x)
    {
        var list = new CommandList();
        list.Reset();
        for (int i = 0; i < vertices; i++)
        {
            list.Add(x + i, i % 2);
        }

        return list;
    }

    private sealed class FakeStore : IGeometryStore
    {
        public Dictionary<int, int> Bytes { get; } = [];

        public int Released { get; private set; }

        public void Create(int id, int bytes) => Bytes[id] = bytes;

        public void Write(int id, int offset, Span<byte> data) => Assert.InRange(offset + data.Length, 0, Bytes[id]);

        public void Release(int id)
        {
            Assert.True(Bytes.Remove(id));
            Released++;
        }
    }
}
