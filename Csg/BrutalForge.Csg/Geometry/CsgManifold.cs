using Brutal.Numerics;
using BrutalForge.Runtime.Scenes;
using ManifoldNET;

namespace BrutalForge.Runtime.Geometry;

/// <summary>
/// Manifold-backed CSG. Brushes combine through Manifold's native primitives and
/// booleans when the native runtime is present; callers fall back to the managed
/// BSP (<see cref="CsgSolid"/>) otherwise.
/// </summary>
internal static class CsgManifold
{
    private static bool? available;
    internal static bool Available => available ??= Detect();

    private static bool Detect()
    {
        try
        {
            using var probe = Manifold.Cube(1, 1, 1, true);
            return !probe.IsEmpty;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Combines brush solids into one using Manifold. Returns null when unavailable
    /// or when the operation fails, so the caller can fall back to the BSP.
    /// A positive <c>Surface</c> owner tags the brush's faces (see <see cref="CsgPolygon.SurfaceTag"/>); the tags
    /// survive the boolean as a vertex property and come back on the result polygons. Spheres and cylinders stay untagged.
    /// </summary>
    internal static CsgSolid? Combine(IEnumerable<(CsgBrushShape Shape, float3 Size, float4x4 World, CsgOperation Operation, CsgEditableMesh? Mesh, int Surface)> brushes)
    {
        Manifold? result = null;
        try
        {
            var brushIndex = 0;
            foreach (var (shape, size, world, operation, editable, surface) in brushes)
            {
                // Tagged boxes build from their editable mesh so they can carry the tag property.
                var mesh = editable ?? (surface > 0 && shape == CsgBrushShape.Box ? CsgEditableMesh.FromShape(CsgBrushShape.Box, size) : null);
                var solid = mesh != null ? Build(mesh, world, brushIndex, surface) : Build(shape, size, world);
                brushIndex++;
                if (result == null)
                {
                    result = solid;
                    continue;
                }
                var next = operation switch
                {
                    CsgOperation.Subtract => Manifold.Difference(result, solid),
                    CsgOperation.Intersect => Manifold.Intersection(result, solid),
                    _ => Manifold.Union(result, solid)
                };
                result.Dispose();
                solid.Dispose();
                result = next;
            }
            if (result == null)
                return null;
            var polygons = ToPolygons(result);
            result.Dispose();
            return new CsgSolid(polygons);
        }
        catch
        {
            result?.Dispose();
            return null;
        }
    }

    private static Manifold Build(CsgBrushShape shape, float3 size, float4x4 world)
    {
        var manifold = shape switch
        {
            CsgBrushShape.Sphere => Manifold.Sphere(size.X, 48),
            CsgBrushShape.Cylinder => Manifold.Cylinder(size.Y * 2, size.X, size.X, 48, true),
            _ => Manifold.Cube(size.X * 2, size.Y * 2, size.Z * 2, true)
        };
        // Manifold cylinders are Z-up. Brush dimensions, editing and managed CSG use Y-up.
        if (shape == CsgBrushShape.Cylinder)
            world = new float4x4(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1) * world;
        if (world == float4x4.Identity)
            return manifold;
        var transformed = manifold.Transform(
            world.M11, world.M12, world.M13,
            world.M21, world.M22, world.M23,
            world.M31, world.M32, world.M33,
            world.M41, world.M42, world.M43);
        manifold.Dispose();
        return transformed;
    }

    /// <summary>True when the mesh builds as a non-empty native manifold.</summary>
    internal static bool IsValid(CsgEditableMesh mesh)
    {
        try
        {
            using var manifold = Build(mesh, float4x4.Identity);
            return !manifold.IsEmpty;
        }
        catch (Exception error)
        {
            if (Environment.GetEnvironmentVariable("CSG_DEBUG") != null) Console.WriteLine(error);
            return false;
        }
    }

    internal static CsgEditableMesh? UnionMesh(CsgEditableMesh first, CsgEditableMesh second)
    {
        if (!Available) return null;
        try
        {
            using var a = Build(first, float4x4.Identity);
            using var b = Build(second, float4x4.Identity);
            using var joined = Manifold.Union(a, b);
            if (joined.IsEmpty) return null;
            using var data = joined.MeshGL;
            var positions = data.VerticesProperties!;
            var stride = data.PropertiesNumber;
            var indices = data.TriangleVertices!;
            var mesh = new CsgEditableMesh([], []);
            for (var i = 0; i < positions.Length; i += stride)
                mesh.Vertices.Add(Point(positions, i));
            for (var i = 0; i < indices.Length; i += 3)
                mesh.Faces.Add([(int)indices[i], (int)indices[i + 1], (int)indices[i + 2]]);
            return mesh;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds an edited mesh brush; throws when the mesh is not a closed manifold so the caller falls back to the BSP.
    /// Meshes with face materials carry a per-(brush, slot) property so the boolean never re-triangulates across a material
    /// border (it merges coplanar triangles only when their properties match).
    /// </summary>
    private static Manifold Build(CsgEditableMesh mesh, float4x4 world, int brushIndex = 0, int surface = 0)
    {
        if (mesh.HasFaceMaterials || surface > 0)
            return BuildPainted(mesh, world, brushIndex, surface);
        var mirrored = world.GetDeterminant() < 0;
        var positions = new float[mesh.Vertices.Count * 3];
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            var point = float3.Transform(mesh.Vertices[i], world);
            positions[i * 3] = point.X;
            positions[i * 3 + 1] = point.Y;
            positions[i * 3 + 2] = point.Z;
        }
        var triangles = mesh.Triangulate();
        var indices = new uint[triangles.Count * 3];
        for (var i = 0; i < triangles.Count; i++)
        {
            var (a, b, c) = triangles[i];
            indices[i * 3] = (uint)a;
            indices[i * 3 + 1] = (uint)(mirrored ? c : b);
            indices[i * 3 + 2] = (uint)(mirrored ? b : c);
        }
        using var data = new MeshGL(positions, indices, 3, null!);
        var manifold = Manifold.Create(data);
        if (manifold.Status != ManifoldError.NoError)
        {
            manifold.Dispose();
            throw new InvalidOperationException("Edited CSG mesh is not a closed manifold.");
        }
        return manifold;
    }

    /// <remarks>The fourth vertex property is the surface tag, or a negative per-(brush, slot) value for untagged brushes.</remarks>
    private static Manifold BuildPainted(CsgEditableMesh mesh, float4x4 world, int brushIndex, int surface = 0)
    {
        var mirrored = world.GetDeterminant() < 0;
        var points = mesh.Vertices.Select(v => float3.Transform(v, world)).ToArray();
        var properties = new List<float>();
        var copies = new Dictionary<(int Vertex, int Slot), uint>();
        uint Copy(int vertex, int slot)
        {
            if (copies.TryGetValue((vertex, slot), out var index)) return index;
            copies[(vertex, slot)] = index = (uint)(properties.Count / 4);
            var p = points[vertex];
            properties.Add(p.X); properties.Add(p.Y); properties.Add(p.Z);
            properties.Add(surface > 0 ? CsgPolygon.SurfaceTag(surface, slot) : -(brushIndex * 1024 + slot + 2));
            return index;
        }
        var indices = new List<uint>();
        for (var f = 0; f < mesh.Faces.Count; f++)
        {
            var slot = mesh.FaceMaterial(f);
            foreach (var (a, b, c) in mesh.Triangulate(f))
            {
                indices.Add(Copy(a, slot));
                indices.Add(Copy(mirrored ? c : b, slot));
                indices.Add(Copy(mirrored ? b : c, slot));
            }
        }
        // Copies of one position are one manifold vertex; Manifold's merge links them by position.
        // With a single slot every vertex has exactly one copy, and merging nothing crashes the native heap.
        using var data = new MeshGL(properties.ToArray(), indices.ToArray(), 4, null!);
        using var merged = copies.Count > points.Length ? Merged(data) : null;
        var manifold = Manifold.Create(merged ?? data);
        if (manifold.Status != ManifoldError.NoError)
        {
            manifold.Dispose();
            throw new InvalidOperationException($"Painted CSG mesh is not a closed manifold: {manifold.Status}, merged {merged?.VerticesNumber ?? data.VerticesNumber} of {data.VerticesNumber} vertices.");
        }
        return manifold;
    }

    [System.Runtime.InteropServices.DllImport("manifoldc")]
    private static extern nuint manifold_meshgl_size();
    [System.Runtime.InteropServices.DllImport("manifoldc")]
    private static extern IntPtr manifold_meshgl_merge(IntPtr memory, IntPtr mesh);

    /// <summary>MeshGL::Merge, which ManifoldNET does not expose: links vertex copies that differ only in properties.</summary>
    private static MeshGL Merged(MeshGL mesh)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var field = typeof(MeshGL).BaseType!.GetField("_pointer", any) ?? throw new InvalidOperationException("ManifoldNET layout changed.");
        var pointer = (IntPtr)field.GetValue(mesh)!;
        // Same ownership as ManifoldNET's own MeshGL: AllocHGlobal'd placement memory, freed on Dispose.
        var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal((nint)manifold_meshgl_size());
        var result = manifold_meshgl_merge(memory, pointer);
        return (MeshGL)Activator.CreateInstance(typeof(MeshGL), any, null, [result, true], null)!;
    }

    private static List<CsgPolygon> ToPolygons(Manifold manifold)
    {
        using var mesh = manifold.MeshGL;
        var properties = mesh.VerticesProperties!;
        var indices = mesh.TriangleVertices!;
        var stride = Math.Max(3, mesh.PropertiesNumber);
        var polygons = new List<CsgPolygon>(indices.Length / 3);
        for (var i = 0; i < indices.Length; i += 3)
            polygons.Add(new CsgPolygon(new[]
            {
                Point(properties, indices[i] * stride),
                Point(properties, indices[i + 1] * stride),
                Point(properties, indices[i + 2] * stride)
            }) { Surface = stride > 3 ? Surface(properties[indices[i] * stride + 3]) : 0 });
        return polygons;

        // Untagged brushes write negative values, and brushes built without properties read back as 0.
        static int Surface(float value) => value > .5f ? (int)MathF.Round(value) : 0;
    }

    private static float3 Point(float[] properties, int offset) => new(properties[offset], properties[offset + 1], properties[offset + 2]);
}
