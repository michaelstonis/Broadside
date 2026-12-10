using System.Runtime.CompilerServices;
using Broadside.Graphics;
using Broadside.Rendering;
using Broadside.Rendering.WebGL;

namespace Broadside.Rendering.WebGL.Tests;

/// <summary>Pens, paths and the triangles the tessellator makes of them.</summary>
internal static class Pens
{
    /// <summary>A pen without a dash pattern or stroke adjustment.</summary>
    public static StrokeStyle Pen(double width, LineCap cap, LineJoin join, double miterLimit = 10) =>
        Create(width, cap, join, miterLimit, default, 0, false);

    /// <summary>An open polyline through <paramref name="points"/> (x0, y0, x1, y1 ...), closed with <paramref name="closed"/>.</summary>
    public static (PathVerb[] Verbs, PathPoint[] Points) Polyline(bool closed, params double[] points)
    {
        int n = points.Length / 2;
        var verbs = new List<PathVerb> { PathVerb.MoveTo };
        var list = new PathPoint[n];
        for (int i = 0; i < n; i++)
        {
            list[i] = new PathPoint(points[2 * i], points[(2 * i) + 1]);
            if (i > 0)
            {
                verbs.Add(PathVerb.LineTo);
            }
        }

        if (closed)
        {
            verbs.Add(PathVerb.Close);
        }

        return ([.. verbs], list);
    }

    /// <summary>Strokes a path in device space (scale 1) into a new command list; returns its triangles' vertices.</summary>
    public static float[] Stroke((PathVerb[] Verbs, PathPoint[] Points) path, in StrokeStyle pen)
    {
        var list = new CommandList();
        list.Reset();
        var tessellator = new Tessellator();
        tessellator.Begin(list);
        tessellator.Flatten(new PathView(path.Verbs, path.Points), Matrix.Identity, 0.2);
        tessellator.EmitStroke(pen, pen.LineWidth / 2, Matrix.Identity, 1, device: false);
        return Vertices(list);
    }

    public static float[] Vertices(CommandList list)
    {
        var all = new List<float>();
        for (int b = 0; b < list.BlockCount; b++)
        {
            all.AddRange(list.GetBlock(b).ToArray());
        }

        return [.. all];
    }

    /// <summary>Whether (x, y) lies in one of the triangles (x0, y0, x1, y1, x2, y2 per triangle).</summary>
    public static bool Covers(float[] triangles, double x, double y)
    {
        for (int i = 0; i + 5 < triangles.Length; i += 6)
        {
            double d1 = Side(x, y, triangles[i], triangles[i + 1], triangles[i + 2], triangles[i + 3]);
            double d2 = Side(x, y, triangles[i + 2], triangles[i + 3], triangles[i + 4], triangles[i + 5]);
            double d3 = Side(x, y, triangles[i + 4], triangles[i + 5], triangles[i], triangles[i + 1]);
            bool negative = d1 < 0 || d2 < 0 || d3 < 0;
            bool positive = d1 > 0 || d2 > 0 || d3 > 0;
            if (!(negative && positive))
            {
                return true;
            }
        }

        return false;

        static double Side(double x, double y, double ax, double ay, double bx, double by) => ((x - bx) * (ay - by)) - ((ax - bx) * (y - by));
    }

    /// <summary>The distance from (x, y) to the polyline (closing it with <paramref name="closed"/>).</summary>
    public static double Distance(PathPoint[] points, bool closed, double x, double y)
    {
        double best = double.MaxValue;
        int segments = closed ? points.Length : points.Length - 1;
        for (int s = 0; s < segments; s++)
        {
            PathPoint a = points[s];
            PathPoint b = points[(s + 1) % points.Length];
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double length = (dx * dx) + (dy * dy);
            double t = length > 0 ? Math.Clamp((((x - a.X) * dx) + ((y - a.Y) * dy)) / length, 0, 1) : 0;
            double px = a.X + (t * dx) - x;
            double py = a.Y + (t * dy) - y;
            best = Math.Min(best, Math.Sqrt((px * px) + (py * py)));
        }

        return best;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern StrokeStyle Create(double lineWidth, LineCap lineCap, LineJoin lineJoin, double miterLimit, ReadOnlySpan<double> dashArray, double dashPhase, bool strokeAdjustment);
}
