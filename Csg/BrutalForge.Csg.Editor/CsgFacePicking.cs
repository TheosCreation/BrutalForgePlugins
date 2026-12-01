using System.Runtime.CompilerServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>A brush face under a ray: the face index in the brush's editable mesh and its outline in world space.</summary>
internal sealed record CsgFaceHit(AssetNode Entity, AssetNode Component, int Face, float Distance, float3[] Outline);

/// <summary>Finds the brush face nearest along a ray, across every active additive brush in the scene.</summary>
internal static class CsgFacePicking
{
    private sealed class CachedFaceMesh
    {
        public CsgBrush Brush { get; }
        public CsgEditableMesh? Mesh { get; }
        public (float3 Min, float3 Max) Bounds { get; }
        public (int A, int B, int C, int Face)[] Triangles { get; }
        public CachedFaceMesh(AssetNode component)
        {
            Brush = CsgMeshEditor.Load(component);
            if (Brush.Operation != CsgOperation.Add)
            {
                Triangles = [];
                return;
            }
            var mesh = Mesh = Brush.EditableMesh();
            if (mesh.Vertices.Count > 0) Bounds = mesh.Bounds();
            Triangles = Enumerable.Range(0, mesh.Faces.Count)
                .SelectMany(face => mesh.Triangulate(face).Select(t => (t.Item1, t.Item2, t.Item3, face))).ToArray();
        }
    }
    private static readonly ConditionalWeakTable<AssetNode, CachedFaceMesh> cached = new();
    private static readonly ConditionalWeakTable<AssetNode, object> observed = new();
    private static void Forget(object? sender, EventArgs args)
    {
        for (var node = sender as AssetNode; node != null; node = node.Parent)
            if (cached.Remove(node)) return;
    }

    /// <summary>The scene view ray through a screen point, from the view and projection the editor hands its scene tools.</summary>
    internal static (float3 Origin, float3 Direction) Ray(float4x4 view, float4x4 projection, float2 origin, float2 size, float2 point)
    {
        var ndc = new float2((point.X - origin.X) / Math.Max(1, size.X) * 2 - 1, 1 - (point.Y - origin.Y) / Math.Max(1, size.Y) * 2);
        float4x4.Invert(view * projection, out var inverse);
        var near = float4.Transform(new float4(ndc.X, ndc.Y, -1, 1), inverse);
        var far = float4.Transform(new float4(ndc.X, ndc.Y, 1, 1), inverse);
        var start = new float3(near.X, near.Y, near.Z) / near.W;
        var end = new float3(far.X, far.Y, far.Z) / far.W;
        return (start, float3.Normalize(end - start));
    }

    /// <summary>
    /// The nearest face of an enabled, active additive brush hit by the ray, or null. Subtract and intersect brushes carve the
    /// visible surface rather than owning faces, so they are not painted directly.
    /// </summary>
    internal static CsgFaceHit? Pick(SceneDocument scene, float3 origin, float3 direction)
    {
        CsgFaceHit? best = null;
        foreach (var entity in scene.Entities)
        {
            if (entity.AncestorsAndSelf("entity").Any(e => (bool?)e.Property("active") == false))
                continue;
            foreach (var component in entity.Children("component").Where(CsgBrushGizmos.Supported))
            {
                if ((bool?)component.Property("enabled") == false)
                    continue;
                var entry = cached.GetValue(component, c =>
                {
                    observed.GetValue(c, node =>
                    {
                        node.Changed += Forget;
                        return new object();
                    });
                    return new CachedFaceMesh(c);
                });
                if (entry.Mesh is not { } mesh || entry.Triangles.Length == 0)
                    continue;
                var matrix = float4x4.CreateTranslation(entry.Brush.Center) * CsgSceneSolid.BrushWorld(entity);
                if (!float4x4.Invert(matrix, out var inverse)) continue;
                var start = float3.Transform(origin, inverse);
                var ray = float3.TransformNormal(direction, inverse);
                if (!HitsBounds(start, ray, entry.Bounds.Min, entry.Bounds.Max, best?.Distance ?? float.PositiveInfinity))
                    continue;
                var nearest = best?.Distance ?? float.PositiveInfinity;
                var picked = -1;
                foreach (var (a, b, c, face) in entry.Triangles)
                    if (Intersect(start, ray, mesh.Vertices[a], mesh.Vertices[b], mesh.Vertices[c], out var distance) && distance < nearest)
                    {
                        nearest = distance;
                        picked = face;
                    }
                if (picked >= 0)
                    best = new(entity, component, picked, nearest, mesh.Faces[picked].Select(i => float3.Transform(mesh.Vertices[i], matrix)).ToArray());
            }
        }
        return best;
    }

    private static bool HitsBounds(float3 start, float3 direction, float3 min, float3 max, float far)
    {
        var near = 0f;
        for (var axis = 0; axis < 3; axis++)
        {
            if (Math.Abs(direction[axis]) < 1e-12f)
            {
                if (start[axis] < min[axis] || start[axis] > max[axis]) return false;
                continue;
            }
            var a = (min[axis] - start[axis]) / direction[axis];
            var b = (max[axis] - start[axis]) / direction[axis];
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
            if (near > far) return false;
        }
        return true;
    }

    /// <summary>Moller-Trumbore ray/triangle test, both sides.</summary>
    private static bool Intersect(float3 origin, float3 direction, float3 a, float3 b, float3 c, out float distance)
    {
        distance = 0;
        float3 ab = b - a, ac = c - a;
        var p = float3.Cross(direction, ac);
        var determinant = float3.Dot(ab, p);
        if (MathF.Abs(determinant) < 1e-9f)
            return false;
        var inverse = 1 / determinant;
        var t = origin - a;
        var u = float3.Dot(t, p) * inverse;
        if (u < 0 || u > 1)
            return false;
        var q = float3.Cross(t, ab);
        var v = float3.Dot(direction, q) * inverse;
        if (v < 0 || u + v > 1)
            return false;
        distance = float3.Dot(ac, q) * inverse;
        return distance > 1e-4f;
    }
}
