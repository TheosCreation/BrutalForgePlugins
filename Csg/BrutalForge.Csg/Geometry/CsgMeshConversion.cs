using Brutal.Numerics;

namespace BrutalForge.Runtime.Geometry;

/// <summary>One source triangle for <see cref="CsgMeshConversion"/>, counter-clockwise viewed from outside.</summary>
public readonly record struct CsgSourceTriangle(float3 A, float3 B, float3 C, string Material);

/// <summary>
/// A converted mesh brush. <see cref="Materials"/>[0] is the brush material; entry n is face material slot n.
/// <see cref="Method"/> records how the solid was made: closed, capped or shell.
/// </summary>
public sealed record CsgConversion(CsgEditableMesh Mesh, string[] Materials, string Method);

/// <summary>
/// Turns arbitrary render triangles (often open: hidden faces deleted, split per material) into a closed editable mesh
/// brush without moving any surface it shows. In order: the welded mesh as it is; the mesh with flat holes (deleted hidden
/// faces) capped; or the surface thickened inward into a thin shell. Coplanar neighbouring triangles with one material merge into polygon faces.
/// </summary>
public static class CsgMeshConversion
{
    /// <summary>True when the mesh can enter a native boolean (closed, consistently wound, positive volume).</summary>
    public static bool IsSolid(CsgEditableMesh mesh) => mesh.IsClosed() && SignedVolume(mesh) > 1e-9f && (!CsgManifold.Available || CsgManifold.IsValid(mesh));

    public static CsgConversion? Convert(IReadOnlyList<CsgSourceTriangle> source, float weld = 1e-3f, float shellThickness = .05f)
    {
        var vertices = new List<float3>();
        var lookup = new Dictionary<(long, long, long), int>();
        int Vertex(float3 p)
        {
            var key = ((long)MathF.Round(p.X / weld), (long)MathF.Round(p.Y / weld), (long)MathF.Round(p.Z / weld));
            if (!lookup.TryGetValue(key, out var index))
            {
                lookup[key] = index = vertices.Count;
                vertices.Add(p);
            }
            return index;
        }
        var materialArea = new Dictionary<string, float>(StringComparer.Ordinal);
        var triangles = new List<(int A, int B, int C, string Material)>();
        var seen = new HashSet<(int, int, int)>();
        foreach (var t in source)
        {
            int a = Vertex(t.A), b = Vertex(t.B), c = Vertex(t.C);
            if (a == b || b == c || a == c) continue;
            var area = float3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).Length() * .5f;
            if (area < weld * weld) continue;
            // Double-sided or repeated triangles keep their first copy.
            var sorted = new[] { a, b, c }.Order().ToArray();
            if (!seen.Add((sorted[0], sorted[1], sorted[2]))) continue;
            triangles.Add((a, b, c, t.Material));
            materialArea[t.Material] = materialArea.GetValueOrDefault(t.Material) + area;
        }
        if (triangles.Count == 0) return null;
        var materials = materialArea.OrderByDescending(m => m.Value).Select(m => m.Key).ToList();
        int Slot(string material) => Math.Max(0, materials.IndexOf(material));
        var size = vertices.Aggregate((Min: vertices[0], Max: vertices[0]), (b, v) => (float3.Min(b.Min, v), float3.Max(b.Max, v)));
        var extent = Math.Max(1e-3f, (size.Max - size.Min).Length());

        CsgConversion? Try(string method, List<float3> points, List<(int A, int B, int C, int Slot)> faces)
        {
            // Orient before merging: reversed polygon loops ear-clip differently from the loops validated in Merge.
            var volume = faces.Sum(t => float3.Dot(points[t.A], float3.Cross(points[t.B], points[t.C])));
            if (volume < 0)
                faces = faces.Select(t => (t.A, t.C, t.B, t.Slot)).ToList();
            var mesh = Merge(points, faces, extent * 1e-5f);
            mesh.RemoveUnusedVertices();
            return IsSolid(mesh) ? new(mesh, materials.ToArray(), method) : null;
        }
        var slotted = triangles.Select(t => (t.A, t.B, t.C, Slot(t.Material))).ToList();

        if (Try("closed", vertices, slotted) is { } closed) return closed;
        // Holes whose border is flat are exactly the missing hidden faces: fill them.
        if (Cap(vertices, slotted, extent * 1e-4f) is { } capped && Try("capped", vertices, capped) is { } filled) return filled;
        // Anything else is thickened inward, so no surface the source showed moves and no volume pokes out of it.
        if (Shell(vertices, slotted, shellThickness) is var (shellPoints, shellFaces) && Try("shell", shellPoints, shellFaces) is { } shell) return shell;
        return null;
    }

    private static float3 Normal(List<float3> v, int a, int b, int c)
    {
        var n = float3.Cross(v[b] - v[a], v[c] - v[a]);
        return n.LengthSquared() < 1e-20f ? float3.Zero : float3.Normalize(n);
    }

    internal static float SignedVolume(CsgEditableMesh mesh)
    {
        var volume = 0f;
        foreach (var (a, b, c) in mesh.Triangulate())
            volume += float3.Dot(mesh.Vertices[a], float3.Cross(mesh.Vertices[b], mesh.Vertices[c]));
        return volume / 6;
    }

    /// <summary>Closes an open surface into a shell <paramref name="thickness"/> deep behind it, offset along vertex normals.</summary>
    private static (List<float3>, List<(int A, int B, int C, int Slot)>)? Shell(List<float3> v, List<(int A, int B, int C, int Slot)> top, float thickness)
    {
        var normals = new Dictionary<int, float3>();
        foreach (var t in top)
        {
            var n = float3.Cross(v[t.B] - v[t.A], v[t.C] - v[t.A]);
            foreach (var i in new[] { t.A, t.B, t.C }) normals[i] = normals.GetValueOrDefault(i) + n;
        }
        var points = new List<float3>(v);
        var below = new Dictionary<int, int>();
        foreach (var (i, sum) in normals)
        {
            if (sum.LengthSquared() < 1e-20f) return null;
            below[i] = points.Count;
            points.Add(v[i] - float3.Normalize(sum) * thickness);
        }
        var faces = new List<(int, int, int, int)>(top);
        var directed = new HashSet<(int, int)>();
        foreach (var t in top)
        {
            faces.Add((below[t.A], below[t.C], below[t.B], CsgEditableMesh.HiddenSlot));
            foreach (var e in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) }) directed.Add(e);
        }
        foreach (var t in top)
        foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            if (!directed.Contains((b, a)))
            {
                faces.Add((b, a, below[a], CsgEditableMesh.HiddenSlot));
                faces.Add((b, below[a], below[b], CsgEditableMesh.HiddenSlot));
            }
        return (points, faces);
    }

    /// <summary>Adds a face over every hole: each loop of edges with no opposite edge. Null when a hole's border is ambiguous.</summary>
    private static List<(int A, int B, int C, int Slot)>? Cap(List<float3> points, List<(int A, int B, int C, int Slot)> triangles, float flatness)
    {
        var directed = new Dictionary<(int, int), int>();
        foreach (var t in triangles)
        foreach (var e in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            directed[e] = directed.GetValueOrDefault(e) + 1;
        if (directed.Values.Any(n => n > 1)) return null;
        // A hole border edge a->b needs the cap edge b->a; caps chain b->a->...
        var next = new Dictionary<int, int>();
        foreach (var (a, b) in directed.Keys)
            if (!directed.ContainsKey((b, a)))
            {
                if (next.ContainsKey(b)) return null;
                next[b] = a;
            }
        if (next.Count == 0) return null;
        var result = new List<(int, int, int, int)>(triangles);
        var loops = new List<List<int>>();
        var visited = new HashSet<int>();
        foreach (var start in next.Keys)
        {
            if (visited.Contains(start)) continue;
            var loop = new List<int>();
            var at = start;
            while (visited.Add(at))
            {
                loop.Add(at);
                if (!next.TryGetValue(at, out at)) return null;
            }
            if (at != start || loop.Count < 3) return null;
            // Only flat holes are missing faces; a twisted border means more than a face is gone.
            var normal = float3.Zero;
            for (var i = 0; i < loop.Count; i++)
            {
                var a = points[loop[i]];
                var b = points[loop[(i + 1) % loop.Count]];
                normal += new float3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
            }
            if (normal.LengthSquared() < 1e-20f) return null;
            normal = float3.Normalize(normal);
            var d = float3.Dot(normal, points[loop[0]]);
            if (loop.Any(i => MathF.Abs(float3.Dot(normal, points[i]) - d) > flatness)) return null;
            loops.Add(loop);
        }
        // Ear-clip each cap loop (concave borders are common); Merge turns flat caps back into one polygon face.
        foreach (var loop in loops)
        {
            var temporary = new CsgEditableMesh(points, [loop.ToArray()]);
            foreach (var (x, y, z) in temporary.Triangulate(0))
                result.Add((x, y, z, CsgEditableMesh.HiddenSlot));
        }
        return result;
    }

    /// <summary>Merges coplanar neighbouring triangles of one slot into polygon faces; groups with holes stay triangles.</summary>
    private static CsgEditableMesh Merge(List<float3> points, List<(int A, int B, int C, int Slot)> triangles, float tolerance)
    {
        var parent = Enumerable.Range(0, triangles.Count).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        var normals = triangles.Select(t => Normal(points, t.A, t.B, t.C)).ToArray();
        var byEdge = new Dictionary<(int, int), int>();
        for (var i = 0; i < triangles.Count; i++)
        {
            var t = triangles[i];
            foreach (var e in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                byEdge[e] = i;
        }
        for (var i = 0; i < triangles.Count; i++)
        {
            var t = triangles[i];
            foreach (var (a, b) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                if (byEdge.TryGetValue((b, a), out var j) && triangles[j].Slot == t.Slot && float3.Dot(normals[i], normals[j]) > .99999f
                    && MathF.Abs(float3.Dot(normals[i], points[triangles[j].A] - points[t.A])) < tolerance)
                    parent[Find(i)] = Find(j);
        }
        var faces = new List<int[]>();
        var slots = new List<int>();
        foreach (var group in Enumerable.Range(0, triangles.Count).GroupBy(Find))
        {
            var members = group.ToList();
            var slot = triangles[members[0]].Slot;
            if (members.Count > 1 && Loop(members) is { } loop && Faithful(loop, members))
            {
                faces.Add(loop);
                slots.Add(slot);
                continue;
            }
            foreach (var m in members)
            {
                faces.Add([triangles[m].A, triangles[m].B, triangles[m].C]);
                slots.Add(slot);
            }
        }
        return new CsgEditableMesh(new List<float3>(points), faces, slots);

        // The brush ear-clips each face at bake time; keep a merged face only when that reproduces the source area exactly
        // and folds nothing (long faces with many collinear border vertices can defeat the clipper).
        bool Faithful(int[] loop, List<int> members)
        {
            var normal = normals[members[0]];
            var expected = members.Sum(m => float3.Dot(float3.Cross(points[triangles[m].B] - points[triangles[m].A], points[triangles[m].C] - points[triangles[m].A]), normal));
            var actual = 0f;
            foreach (var (a, b, c) in new CsgEditableMesh(points, [loop]).Triangulate(0))
            {
                var area = float3.Dot(float3.Cross(points[b] - points[a], points[c] - points[a]), normal);
                if (area < -tolerance * tolerance) return false;
                actual += area;
            }
            return MathF.Abs(actual - expected) <= Math.Max(1e-6f, expected * 1e-4f);
        }

        int[]? Loop(List<int> members)
        {
            var edges = new HashSet<(int, int)>();
            foreach (var m in members)
            {
                var t = triangles[m];
                foreach (var e in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                    if (!edges.Remove((e.Item2, e.Item1))) edges.Add(e);
            }
            var next = new Dictionary<int, int>();
            foreach (var (a, b) in edges)
                if (!next.TryAdd(a, b)) return null;
            var start = edges.First().Item1;
            var loop = new List<int>();
            var at = start;
            do
            {
                loop.Add(at);
                if (!next.TryGetValue(at, out at) || loop.Count > edges.Count) return null;
            } while (at != start);
            return loop.Count == edges.Count ? loop.ToArray() : null;
        }
    }
}
