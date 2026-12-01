using Brutal.Numerics;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Geometry;

/// <summary>Cross sections shared by stair geometry and its continuous walkable ramp.</summary>
internal sealed class CsgStairPath(CsgBrush brush, float3 size)
{
    private readonly bool spiral = brush.Shape == CsgBrushShape.CurvedStairs;
    private int Steps => Math.Clamp(brush.StepCount, 1, spiral ? 256 : 128);
    private float Rise => 2 * size.Y / Steps;
    private float Height(int boundary) => -size.Y + Rise * boundary;

    internal static float Bend(float3 size, float value)
    {
        var minimumRadius = size.X * 1.05f;
        var ratio = minimumRadius / size.Z;
        var max = ratio <= 1 ? .95f : 1 / (ratio + MathF.Sqrt(ratio * ratio - 1));
        return Math.Clamp(float.IsFinite(value) ? value : 0, -max, max);
    }

    internal float3 Point(int side, int boundary, float y)
    {
        var t = (float)boundary / Steps;
        if (spiral)
        {
            var angle = float.IsFinite(brush.Angle) ? brush.Angle : 180;
            var turn = Math.Clamp(angle, 10, brush.Filled ? 350 : 1440) * MathF.PI / 180;
            var theta = -MathF.PI / 2 + (brush.Clockwise ? 1 : -1) * turn * t;
            var inner = float.IsFinite(brush.InnerRadius) ? brush.InnerRadius : .5f;
            var radius = side == 0 ? Math.Clamp(inner / size.X, .02f, .95f) : 1;
            return new(MathF.Cos(theta) * radius * size.X, y, MathF.Sin(theta) * radius * size.Z);
        }
        var bend = Bend(size, brush.StairBend);
        var lateral = side == 0 ? -size.X : size.X;
        if (MathF.Abs(bend) < 1e-4f)
            return new(lateral, y, (2 * t - 1) * size.Z);
        var radiusOfArc = size.Z * (1 + bend * bend) / (2 * MathF.Abs(bend));
        var thetaAtPoint = 2 * MathF.Atan(MathF.Abs(bend)) * (2 * t - 1);
        var sign = MathF.Sign(bend);
        var radial = radiusOfArc + sign * lateral;
        var x = bend * size.Z + lateral - sign * radial * 2 * MathF.Pow(MathF.Sin(thetaAtPoint * .5f), 2);
        return new(x, y, radial * MathF.Sin(thetaAtPoint));
    }

    internal CsgEditableMesh Mesh()
    {
        var mesh = new CsgEditableMesh([], []);
        var vertices = new Dictionary<(int, int, int), int>();
        int V(int side, int station, int level)
        {
            var key = (side, station, level);
            if (vertices.TryGetValue(key, out var existing)) return existing;
            var index = mesh.Vertices.Count;
            mesh.Vertices.Add(Point(side, station, Height(level)));
            vertices.Add(key, index);
            return index;
        }

        for (var i = 0; i < Steps; i++)
        {
            var j = i + 1;
            mesh.Faces.Add([V(0, i, j), V(1, i, j), V(1, j, j), V(0, j, j)]);
            mesh.Faces.Add([V(0, i, 0), V(0, j, 0), V(1, j, 0), V(1, i, 0)]);
            int[] left = i == 0 ? [V(0, i, 0), V(0, i, j), V(0, j, j), V(0, j, 0)]
                : [V(0, i, 0), V(0, i, i), V(0, i, j), V(0, j, j), V(0, j, 0)];
            int[] right = i == 0 ? [V(1, i, 0), V(1, j, 0), V(1, j, j), V(1, i, j)]
                : [V(1, i, 0), V(1, j, 0), V(1, j, j), V(1, i, j), V(1, i, i)];
            mesh.Faces.Add(left);
            mesh.Faces.Add(right);
            mesh.Faces.Add([V(0, i, i), V(1, i, i), V(1, i, j), V(0, i, j)]);
        }
        mesh.Faces.Add([V(0, Steps, 0), V(0, Steps, Steps), V(1, Steps, Steps), V(1, Steps, 0)]);
        return CsgShapes.Finish(mesh);
    }

    internal static CollisionHull[] Slope(CsgBrush brush, float4x4 world)
    {
        var size = float3.Max(brush.Size, new(.0005f));
        var path = new CsgStairPath(brush, size);
        var matrix = float4x4.CreateTranslation(brush.Center) * world;
        var extension = float.IsFinite(brush.SlopeExtension) ? Math.Max(0, brush.SlopeExtension) : 0;
        if (!path.spiral && MathF.Abs(Bend(size, brush.StairBend)) < 1e-4f)
            return StraightSlope(path, matrix, extension);
        var sections = new (float3 Left, float3 Right)[path.Steps + 1];
        for (var i = 0; i < sections.Length; i++)
            sections[i] = (float3.Transform(path.Point(0, i, path.Height(i)), matrix),
                float3.Transform(path.Point(1, i, path.Height(i)), matrix));

        var hulls = new List<CollisionHull>();
        var down = float3.TransformNormal(float3.UnitY, matrix) * Math.Max(path.Rise, .01f);
        for (var i = 1; i < sections.Length; i++)
        {
            var (a, b) = sections[i - 1];
            var (c, d) = sections[i];
            // A bend can make the four corners non-coplanar. Split the surface so one
            // segment never bulges across the footprint or above the next one.
            var normal = float3.Cross(b - a, c - a);
            if (MathF.Abs(float3.Dot(normal, d - a)) <= 1e-5f * normal.Length())
                Add(a, b, c, d, a - down, b - down, c - down, d - down);
            else
            {
                Add(a, b, c, a - down, b - down, c - down);
                Add(b, d, c, b - down, d - down, c - down);
            }
        }
        if (extension > 0)
        {
            Extend(sections[0], sections[1], false);
            Extend(sections[^1], sections[^2], true);
        }
        return [.. hulls];

        void Extend((float3 Left, float3 Right) end, (float3 Left, float3 Right) adjacent, bool landing)
        {
            var delta = (end.Left + end.Right - adjacent.Left - adjacent.Right) * .5f;
            var distance = new float2(delta.X, delta.Z).Length();
            if (distance < 1e-6f) return;
            var offset = delta * (extension / distance);
            if (landing) offset.Y = 0;
            var left = end.Left + offset;
            var right = end.Right + offset;
            Add(end.Left, end.Right, left, right, end.Left - down, end.Right - down, left - down, right - down);
        }
        void Add(params float3[] points)
        {
            if (CollisionHulls.Convex(points) is { } hull) hulls.Add(hull);
        }
    }

    private static CollisionHull[] StraightSlope(CsgStairPath path, float4x4 matrix, float extension)
    {
        float3 At(int side, int station, int level) =>
            float3.Transform(path.Point(side, station, path.Height(level)), matrix);
        var a = At(0, 0, 0);
        var b = At(1, 0, 0);
        var c = At(0, path.Steps, path.Steps);
        var d = At(1, path.Steps, path.Steps);
        var bottomC = At(0, path.Steps, 0);
        var bottomD = At(1, path.Steps, 0);
        var run = (bottomC + bottomD - a - b) * .5f;
        var distance = new float2(run.X, run.Z).Length();
        if (extension <= 0 || distance < 1e-6f)
            return CollisionHulls.Convex([a, b, c, d, bottomC, bottomD]) is { } wedge ? [wedge] : [];
        var horizontal = new float3(run.X, 0, run.Z) * (extension / distance);
        var drop = (c.Y + d.Y - a.Y - b.Y) * .5f * (extension / distance);
        var foot = float3.UnitY * drop;
        return CollisionHulls.Convex(
            [a - horizontal - foot, b - horizontal - foot, c, d, c + horizontal, d + horizontal,
                bottomC + horizontal - foot, bottomD + horizontal - foot]) is { } ramp ? [ramp] : [];
    }
}
