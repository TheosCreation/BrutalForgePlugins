using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Rendering;

namespace BrutalForge.Runtime.Scenes;

/// <summary>
/// Turns authored <see cref="CsgBrush"/> entities into render and collision geometry.
/// All active brushes in the document combine into one solid in declaration order;
/// per-object grouping is layered on top once the editor assigns groups.
/// </summary>
public static class CsgSceneEmission
{
    public static void Append(SceneGeometry scene, AssetNode document, GameAssetCatalog? catalog = null)
    {
        var collisionStart = scene.Collision.Count;
        foreach (var part in CsgSceneSolid.Evaluate(document, catalog))
        {
        var solid = part.Solid;
        var mesh = CsgMeshBake.Build(solid, part.TextureScale, part.TextureFrame);
        if (!part.Visible)
        {
            if (part.Collider)
                for (var i = 0; i < mesh.Parts[0].Length; i += 3)
                    scene.Collision.Add(new CollisionTriangle(mesh.Vertices[mesh.Parts[0][i]].Position, mesh.Vertices[mesh.Parts[0][i + 1]].Position, mesh.Vertices[mesh.Parts[0][i + 2]].Position) { Layer = part.Layer });
            continue;
        }
        foreach (var vertex in mesh.Vertices)
        {
            scene.Min = float3.Min(scene.Min, vertex.Position);
            scene.Max = float3.Max(scene.Max, vertex.Position);
        }
        var materialId = part.MaterialId;
        var key = string.IsNullOrEmpty(materialId) ? "builtin/untextured" : materialId.ToLowerInvariant();
        if (catalog != null && !scene.Materials.ContainsKey(key))
            scene.Materials[key] = GameMaterial.Load(catalog, materialId);
        // CSG surfaces draw from both sides: one-sided model walls rebuilt as brushes must stay visible from behind.
        scene.Surfaces.Add(new MapSurface(key, mesh.Vertices, mesh.Parts[0]) { DoubleSided = true, Brush = true });
        if (part.Collider)
        {
            var indices = mesh.Parts[0];
            for (var i = 0; i < indices.Length; i += 3)
                scene.Collision.Add(new CollisionTriangle(
                    mesh.Vertices[indices[i]].Position,
                    mesh.Vertices[indices[i + 1]].Position,
                    mesh.Vertices[indices[i + 2]].Position) { Layer = part.Layer });
        }
        }
        // Slope colliders are collision only: never drawn, on their own layer.
        foreach (var (layer, hulls) in CsgSceneSolid.Slopes(document, catalog))
            foreach (var hull in hulls)
                foreach (var (a, b, c) in hull.Triangles())
                    scene.Collision.Add(new CollisionTriangle(a, b, c) { Layer = layer });
        scene.BrushCollision = (collisionStart, scene.Collision.Count - collisionStart);
    }
}
