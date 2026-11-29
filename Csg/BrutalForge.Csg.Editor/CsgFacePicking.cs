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
                var brush = CsgMeshEditor.Load(component);
                if (brush.Operation != CsgOperation.Add)
                    continue;
                var mesh = brush.EditableMesh();
                var matrix = float4x4.CreateTranslation(brush.Center) * CsgSceneSolid.BrushWorld(entity);
                var world = mesh.Vertices.Select(v => float3.Transform(v, matrix)).ToArray();
                for (var face = 0; face < mesh.Faces.Count; face++)
                    foreach (var (a, b, c) in mesh.Triangulate(face))
                        if (Intersect(origin, direction, world[a], world[b], world[c], out var distance) && (best == null || distance < best.Distance))
                            best = new(entity, component, face, distance, mesh.Faces[face].Select(i => world[i]).ToArray());
            }
        }
        return best;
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
