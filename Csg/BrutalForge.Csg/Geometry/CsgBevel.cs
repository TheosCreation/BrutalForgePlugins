using System.Globalization;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Geometry;

/// <summary>
/// Bevels edges of a closed editable mesh, like Blender's and ProBuilder Tools' Bevel. Each edge is replaced by a chamfer
/// (one segment) or a round of several segments reaching <c>amount</c> into both faces: convex edges are cut away, concave
/// edges filled in. The cuts are booleans, so where bevelled edges meet at a corner their cuts meet too. New faces take the
/// material slot of the first face along their edge.
/// </summary>
public static class CsgBevel
{
    private const float Weld = 1e-4f;

    /// <summary>The bevelled mesh, or null when no edge could be bevelled or the result is not a closed solid.</summary>
    public static CsgEditableMesh? Bevel(CsgEditableMesh mesh, IEnumerable<CsgEdge> edges, float amount, int segments)
    {
        if (!float.IsFinite(amount) || amount <= 0)
            return null;
        segments = Math.Clamp(segments, 1, 32);
        var edgeFaces = mesh.EdgeFaces();
        var cuts = new List<(CsgEditableMesh Prism, bool Convex)>();
        foreach (var edge in edges.Distinct())
            if (edgeFaces.TryGetValue(edge, out var faces) && faces.Count == 2 && Cut(mesh, edge, faces[0], faces[1], amount, segments) is { } cut)
                cuts.Add(cut);
        if (cuts.Count == 0)
            return null;
        // Convex cuts first, then fills, so a fill never re-adds material a neighbouring cut removed.
        var ordered = cuts.Where(c => c.Convex).Concat(cuts.Where(c => !c.Convex)).ToList();
        CsgSolid? solid = null;
        if (CsgManifold.Available)
        {
            var inputs = new List<(CsgBrushShape Shape, float3 Size, float4x4 World, CsgOperation Operation, CsgEditableMesh? Mesh, int Surface)>
            {
                (CsgBrushShape.Mesh, float3.One, float4x4.Identity, CsgOperation.Add, mesh, 1)
            };
            inputs.AddRange(ordered.Select(c => (CsgBrushShape.Mesh, float3.One, float4x4.Identity, c.Convex ? CsgOperation.Subtract : CsgOperation.Add, (CsgEditableMesh?)c.Prism, 1)));
            solid = CsgManifold.Combine(inputs);
        }
        if (solid == null)
        {
            solid = mesh.ToSolid(float4x4.Identity, 1);
            foreach (var (prism, convex) in ordered)
                solid = convex ? solid.Subtract(prism.ToSolid(float4x4.Identity, 1)) : solid.Union(prism.ToSolid(float4x4.Identity, 1));
        }
        return ToMesh(solid);
    }

    /// <summary>
    /// The edges a bevel of the selected faces works on: the outline of the selection (edges with one selected and one
    /// unselected face), like ProBuilder's face-mode bevel.
    /// </summary>
    public static List<CsgEdge> OutlineEdges(CsgEditableMesh mesh, IReadOnlyCollection<int> faces)
        => mesh.EdgeFaces().Where(pair => pair.Value.Count == 2 && faces.Contains(pair.Value[0]) != faces.Contains(pair.Value[1]))
            .Select(pair => pair.Key).ToList();

    /// <summary>Every edge between two faces that are not flat with each other.</summary>
    public static List<CsgEdge> SharpEdges(CsgEditableMesh mesh)
        => mesh.EdgeFaces().Where(pair => pair.Value.Count == 2 && float3.Dot(mesh.FaceNormal(pair.Value[0]), mesh.FaceNormal(pair.Value[1])) < .9999f)
            .Select(pair => pair.Key).ToList();

    /// <summary>
    /// The solid one edge's bevel removes (convex) or adds (concave): its cross-section runs between the two points
    /// <paramref name="amount"/> along each face, over the round or chamfer, then out round the corner.
    /// </summary>
    private static (CsgEditableMesh, bool)? Cut(CsgEditableMesh mesh, CsgEdge edge, int first, int second, float amount, int segments)
    {
        var a = mesh.Vertices[edge.A];
        var b = mesh.Vertices[edge.B];
        var length = (b - a).Length();
        if (length < 1e-6f)
            return null;
        var along = (b - a) / length;
        var n1 = mesh.FaceNormal(first);
        var n2 = mesh.FaceNormal(second);
        if (float3.Dot(n1, n2) > .9999f)
            return null;
        var u1 = Inward(first, n1);
        var u2 = Inward(second, n2);
        var cos = Math.Clamp(float3.Dot(u1, u2), -1, 1);
        var angle = MathF.Acos(cos);
        if (angle < 1e-3f || angle > MathF.PI - 1e-3f)
            return null;
        var convex = float3.Dot(u2, n1) < 0;
        var p1 = a + u1 * amount;
        var p2 = a + u2 * amount;
        // The round is tangent to both faces at p1 and p2: its centre lies on their bisector.
        var centre = a + float3.Normalize(u1 + u2) * (amount / MathF.Cos(angle / 2));
        var radius = amount * MathF.Tan(angle / 2);
        var side = convex ? 1 : -1;
        var section = new List<float3> { p1, p1 + n1 * amount * side, a + (n1 + n2) * amount * side, p2 + n2 * amount * side, p2 };
        if (segments > 1)
        {
            var w1 = (p1 - centre) / radius;
            var w2 = (p2 - centre) / radius;
            var sweep = MathF.Acos(Math.Clamp(float3.Dot(w1, w2), -1, 1));
            var sin = MathF.Sin(sweep);
            for (var j = 1; j < segments; j++)
            {
                var t = j / (float)segments;
                section.Add(sin < 1e-5f ? p2 + (p1 - p2) * t
                    : centre + (w2 * MathF.Sin((1 - t) * sweep) + w1 * MathF.Sin(t * sweep)) * (radius / sin));
            }
        }
        // Cuts run past the edge's ends so corners where bevelled edges meet are cut cleanly; fills stop at the ends.
        var extend = convex ? amount * 1.5f : 0;
        var prism = Prism(section.Select(p => p - along * extend).ToList(), along * (length + extend * 2), mesh.FaceMaterial(first));
        return (prism, convex);

        // Outward faces wind counter-clockwise seen from outside, so the face lies to the left of its own edge direction.
        float3 Inward(int face, float3 normal)
        {
            var loop = mesh.Faces[face];
            var forward = false;
            for (var i = 0; i < loop.Length; i++)
                if (loop[i] == edge.A && loop[(i + 1) % loop.Length] == edge.B)
                    forward = true;
            return float3.Normalize(float3.Cross(normal, forward ? along : -along));
        }
    }

    /// <summary>A closed prism: <paramref name="section"/> swept along <paramref name="sweep"/>, every face in <paramref name="slot"/>.</summary>
    private static CsgEditableMesh Prism(List<float3> section, float3 sweep, int slot)
    {
        var normal = float3.Zero;
        for (var i = 0; i < section.Count; i++)
        {
            var p = section[i];
            var q = section[(i + 1) % section.Count];
            normal += new float3((p.Y - q.Y) * (p.Z + q.Z), (p.Z - q.Z) * (p.X + q.X), (p.X - q.X) * (p.Y + q.Y));
        }
        // The start cap faces back along the sweep.
        if (float3.Dot(normal, sweep) > 0)
            section.Reverse();
        var n = section.Count;
        var vertices = section.Concat(section.Select(p => p + sweep)).ToList();
        var faces = new List<int[]> { Enumerable.Range(0, n).ToArray(), Enumerable.Range(n, n).Reverse().ToArray() };
        for (var i = 0; i < n; i++)
        {
            var j = (i + 1) % n;
            faces.Add([j, i, n + i, n + j]);
        }
        return CsgShapes.Finish(new CsgEditableMesh(vertices, faces, Enumerable.Repeat(slot, faces.Count).ToList()));
    }

    /// <summary>The boolean result as a closed editable mesh with each face's material slot, or null.</summary>
    private static CsgEditableMesh? ToMesh(CsgSolid solid)
    {
        var triangles = new List<CsgSourceTriangle>();
        foreach (var polygon in solid.Polygons)
        {
            var slot = CsgPolygon.TryReadSurface(polygon.Surface, out _, out var read) ? read : 0;
            var label = slot.ToString(CultureInfo.InvariantCulture);
            for (var i = 1; i + 1 < polygon.Vertices.Length; i++)
                triangles.Add(new(polygon.Vertices[0], polygon.Vertices[i], polygon.Vertices[i + 1], label));
        }
        var conversion = CsgMeshConversion.Convert(triangles, Weld);
        // Only a result that was closed as it came out of the boolean is a clean bevel (not capped or shelled).
        if (conversion == null || conversion.Method != "closed")
            return null;
        var mesh = conversion.Mesh;
        for (var f = 0; f < mesh.Faces.Count; f++)
        {
            var index = mesh.FaceMaterial(f);
            mesh.SetFaceMaterial(f, index >= 0 && index < conversion.Materials.Length
                && int.TryParse(conversion.Materials[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot) ? slot : 0);
        }
        return mesh;
    }
}
