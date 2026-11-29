using Brutal.Numerics;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Csg;

/// <summary>
/// A road laid along a smooth spline through its control points. The plugin builds its mesh (a flat deck with side
/// skirts reaching below the ground, and end caps on open roads) and collision at scene load, so a road needs no assets
/// but its texture: the texture runs across the road's width (u) and repeats along its length (v).
/// </summary>
public sealed class Road : ComponentDocument
{
    public const string TypeId = "Engine.Road";

    /// <summary>Control points in entity-local units: the centre of the road surface. The curve passes through every point.</summary>
    [JsonSerialization(Name = "points")]
    public float3[] Points = [new(-20, 0, 0), new(0, 0, 10), new(20, 0, 0)];
    /// <summary>Joins the last point back to the first.</summary>
    [JsonSerialization(Name = "closed")]
    public bool Closed = false;
    [JsonSerialization(Name = "width")]
    public float Width = 8;
    /// <summary>Depth of the side skirts below the surface, which hide gaps where the ground dips under the road.</summary>
    [JsonSerialization(Name = "thickness")]
    public float Thickness = .5f;
    /// <summary>Length of road one texture repeat covers; 0 uses <see cref="Width"/> (an undistorted square texture).</summary>
    [JsonSerialization(Name = "textureLength")]
    public float TextureLength = 0;
    /// <summary>Length of the straight pieces the curve is built from; shorter is smoother.</summary>
    [JsonSerialization(Name = "segmentLength")]
    public float SegmentLength = 2;
    /// <summary>Texture asset (Engine.Texture2D) ID.</summary>
    [JsonSerialization(Name = "texture")]
    public string Texture = "";
    [JsonSerialization(Name = "collider")]
    public bool Collider = true;
}

/// <summary>A road's curve, sampled and offset to both edges, and the mesh built from it (in the space of the given transform).</summary>
public sealed class RoadMesh
{
    public required SceneVertex[] Vertices { get; init; }
    public required uint[] Indices { get; init; }
    /// <summary>Sampled centre line (transformed).</summary>
    public required float3[] Centre { get; init; }
    public IEnumerable<CollisionTriangle> Triangles()
    {
        for (var i = 0; i + 2 < Indices.Length; i += 3)
            yield return new(Vertices[Indices[i]].Position, Vertices[Indices[i + 1]].Position, Vertices[Indices[i + 2]].Position);
    }

    /// <summary>
    /// Points along the centripetal Catmull-Rom curve through <paramref name="points"/>: smooth corners that never loop or
    /// overshoot, however unevenly the points are spaced. Pieces are at most <paramref name="segment"/> long.
    /// </summary>
    public static float3[] Sample(IReadOnlyList<float3> points, bool closed, float segment)
    {
        var count = points.Count;
        if (count < 2) return [.. points];
        segment = Math.Max(.05f, segment);
        float3 At(int i) => closed ? points[((i % count) + count) % count]
            : i < 0 ? 2 * points[0] - points[1] : i >= count ? 2 * points[count - 1] - points[count - 2] : points[i];
        var spans = closed ? count : count - 1;
        var result = new List<float3>();
        for (var s = 0; s < spans; s++)
        {
            float3 p0 = At(s - 1), p1 = At(s), p2 = At(s + 1), p3 = At(s + 2);
            var steps = Math.Max(1, (int)MathF.Ceiling(float3.Distance(p1, p2) / segment));
            for (var k = 0; k < steps; k++)
                result.Add(CatmullRom(p0, p1, p2, p3, (float)k / steps));
        }
        if (!closed) result.Add(points[count - 1]);
        return [.. result];
    }

    private static float3 CatmullRom(float3 p0, float3 p1, float3 p2, float3 p3, float t)
    {
        static float Knot(float3 a, float3 b) => MathF.Max(1e-4f, MathF.Sqrt(float3.Distance(a, b)));
        float t0 = 0, t1 = Knot(p0, p1), t2 = t1 + Knot(p1, p2), t3 = t2 + Knot(p2, p3);
        var u = t1 + (t2 - t1) * t;
        float3 A1 = (t1 - u) / (t1 - t0) * p0 + (u - t0) / (t1 - t0) * p1;
        float3 A2 = (t2 - u) / (t2 - t1) * p1 + (u - t1) / (t2 - t1) * p2;
        float3 A3 = (t3 - u) / (t3 - t2) * p2 + (u - t2) / (t3 - t2) * p3;
        float3 B1 = (t2 - u) / (t2 - t0) * A1 + (u - t0) / (t2 - t0) * A2;
        float3 B2 = (t3 - u) / (t3 - t1) * A2 + (u - t1) / (t3 - t1) * A3;
        return (t2 - u) / (t2 - t1) * B1 + (u - t1) / (t2 - t1) * B2;
    }

    /// <summary>Builds the road's render mesh in the space of <paramref name="world"/> (the entity's transform).</summary>
    public static RoadMesh Build(Road road, float4x4 world)
    {
        var centre = Sample(road.Points, road.Closed && road.Points.Length > 2, road.SegmentLength)
            .Select(p => float3.Transform(p, world)).ToArray();
        // Consecutive duplicates (coincident control points) have no direction.
        centre = centre.Where((p, i) => i == 0 || float3.DistanceSquared(p, centre[i - 1]) > 1e-8f).ToArray();
        var closed = road.Closed && road.Points.Length > 2 && centre.Length > 2;
        var n = centre.Length;
        if (n < 2) return new() { Vertices = [], Indices = [], Centre = centre };
        var half = Math.Max(.05f, road.Width * float3.TransformNormal(float3.UnitX, world).Length()) * .5f;
        var depth = Math.Max(0, road.Thickness * float3.TransformNormal(float3.UnitY, world).Length());
        var repeat = road.TextureLength > 0 ? road.TextureLength : road.Width;
        repeat = Math.Max(.01f, repeat * float3.TransformNormal(float3.UnitZ, world).Length());

        var tangents = new float3[n];
        var sides = new float3[n];
        for (var i = 0; i < n; i++)
        {
            var previous = closed ? centre[(i - 1 + n) % n] : centre[Math.Max(0, i - 1)];
            var next = closed ? centre[(i + 1) % n] : centre[Math.Min(n - 1, i + 1)];
            var tangent = next - previous;
            var flat = new float3(tangent.X, 0, tangent.Z);
            tangents[i] = float3.Normalize(tangent);
            // The road stays level across its width, whatever its slope along it.
            sides[i] = flat.LengthSquared() > 1e-10f ? float3.Normalize(float3.Cross(float3.UnitY, flat)) : i > 0 ? sides[i - 1] : float3.UnitX;
        }
        var left = new float3[n];
        var right = new float3[n];
        for (var i = 0; i < n; i++)
        {
            left[i] = centre[i] - sides[i] * half;
            right[i] = centre[i] + sides[i] * half;
        }
        // On a bend tighter than half the width the inner edge would fold back over itself; it pinches to a point instead.
        Unfold(left, tangents, closed);
        Unfold(right, tangents, closed);

        var vertices = new List<SceneVertex>();
        var indices = new List<uint>();
        var distance = new float[n + 1];
        for (var i = 1; i <= n; i++)
            distance[i] = distance[i - 1] + (i < n || closed ? float3.Distance(centre[i - 1], centre[i % n]) : 0);
        var rows = closed ? n + 1 : n;
        int Row(int i) => i % n;
        float3 Up(int i)
        {
            var up = float3.Normalize(float3.Cross(sides[Row(i)], tangents[Row(i)]));
            return up.Y < 0 ? -up : up;
        }
        var white = float3.One;

        // Deck: u runs across the road (left 0, right 1), v along it.
        var deck = vertices.Count;
        for (var i = 0; i < rows; i++)
        {
            var v = distance[i] / repeat;
            var up = Up(i);
            vertices.Add(new(left[Row(i)], up, new(0, v), white));
            vertices.Add(new(right[Row(i)], up, new(1, v), white));
        }
        for (var i = 0; i + 1 < rows; i++)
            Quad(deck + i * 2, deck + i * 2 + 1, deck + i * 2 + 3, deck + i * 2 + 2);

        // Skirts down each edge, facing outwards.
        if (depth > 0)
        {
            foreach (var (edge, outward, u) in new[] { (left, -1f, 0f), (right, 1f, 1f) })
            {
                var start = vertices.Count;
                for (var i = 0; i < rows; i++)
                {
                    var v = distance[i] / repeat;
                    var normal = sides[Row(i)] * outward;
                    vertices.Add(new(edge[Row(i)], normal, new(u, v), white));
                    vertices.Add(new(edge[Row(i)] - new float3(0, depth, 0), normal, new(u, v), white));
                }
                for (var i = 0; i + 1 < rows; i++)
                    Quad(start + i * 2, start + i * 2 + 1, start + i * 2 + 3, start + i * 2 + 2);
            }
            if (!closed)
                foreach (var (i, outward) in new[] { (0, -1f), (n - 1, 1f) })
                {
                    var normal = tangents[i] * outward;
                    var start = vertices.Count;
                    vertices.Add(new(left[i], normal, new(0, 0), white));
                    vertices.Add(new(right[i], normal, new(1, 0), white));
                    vertices.Add(new(right[i] - new float3(0, depth, 0), normal, new(1, depth / repeat), white));
                    vertices.Add(new(left[i] - new float3(0, depth, 0), normal, new(0, depth / repeat), white));
                    Quad(start, start + 1, start + 2, start + 3);
                }
        }
        return new() { Vertices = [.. vertices], Indices = [.. indices], Centre = centre };

        // Counter-clockwise about each face's normal: physics casts (wheel suspension) ignore back faces.
        void Quad(int a, int b, int c, int d)
        {
            var normal = vertices[a].Normal + vertices[b].Normal + vertices[c].Normal + vertices[d].Normal;
            var face = float3.Cross(vertices[c].Position - vertices[a].Position, vertices[d].Position - vertices[b].Position);
            if (float3.Dot(face, normal) >= 0)
                indices.AddRange([(uint)a, (uint)b, (uint)c, (uint)a, (uint)c, (uint)d]);
            else
                indices.AddRange([(uint)a, (uint)c, (uint)b, (uint)a, (uint)d, (uint)c]);
        }
    }

    private static void Unfold(float3[] edge, float3[] tangents, bool closed)
    {
        for (var i = 1; i < edge.Length; i++)
            if (float3.Dot(edge[i] - edge[i - 1], tangents[i]) < 0)
                edge[i] = edge[i - 1];
        if (closed && edge.Length > 1 && float3.Dot(edge[0] - edge[^1], tangents[0]) < 0)
            edge[0] = edge[^1];
    }
}
