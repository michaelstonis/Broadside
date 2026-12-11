using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.WebGL;

namespace Broadside.Rendering.WebGL.Tests;

/// <summary>
/// Round joins and caps (ISO 32000-2 §8.4.3.3, §8.4.3.4): as few triangles as keep the arcs within the software rasterizer's
/// tolerance, a fan on the outer side of a join only, and the same region as the stroke's exact outline.
/// </summary>
public sealed class TessellatorTests
{
    [Theory]
    [InlineData(0.05)]
    [InlineData(0.1)]
    public void A_pen_within_the_tolerance_draws_each_arc_as_one_chord(double radius)
    {
        double step = Tessellator.ArcStep(radius);
        Assert.True(double.IsNaN(step));
        Assert.Equal(1, Tessellator.ArcSegments(step, Math.PI));
        Assert.Equal(1, Tessellator.ArcSegments(step, 2 * Math.PI));
    }

    [Theory]
    [InlineData(0.16, 2)] // the contour map's 0.3 pt pen at fit (1.07 px/pt)
    [InlineData(0.375, 3)] // its 0.7 pt pen at fit
    [InlineData(0.5, 3)] // the thinnest line
    public void A_hairline_pen_gets_one_or_two_pieces_per_join_and_few_per_cap(double radius, int cap)
    {
        // The old tessellator drew a disk of at least 8 triangles at every join and both ends.
        double step = Tessellator.ArcStep(radius);
        Assert.InRange(Tessellator.ArcSegments(step, Math.PI / 4), 1, 1);
        Assert.InRange(Tessellator.ArcSegments(step, Math.PI / 2), 1, 2);
        Assert.Equal(cap, Tessellator.ArcSegments(step, Math.PI));
    }

    [Fact]
    public void The_pieces_grow_with_the_radius_as_the_software_stroker_cuts_them_and_are_capped()
    {
        // The software stroker cuts an arc at 2 acos(1 - 0.1 / r) (Stroker.Arc); 6.4 px is the 0.3 pt pen at 1600 %.
        double step = Tessellator.ArcStep(6.4);
        Assert.Equal(2 * Math.Acos(1 - (0.1 / 6.4)), step, 12);
        Assert.Equal((int)Math.Ceiling(Math.PI / step), Tessellator.ArcSegments(step, Math.PI));
        Assert.True(Tessellator.ArcSegments(Tessellator.ArcStep(1e6), 2 * Math.PI) == Tessellator.MaxArcSegments);
        Assert.Equal(Tessellator.MaxArcSegments / 4, Tessellator.ArcSegments(Tessellator.ArcStep(1e6), Math.PI / 2));
    }

    [Fact]
    public void A_round_join_is_a_fan_on_the_outer_side_and_round_caps_are_half_disks()
    {
        // Two 100 px segments turning 90°, a 20 px pen: two quads, one quarter fan, two half-disk caps.
        StrokeStyle pen = Pens.Pen(20, LineCap.Round, LineJoin.Round);
        float[] vertices = Pens.Stroke(Pens.Polyline(false, 0, 0, 100, 0, 100, 100), pen);
        double step = Tessellator.ArcStep(10);
        int join = Tessellator.ArcSegments(step, Math.PI / 2);
        int cap = Tessellator.ArcSegments(step, Math.PI);
        Assert.Equal(2 * 2 * 3, (vertices.Length / 2) - (3 * (join + (2 * cap))));

        // The three disks this replaces had ceil(π / acos(1 - 0.25 / r)) pieces each (at a coarser tolerance), at least 8.
        int disk = Math.Clamp((int)Math.Ceiling(Math.PI / Math.Acos(1 - (0.25 / 10))), 8, 128);
        Assert.True(join + (2 * cap) < 3 * disk);
    }

    [Fact]
    public void A_join_next_to_a_segment_shorter_than_the_half_width_is_a_whole_disk()
    {
        StrokeStyle pen = Pens.Pen(20, LineCap.Butt, LineJoin.Round);
        float[] vertices = Pens.Stroke(Pens.Polyline(false, 0, 0, 100, 0, 104, 3), pen);
        int disk = Tessellator.ArcSegments(Tessellator.ArcStep(10), 2 * Math.PI);
        Assert.Equal((2 * 6) + (3 * disk), vertices.Length / 2);
    }

    [Theory]
    [InlineData(0.05, 0)]
    [InlineData(5, 1)]
    public void A_dot_with_round_caps_is_a_disk_unless_the_software_rasterizer_would_draw_nothing(double radius, int expected)
    {
        StrokeStyle pen = Pens.Pen(2 * radius, LineCap.Round, LineJoin.Round);
        float[] vertices = Pens.Stroke(Pens.Polyline(false, 10, 10, 10, 10), pen);
        Assert.Equal(expected, Math.Sign(vertices.Length));
    }

    public static TheoryData<string, bool, double[]> Shapes => new()
    {
        { "zigzag", false, [0, 0, 60, 0, 0, 8, 60, 16, 0, 24] },
        { "short segments", false, [0, 0, 30, 0, 32, 1, 33, 3, 34, 6, 60, 40] },
        { "u-turn", false, [0, 0, 40, 0, 40, 4, 0, 4] },
        { "closed", true, [0, 0, 50, 0, 25, 30] },
        { "single segment", false, [0, 0, 3, 2] },
        { "hairpin", false, [0, 0, 50, 0, 0, 1] },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Round_joins_and_caps_cover_exactly_the_points_within_the_half_width(string name, bool closed, double[] coordinates)
    {
        // §8.4.3.3, §8.4.3.4: with round joins and caps the stroke is every point within half the line width of the path.
        (PathVerb[] verbs, PathPoint[] points) = Pens.Polyline(closed, coordinates);
        const double half = 10;
        float[] triangles = Pens.Stroke((verbs, points), Pens.Pen(2 * half, LineCap.Round, LineJoin.Round));
        const double margin = Tessellator.ArcTolerance + 1e-3;
        int checkedPoints = 0;
        for (double y = -15; y <= 45; y += 0.37)
        {
            for (double x = -15; x <= 75; x += 0.41)
            {
                double distance = Pens.Distance(points, closed, x, y);
                if (distance <= half - margin)
                {
                    Assert.True(Pens.Covers(triangles, x, y), $"{name}: ({x}, {y}) at {distance} is not covered");
                    checkedPoints++;
                }
                else if (distance >= half + 1e-3)
                {
                    Assert.False(Pens.Covers(triangles, x, y), $"{name}: ({x}, {y}) at {distance} is covered");
                }
            }
        }

        Assert.True(checkedPoints > 100);
    }

    [Fact]
    public void A_warm_stroke_of_a_long_polyline_allocates_nothing()
    {
        // The repeated-point filter kept a stack buffer only up to 256 points and allocated beyond (a contour level has thousands).
        var coordinates = new double[2 * 2000];
        for (int i = 0; i < 2000; i++)
        {
            coordinates[2 * i] = i;
            coordinates[(2 * i) + 1] = 20 * Math.Sin(i * 0.3);
        }

        (PathVerb[] verbs, PathPoint[] points) = Pens.Polyline(false, coordinates);
        var list = new CommandList();
        var tessellator = new Tessellator();
        long allocated = 0;
        for (int run = 0; run < 3; run++)
        {
            list.Reset();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Stroke(tessellator, list, verbs, points);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(0, allocated);

        static void Stroke(Tessellator tessellator, CommandList list, PathVerb[] verbs, PathPoint[] points)
        {
            StrokeStyle pen = Pens.Pen(3, LineCap.Round, LineJoin.Round);
            tessellator.Begin(list);
            tessellator.Flatten(new PathView(verbs, points), Matrix.Identity, 0.2);
            tessellator.EmitStroke(pen, 1.5, Matrix.Identity, 1, device: false);
        }
    }
}
