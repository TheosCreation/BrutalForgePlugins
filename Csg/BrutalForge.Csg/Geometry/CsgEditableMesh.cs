using System.Globalization;
using System.Text;
using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Runtime.Geometry;

/// <summary>An undirected mesh edge with <see cref="A"/> &lt; <see cref="B"/>.</summary>
public readonly record struct CsgEdge
{
    public int A { get; }
    public int B { get; }
    public CsgEdge(int a, int b) => (A, B) = a < b ? (a, b) : (b, a);
}

/// <summary>
/// Editable polygon mesh used by <see cref="CsgBrushShape.Mesh"/> brushes. Faces are vertex
/// index loops, counter-clockwise viewed from outside; faces may be concave or slightly
/// non-planar and are ear-clipped into triangles for booleans. Operations preserve a closed
/// (watertight) surface when the input is closed, so edited brushes keep working as CSG solids.
/// </summary>
public sealed class CsgEditableMesh
{
    public List<float3> Vertices { get; }
    public List<int[]> Faces { get; }
    /// <summary>
    /// Material slot per face, parallel to <see cref="Faces"/>: 0 is the brush's own material, n is
    /// <see cref="CsgBrush.FaceMaterials"/>[n - 1], and <see cref="HiddenSlot"/> is a solid face that never renders. Faces added without a slot use 0; operations that split or
    /// extrude a face give the new faces its slot.
    /// </summary>
    public List<int> FaceMaterials { get; }

    public CsgEditableMesh(List<float3> vertices, List<int[]> faces, List<int>? faceMaterials = null)
    {
        Vertices = vertices;
        Faces = faces;
        FaceMaterials = faceMaterials ?? [];
    }

    public CsgEditableMesh Clone() => new(new List<float3>(Vertices), Faces.Select(face => (int[])face.Clone()).ToList(), new List<int>(FaceMaterials));

    /// <summary>Material slot of face <paramref name="face"/> (0 when unset).</summary>
    /// <summary>Slot for faces that stay solid (and collide) but are not drawn, e.g. hidden sides against other geometry.</summary>
    public const int HiddenSlot = -1;

    public int FaceMaterial(int face) => face >= 0 && face < FaceMaterials.Count ? FaceMaterials[face] : 0;

    public void SetFaceMaterial(int face, int slot)
    {
        if (face < 0 || face >= Faces.Count) return;
        while (FaceMaterials.Count <= face) FaceMaterials.Add(0);
        FaceMaterials[face] = Math.Max(HiddenSlot, slot);
    }

    /// <summary>True when any face uses a material other than the brush's own.</summary>
    public bool HasFaceMaterials => FaceMaterials.Take(Faces.Count).Any(slot => slot != 0);

    private void AddFace(int[] face, int slot)
    {
        Faces.Add(face);
        SetFaceMaterial(Faces.Count - 1, slot);
    }

    // ---------------------------------------------------------------- serialization

    /// <summary>Text form: "x y z x y z ...;i j k l,i j k,...", plus ";slot slot ..." per face when any face has its own material. Invariant culture.</summary>
    public string Encode()
    {
        var builder = new StringBuilder(Vertices.Count * 24 + Faces.Count * 12);
        for (var i = 0; i < Vertices.Count; i++)
        {
            if (i > 0) builder.Append(' ');
            var v = Vertices[i];
            builder.Append(Round(v.X)).Append(' ').Append(Round(v.Y)).Append(' ').Append(Round(v.Z));
        }
        builder.Append(';');
        for (var f = 0; f < Faces.Count; f++)
        {
            if (f > 0) builder.Append(',');
            builder.AppendJoin(' ', Faces[f]);
        }
        if (HasFaceMaterials)
        {
            builder.Append(';');
            for (var f = 0; f < Faces.Count; f++)
            {
                if (f > 0) builder.Append(' ');
                builder.Append(FaceMaterial(f).ToString(CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
        static string Round(float value) => MathF.Round(value, 5).ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>Parses <see cref="Encode"/> output, or returns null when the text is empty or invalid.</summary>
    public static CsgEditableMesh? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var split = text.Split(';');
        if (split.Length is not (2 or 3)) return null;
        var numbers = split[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (numbers.Length == 0 || numbers.Length % 3 != 0) return null;
        var vertices = new List<float3>(numbers.Length / 3);
        for (var i = 0; i < numbers.Length; i += 3)
        {
            if (!float.TryParse(numbers[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !float.TryParse(numbers[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || !float.TryParse(numbers[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                return null;
            vertices.Add(new(x, y, z));
        }
        var faces = new List<int[]>();
        var slots = split.Length == 3 ? split[2].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        var materials = new List<int>();
        var loopIndex = 0;
        foreach (var loop in split[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var indices = loop.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var face = new int[indices.Length];
            for (var i = 0; i < indices.Length; i++)
                if (!int.TryParse(indices[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out face[i]) || face[i] < 0 || face[i] >= vertices.Count)
                    return null;
            var index = loopIndex++;
            if (face.Length < 3) continue;
            faces.Add(face);
            materials.Add(index < slots.Length && int.TryParse(slots[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? Math.Max(HiddenSlot, parsed) : 0);
        }
        return faces.Count == 0 ? null : new CsgEditableMesh(vertices, faces, materials);
    }

    // ---------------------------------------------------------------- primitives

    /// <summary>Clean editable topology for a primitive brush, centered on the origin.</summary>
    public static CsgEditableMesh FromShape(CsgBrushShape shape, float3 size, int steps = 8) => shape switch
    {
        CsgBrushShape.Sphere => Sphere(size.X),
        CsgBrushShape.Cylinder => Cylinder(size.X, size.Y),
        CsgBrushShape.Stairs => Stairs(size, steps),
        _ => Box(size)
    };

    public static CsgEditableMesh Box(float3 half)
    {
        var vertices = new List<float3>(8);
        for (var i = 0; i < 8; i++)
            vertices.Add(new(half.X * ((i & 1) == 0 ? -1 : 1), half.Y * ((i & 2) == 0 ? -1 : 1), half.Z * ((i & 4) == 0 ? -1 : 1)));
        var mesh = new CsgEditableMesh(vertices, []);
        foreach (var face in new[] { new[] { 0, 4, 6, 2 }, [1, 3, 7, 5], [0, 1, 5, 4], [2, 6, 7, 3], [0, 2, 3, 1], [4, 5, 7, 6] })
            mesh.AddConvexOutward(face);
        return mesh;
    }

    public static CsgEditableMesh Cylinder(float radius, float halfHeight, int slices = 16)
    {
        var vertices = new List<float3>(slices * 2);
        for (var level = 0; level < 2; level++)
        for (var i = 0; i < slices; i++)
        {
            var angle = i / (float)slices * MathF.Tau;
            vertices.Add(new(MathF.Cos(angle) * radius, level == 0 ? -halfHeight : halfHeight, MathF.Sin(angle) * radius));
        }
        var mesh = new CsgEditableMesh(vertices, []);
        mesh.AddConvexOutward(Enumerable.Range(0, slices).ToArray());
        mesh.AddConvexOutward(Enumerable.Range(slices, slices).ToArray());
        for (var i = 0; i < slices; i++)
        {
            var j = (i + 1) % slices;
            mesh.AddConvexOutward([i, j, slices + j, slices + i]);
        }
        return mesh;
    }

    public static CsgEditableMesh Sphere(float radius, int slices = 16, int stacks = 8)
    {
        var vertices = new List<float3> { new(0, radius, 0) };
        for (var j = 1; j < stacks; j++)
        {
            var phi = j / (float)stacks * MathF.PI;
            for (var i = 0; i < slices; i++)
            {
                var theta = i / (float)slices * MathF.Tau;
                vertices.Add(new float3(MathF.Cos(theta) * MathF.Sin(phi), MathF.Cos(phi), MathF.Sin(theta) * MathF.Sin(phi)) * radius);
            }
        }
        vertices.Add(new(0, -radius, 0));
        var bottom = vertices.Count - 1;
        int Ring(int j, int i) => 1 + (j - 1) * slices + (i % slices);
        var mesh = new CsgEditableMesh(vertices, []);
        for (var i = 0; i < slices; i++)
        {
            mesh.AddConvexOutward([0, Ring(1, i), Ring(1, i + 1)]);
            for (var j = 1; j < stacks - 1; j++)
                mesh.AddConvexOutward([Ring(j, i), Ring(j + 1, i), Ring(j + 1, i + 1), Ring(j, i + 1)]);
            mesh.AddConvexOutward([bottom, Ring(stacks - 1, i), Ring(stacks - 1, i + 1)]);
        }
        return mesh;
    }

    /// <summary>A staircase rising along +Z, built as one extruded profile so each tread and riser is a single face.</summary>
    public static CsgEditableMesh Stairs(float3 size, int requestedSteps)
    {
        var steps = Math.Clamp(requestedSteps, 1, 128);
        var depth = size.Z * 2 / steps;
        float Height(int k) => -size.Y + size.Y * 2 * (k + 1) / steps;
        float Z(int k) => -size.Z + depth * k;
        var profile = new List<float2> { new(-size.Z, -size.Y), new(size.Z, -size.Y), new(size.Z, size.Y) };
        for (var k = steps - 1; k >= 1; k--)
        {
            profile.Add(new(Z(k), Height(k)));
            profile.Add(new(Z(k), Height(k - 1)));
        }
        profile.Add(new(-size.Z, Height(0)));
        var n = profile.Count;
        var vertices = new List<float3>(n * 2);
        foreach (var p in profile) vertices.Add(new(size.X, p.Y, p.X));
        foreach (var p in profile) vertices.Add(new(-size.X, p.Y, p.X));
        var right = Enumerable.Range(0, n).ToArray();
        var mesh = new CsgEditableMesh(vertices, []);
        if (mesh.FaceNormal(right).X < 0)
        {
            // Reverse the profile direction so the +X side faces outward.
            right = right.Reverse().ToArray();
        }
        var left = right.Select(i => i + n).Reverse().ToArray();
        mesh.Faces.Add(right);
        mesh.Faces.Add(left);
        for (var i = 0; i < n; i++)
        {
            var a = right[i];
            var b = right[(i + 1) % n];
            mesh.Faces.Add([b, a, a + n, b + n]);
        }
        return mesh;
    }

    private void AddConvexOutward(int[] face)
    {
        var centroid = Vertices.Aggregate(float3.Zero, (sum, v) => sum + v) / Math.Max(1, Vertices.Count);
        if (float3.Dot(FaceNormal(face), FaceCenter(face) - centroid) < 0)
            Array.Reverse(face);
        Faces.Add(face);
    }

    // ---------------------------------------------------------------- queries

    public float3 FaceNormal(int face) => FaceNormal(Faces[face]);

    /// <summary>Newell normal, stable for concave and slightly non-planar loops.</summary>
    public float3 FaceNormal(int[] face)
    {
        var normal = float3.Zero;
        for (var i = 0; i < face.Length; i++)
        {
            var a = Vertices[face[i]];
            var b = Vertices[face[(i + 1) % face.Length]];
            normal += new float3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }
        return normal.LengthSquared() < 1e-20f ? float3.UnitY : float3.Normalize(normal);
    }

    public float3 FaceCenter(int face) => FaceCenter(Faces[face]);

    public float3 FaceCenter(int[] face)
    {
        var sum = float3.Zero;
        foreach (var index in face) sum += Vertices[index];
        return sum / face.Length;
    }

    public (float3 Min, float3 Max) Bounds()
    {
        if (Vertices.Count == 0) return (float3.Zero, float3.Zero);
        var min = Vertices[0];
        var max = Vertices[0];
        foreach (var v in Vertices)
        {
            min = float3.Min(min, v);
            max = float3.Max(max, v);
        }
        return (min, max);
    }

    /// <summary>Unique undirected edges in first-seen order.</summary>
    public List<CsgEdge> Edges()
    {
        var seen = new HashSet<CsgEdge>();
        var edges = new List<CsgEdge>();
        foreach (var face in Faces)
            for (var i = 0; i < face.Length; i++)
            {
                var edge = new CsgEdge(face[i], face[(i + 1) % face.Length]);
                if (seen.Add(edge)) edges.Add(edge);
            }
        return edges;
    }

    /// <summary>Faces that use each undirected edge.</summary>
    public Dictionary<CsgEdge, List<int>> EdgeFaces()
    {
        var map = new Dictionary<CsgEdge, List<int>>();
        for (var f = 0; f < Faces.Count; f++)
        {
            var face = Faces[f];
            for (var i = 0; i < face.Length; i++)
            {
                var edge = new CsgEdge(face[i], face[(i + 1) % face.Length]);
                if (!map.TryGetValue(edge, out var list)) map[edge] = list = [];
                list.Add(f);
            }
        }
        return map;
    }

    /// <summary>True when every directed edge is matched by exactly one opposite edge.</summary>
    public bool IsClosed()
    {
        var directed = new Dictionary<(int, int), int>();
        foreach (var face in Faces)
            for (var i = 0; i < face.Length; i++)
            {
                var key = (face[i], face[(i + 1) % face.Length]);
                directed[key] = directed.GetValueOrDefault(key) + 1;
            }
        foreach (var ((a, b), count) in directed)
            if (count != 1 || directed.GetValueOrDefault((b, a)) != 1)
                return false;
        return true;
    }

    // ---------------------------------------------------------------- triangulation and output

    /// <summary>Ear-clips one face into vertex index triples; handles concave loops.</summary>
    public List<(int A, int B, int C)> Triangulate(int faceIndex)
    {
        var face = Faces[faceIndex];
        var triangles = new List<(int, int, int)>(face.Length - 2);
        if (face.Length == 3)
        {
            triangles.Add((face[0], face[1], face[2]));
            return triangles;
        }
        var normal = FaceNormal(face);
        var axisU = float3.Normalize(float3.Cross(MathF.Abs(normal.Y) < .9f ? float3.UnitY : float3.UnitX, normal));
        var axisV = float3.Cross(normal, axisU);
        var remaining = face.ToList();
        float2 P(int index) => new(float3.Dot(Vertices[index], axisU), float3.Dot(Vertices[index], axisV));
        // With axisU x axisV = normal, a CCW loop viewed from outside is CCW in (u, v).
        var guard = remaining.Count * remaining.Count;
        while (remaining.Count > 3 && guard-- > 0)
        {
            var clipped = false;
            for (var i = 0; i < remaining.Count; i++)
            {
                var prev = remaining[(i + remaining.Count - 1) % remaining.Count];
                var current = remaining[i];
                var next = remaining[(i + 1) % remaining.Count];
                var a = P(prev);
                var b = P(current);
                var c = P(next);
                if (Cross(b - a, c - b) <= 1e-9f) continue;
                var contains = false;
                foreach (var other in remaining)
                {
                    if (other == prev || other == current || other == next) continue;
                    if (InTriangle(P(other), a, b, c)) { contains = true; break; }
                }
                if (contains) continue;
                triangles.Add((prev, current, next));
                remaining.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break;
        }
        // Degenerate or self-intersecting leftovers fall back to a fan.
        for (var i = 1; i < remaining.Count - 1; i++)
            triangles.Add((remaining[0], remaining[i], remaining[i + 1]));
        return triangles;
        static float Cross(float2 a, float2 b) => a.X * b.Y - a.Y * b.X;
        static bool InTriangle(float2 p, float2 a, float2 b, float2 c)
            => Cross(b - a, p - a) >= 0 && Cross(c - b, p - b) >= 0 && Cross(a - c, p - c) >= 0;
    }

    public List<(int A, int B, int C)> Triangulate()
    {
        var triangles = new List<(int, int, int)>();
        for (var f = 0; f < Faces.Count; f++) triangles.AddRange(Triangulate(f));
        return triangles;
    }

    /// <summary>Transformed, triangulated solid. Mirroring transforms keep outward winding.</summary>
    /// <param name="surfaceOwner">When positive, polygons carry <see cref="CsgPolygon.SurfaceTag"/> of this owner and their face slot.</param>
    public CsgSolid ToSolid(float4x4 matrix, int surfaceOwner = 0)
    {
        var mirrored = matrix.GetDeterminant() < 0;
        var points = Vertices.Select(v => float3.Transform(v, matrix)).ToArray();
        var polygons = new List<CsgPolygon>();
        for (var f = 0; f < Faces.Count; f++)
        {
            var surface = CsgPolygon.SurfaceTag(surfaceOwner, FaceMaterial(f));
            foreach (var (a, b, c) in Triangulate(f))
            {
                var polygon = mirrored ? new CsgPolygon([points[a], points[c], points[b]]) : new CsgPolygon([points[a], points[b], points[c]]);
                polygon.Surface = surface;
                if (float3.Cross(polygon.Vertices[1] - polygon.Vertices[0], polygon.Vertices[2] - polygon.Vertices[0]).LengthSquared() > 1e-14f)
                    polygons.Add(polygon);
            }
        }
        return new CsgSolid(polygons);
    }

    // ---------------------------------------------------------------- editing operations

    /// <summary>Applies <paramref name="matrix"/> to the given vertices.</summary>
    public void Transform(IEnumerable<int> vertices, float4x4 matrix)
    {
        foreach (var index in vertices.Distinct())
            Vertices[index] = float3.Transform(Vertices[index], matrix);
    }

    /// <summary>
    /// Extrudes the selected faces as one region: shared vertices move together and side walls are
    /// created along the region border. Returns the vertex indices of the extruded caps.
    /// </summary>
    public HashSet<int> Extrude(IEnumerable<int> selectedFaces, float distance)
    {
        var selected = selectedFaces.Where(f => f >= 0 && f < Faces.Count).ToHashSet();
        var moved = new HashSet<int>();
        if (selected.Count == 0) return moved;
        var directed = new HashSet<(int, int)>();
        foreach (var f in selected)
        {
            var face = Faces[f];
            for (var i = 0; i < face.Length; i++) directed.Add((face[i], face[(i + 1) % face.Length]));
        }
        var normals = new Dictionary<int, float3>();
        foreach (var f in selected)
        {
            var normal = FaceNormal(f);
            foreach (var index in Faces[f]) normals[index] = normals.GetValueOrDefault(index) + normal;
        }
        var duplicate = new Dictionary<int, int>();
        foreach (var (index, sum) in normals)
        {
            var direction = sum.LengthSquared() < 1e-12f ? float3.Zero : float3.Normalize(sum);
            duplicate[index] = Vertices.Count;
            Vertices.Add(Vertices[index] + direction * distance);
            moved.Add(duplicate[index]);
        }
        var walls = new List<(int[] Face, int Slot)>();
        foreach (var f in selected)
        {
            var face = Faces[f];
            for (var i = 0; i < face.Length; i++)
            {
                var a = face[i];
                var b = face[(i + 1) % face.Length];
                // Border edges are not shared with another selected face in reverse.
                if (!directed.Contains((b, a)))
                    walls.Add(([a, b, duplicate[b], duplicate[a]], FaceMaterial(f)));
            }
            Faces[f] = face.Select(index => duplicate[index]).ToArray();
        }
        foreach (var (wall, slot) in walls) AddFace(wall, slot);
        return moved;
    }

    /// <summary>Insets each selected face individually toward its center by a fraction 0..1.</summary>
    public HashSet<int> Inset(IEnumerable<int> selectedFaces, float amount)
    {
        amount = Math.Clamp(amount, .001f, .999f);
        var inner = new HashSet<int>();
        foreach (var f in selectedFaces.Where(f => f >= 0 && f < Faces.Count).Distinct().ToArray())
        {
            var face = Faces[f];
            var center = FaceCenter(face);
            var loop = new int[face.Length];
            for (var i = 0; i < face.Length; i++)
            {
                loop[i] = Vertices.Count;
                Vertices.Add(float3.Lerp(Vertices[face[i]], center, amount));
                inner.Add(loop[i]);
            }
            Faces[f] = loop;
            for (var i = 0; i < face.Length; i++)
            {
                var j = (i + 1) % face.Length;
                AddFace([face[i], face[j], loop[j], loop[i]], FaceMaterial(f));
            }
        }
        return inner;
    }

    /// <summary>Inserts a vertex at parameter <paramref name="t"/> on each edge; adjacent faces gain the vertex.</summary>
    public Dictionary<CsgEdge, int> SplitEdges(IEnumerable<CsgEdge> edges, float t = .5f)
    {
        var inserted = new Dictionary<CsgEdge, int>();
        foreach (var edge in edges.Distinct())
        {
            if (edge.A == edge.B || edge.B >= Vertices.Count) continue;
            inserted[edge] = Vertices.Count;
            Vertices.Add(float3.Lerp(Vertices[edge.A], Vertices[edge.B], t));
        }
        if (inserted.Count == 0) return inserted;
        for (var f = 0; f < Faces.Count; f++)
        {
            var face = Faces[f];
            var loop = new List<int>(face.Length + 2);
            for (var i = 0; i < face.Length; i++)
            {
                var a = face[i];
                var b = face[(i + 1) % face.Length];
                loop.Add(a);
                if (inserted.TryGetValue(new CsgEdge(a, b), out var middle))
                    loop.Add(middle);
            }
            if (loop.Count != face.Length) Faces[f] = loop.ToArray();
        }
        return inserted;
    }

    /// <summary>
    /// Splits the selected edges at their midpoints and connects the new points across every face
    /// that received two or more of them. Returns the new connecting edges.
    /// </summary>
    public List<CsgEdge> Connect(IEnumerable<CsgEdge> edges)
    {
        var inserted = SplitEdges(edges).Values.ToHashSet();
        var created = new List<CsgEdge>();
        var count = Faces.Count;
        for (var f = 0; f < count; f++)
        {
            var positions = Faces[f].Select((index, position) => (index, position)).Where(p => inserted.Contains(p.index)).Select(p => p.position).ToArray();
            if (positions.Length < 2) continue;
            // Connect the first two new points; further points stay on the face as plain vertices.
            var face = Faces[f];
            var first = positions[0];
            var second = positions[1];
            Faces[f] = face[first..(second + 1)];
            AddFace(face[second..].Concat(face[..(first + 1)]).ToArray(), FaceMaterial(f));
            created.Add(new CsgEdge(face[first], face[second]));
        }
        return created;
    }

    /// <summary>Splits each selected face into quads around a new center vertex.</summary>
    public void SubdivideFaces(IEnumerable<int> selectedFaces)
    {
        var selected = selectedFaces.Where(f => f >= 0 && f < Faces.Count).Distinct().ToArray();
        if (selected.Length == 0) return;
        var originals = selected.ToDictionary(f => f, f => Faces[f]);
        var middles = SplitEdges(originals.Values.SelectMany(face => face.Select((index, i) => new CsgEdge(index, face[(i + 1) % face.Length]))));
        foreach (var (f, face) in originals)
        {
            var center = Vertices.Count;
            Vertices.Add(FaceCenter(face));
            var quads = new List<int[]>();
            for (var i = 0; i < face.Length; i++)
            {
                var previous = middles[new CsgEdge(face[(i + face.Length - 1) % face.Length], face[i])];
                var next = middles[new CsgEdge(face[i], face[(i + 1) % face.Length])];
                quads.Add([previous, face[i], next, center]);
            }
            Faces[f] = quads[0];
            foreach (var quad in quads.Skip(1)) AddFace(quad, FaceMaterial(f));
        }
    }

    /// <summary>Edges crossed by a loop cut through quads, starting at <paramref name="start"/> (Blender Ctrl+R).</summary>
    public List<CsgEdge> EdgeRing(CsgEdge start)
    {
        var edgeFaces = EdgeFaces();
        var ring = new List<CsgEdge> { start };
        var seen = new HashSet<CsgEdge> { start };
        if (!edgeFaces.TryGetValue(start, out var startFaces)) return ring;
        foreach (var firstFace in startFaces)
        {
            var edge = start;
            var face = firstFace;
            while (true)
            {
                var loop = Faces[face];
                if (loop.Length != 4) break;
                var at = Enumerable.Range(0, 4).First(i => new CsgEdge(loop[i], loop[(i + 1) % 4]) == edge);
                var opposite = new CsgEdge(loop[(at + 2) % 4], loop[(at + 3) % 4]);
                if (!seen.Add(opposite)) break;
                ring.Add(opposite);
                var next = edgeFaces[opposite].FirstOrDefault(other => other != face, -1);
                if (next < 0) break;
                edge = opposite;
                face = next;
            }
        }
        return ring;
    }

    /// <summary>Inserts an edge loop across the quad ring through <paramref name="edge"/>.</summary>
    public List<CsgEdge> LoopCut(CsgEdge edge) => Connect(EdgeRing(edge));

    /// <summary>Edge loop through valence-4 vertices containing <paramref name="start"/> (Blender Alt+click).</summary>
    public List<CsgEdge> EdgeLoop(CsgEdge start)
    {
        var edgeFaces = EdgeFaces();
        var vertexEdges = new Dictionary<int, List<CsgEdge>>();
        foreach (var edge in edgeFaces.Keys)
        {
            (vertexEdges.TryGetValue(edge.A, out var a) ? a : vertexEdges[edge.A] = []).Add(edge);
            (vertexEdges.TryGetValue(edge.B, out var b) ? b : vertexEdges[edge.B] = []).Add(edge);
        }
        var loop = new List<CsgEdge> { start };
        var seen = new HashSet<CsgEdge> { start };
        foreach (var origin in new[] { start.B, start.A })
        {
            var edge = start;
            var vertex = origin;
            while (vertexEdges.TryGetValue(vertex, out var around) && around.Count == 4)
            {
                var faces = edgeFaces.GetValueOrDefault(edge) ?? [];
                var touching = faces.SelectMany(f => Faces[f]).ToHashSet();
                var next = around.FirstOrDefault(candidate => candidate != edge && !touching.Contains(candidate.A == vertex ? candidate.B : candidate.A));
                if (next == default || !seen.Add(next)) break;
                loop.Add(next);
                edge = next;
                vertex = next.A == vertex ? next.B : next.A;
            }
        }
        return loop;
    }

    /// <summary>Collapses the vertices to their centroid (Blender Merge at Center).</summary>
    public void Merge(IEnumerable<int> vertices)
    {
        var group = vertices.Where(v => v >= 0 && v < Vertices.Count).Distinct().ToArray();
        if (group.Length < 2) return;
        var center = group.Aggregate(float3.Zero, (sum, v) => sum + Vertices[v]) / group.Length;
        var target = group.Min();
        Vertices[target] = center;
        var remap = Enumerable.Range(0, Vertices.Count).ToArray();
        foreach (var v in group) remap[v] = target;
        Remap(remap);
    }

    /// <summary>Merges vertices closer than <paramref name="distance"/> (Blender Merge by Distance).</summary>
    public int Weld(IEnumerable<int> vertices, float distance)
    {
        var candidates = vertices.Where(v => v >= 0 && v < Vertices.Count).Distinct().OrderBy(v => v).ToArray();
        var remap = Enumerable.Range(0, Vertices.Count).ToArray();
        var merged = 0;
        var squared = distance * distance;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (remap[candidates[i]] != candidates[i]) continue;
            for (var j = i + 1; j < candidates.Length; j++)
                if (remap[candidates[j]] == candidates[j] && float3.DistanceSquared(Vertices[candidates[i]], Vertices[candidates[j]]) <= squared)
                {
                    remap[candidates[j]] = candidates[i];
                    merged++;
                }
        }
        if (merged > 0) Remap(remap);
        return merged;
    }

    /// <summary>Reverses face winding (Blender Flip Normals). Flipping a closed region inside-out is rarely useful for CSG.</summary>
    public void Flip(IEnumerable<int> faces)
    {
        foreach (var f in faces.Where(f => f >= 0 && f < Faces.Count).Distinct())
            Array.Reverse(Faces[f]);
    }

    /// <summary>Applies an index remap, drops degenerate faces and unused vertices.</summary>
    private void Remap(int[] remap)
    {
        var faces = new List<int[]>();
        var materials = new List<int>();
        for (var f = 0; f < Faces.Count; f++)
        {
            var face = Faces[f];
            var loop = new List<int>(face.Length);
            foreach (var index in face)
            {
                var mapped = remap[index];
                if (loop.Count == 0 || loop[^1] != mapped) loop.Add(mapped);
            }
            while (loop.Count > 1 && loop[0] == loop[^1]) loop.RemoveAt(loop.Count - 1);
            if (loop.Count >= 3 && loop.Distinct().Count() == loop.Count)
            {
                faces.Add(loop.ToArray());
                materials.Add(FaceMaterial(f));
            }
        }
        Faces.Clear();
        Faces.AddRange(faces);
        FaceMaterials.Clear();
        FaceMaterials.AddRange(materials);
        RemoveUnusedVertices();
    }

    public void RemoveUnusedVertices()
    {
        var used = new bool[Vertices.Count];
        foreach (var face in Faces)
        foreach (var index in face)
            used[index] = true;
        var map = new int[Vertices.Count];
        var vertices = new List<float3>();
        for (var i = 0; i < used.Length; i++)
        {
            map[i] = used[i] ? vertices.Count : -1;
            if (used[i]) vertices.Add(Vertices[i]);
        }
        if (vertices.Count == Vertices.Count) return;
        Vertices.Clear();
        Vertices.AddRange(vertices);
        for (var f = 0; f < Faces.Count; f++)
            Faces[f] = Faces[f].Select(index => map[index]).ToArray();
    }
}
