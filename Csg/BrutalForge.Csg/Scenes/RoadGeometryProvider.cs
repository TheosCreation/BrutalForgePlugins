using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Csg;

/// <summary>
/// Emits road meshes and static collision at scene load. A road's material is made from its texture alone: the surface's
/// material key is the texture's asset path (which the renderer loads directly) with a Retro material registered for it.
/// </summary>
public sealed class RoadGeometryProvider : ISceneGeometryProvider
{
    public string Id => "brutalforge.road";
    public bool Supports(AssetNode component) => (string?)component.Property("type") == Road.TypeId;

    /// <summary>Road placement in render space; imported (non-native) level entities render mirrored on Z, like CSG brushes.</summary>
    public static float4x4 RoadWorld(AssetNode entity)
    {
        var world = SceneDocument.World(entity);
        var transform = entity.Child("transform");
        if ((bool?)transform?.Property("native") == true) return world;
        var root = entity.Ancestors().LastOrDefault() ?? entity;
        if (root.Name != "level" && !(root.Name == "prefab" && transform?.Property("world") != null)) return world;
        var reflect = float4x4.CreateScale(1, 1, -1);
        return reflect * world * reflect;
    }

    internal static IEnumerable<(AssetNode Entity, AssetNode Component, Road Road)> Find(AssetNode root)
        => root.DescendantsAndSelf("entity").Where(AcousticScene.Enabled).SelectMany(entity => entity.Children("component")
            .Where(c => (string?)c.Property("type") == Road.TypeId && (bool?)c.Property("enabled") != false)
            .Select(c => (entity, c, (Road)ComponentDocument.Load(typeof(Road), c, allowMissingAssetReferences: true))));

    /// <summary>The surface material key for a road's texture: its asset path, or the untextured material.</summary>
    public static string MaterialKey(Road road, GameAssetCatalog? catalog)
        => catalog != null && road.Texture.Length > 0 && catalog.Assets.TryGetValue(road.Texture, out var texture) ? texture.Path : "builtin/untextured";

    public void Append(SceneGeometry scene, AssetNode document, GameAssetCatalog? catalog)
    {
        foreach (var (entity, _, road) in Find(document))
        {
            var mesh = RoadMesh.Build(road, RoadWorld(entity));
            if (mesh.Indices.Length == 0) continue;
            foreach (var vertex in mesh.Vertices)
            {
                scene.Min = float3.Min(scene.Min, vertex.Position);
                scene.Max = float3.Max(scene.Max, vertex.Position);
            }
            var key = MaterialKey(road, catalog);
            if (key != "builtin/untextured" && !scene.Materials.ContainsKey(key))
                scene.Materials[key] = new GameMaterial { Shader = "Native/Retro", Diffuse = key };
            scene.Surfaces.Add(new MapSurface(key, mesh.Vertices, mesh.Indices) { Entity = (string?)entity.Property("id"), DoubleSided = true });
            if (road.Collider)
                scene.Collision.AddRange(mesh.Triangles());
        }
    }

    private sealed class Boundary(RoadMesh mesh) : ISceneBoundary
    {
        private readonly SceneTriangle[] triangles = mesh.Triangles()
            .Select(t => new SceneTriangle(t.A, t.B, t.C, Normal(t))).Where(t => t.Normal != float3.Zero).ToArray();
        public IReadOnlyList<ScenePolygon> Polygons => triangles.Select(t => new ScenePolygon([t.A, t.B, t.C], t.Normal, float3.Dot(t.Normal, t.A))).ToArray();
        public IEnumerable<SceneTriangle> Triangulate() => triangles;
    }

    private static float3 Normal(BrutalForge.Runtime.Physics.CollisionTriangle t)
    {
        var cross = float3.Cross(t.B - t.A, t.C - t.A);
        return cross.LengthSquared() < 1e-12f ? float3.Zero : float3.Normalize(cross);
    }

    public SceneGeometryPart[] GetParts(SceneDocument scene) => Find(scene.Root)
        .Select(entry => new SceneGeometryPart(entry.Road.Texture, entry.Road.Collider, new Boundary(RoadMesh.Build(entry.Road, RoadWorld(entry.Entity)))))
        .ToArray();

    public void TransferCache(AssetNode source, AssetNode target) { }

    public IEnumerable<AcousticTriangle> AcousticGeometry(SceneDocument scene, GameAssetCatalog? catalog, IReadOnlyDictionary<string, int> materialByEntity)
    {
        foreach (var (entity, _, road) in Find(scene.Root))
        {
            var material = materialByEntity.GetValueOrDefault((string)entity.Property("id")!, -1);
            if (material < 0) continue;
            foreach (var t in RoadMesh.Build(road, RoadWorld(entity)).Triangles())
                yield return new(t.A, t.B, t.C, material);
        }
    }

    public Func<AssetNode, IEnumerable<SceneTriangle>> PreparePicking(AssetNode scene)
    {
        var roads = Find(scene).ToArray();
        return entity => roads.Where(r => r.Entity == entity).SelectMany(r => RoadMesh.Build(r.Road, RoadWorld(entity)).Triangles()
            .Select(t => new SceneTriangle(t.A, t.B, t.C, Normal(t))).Where(t => t.Normal != float3.Zero));
    }

    public (float3 Min, float3 Max)? Bounds(AssetNode component)
    {
        if (!Supports(component)) return null;
        var road = (Road)ComponentDocument.Load(typeof(Road), component, allowMissingAssetReferences: true);
        var mesh = RoadMesh.Build(road, float4x4.Identity);
        if (mesh.Vertices.Length == 0) return (float3.Zero, float3.Zero);
        var min = mesh.Vertices.Select(v => v.Position).Aggregate(float3.Min);
        var max = mesh.Vertices.Select(v => v.Position).Aggregate(float3.Max);
        return (min, max);
    }

    public bool CreateObject(string kind, SceneDocument scene, AssetNode entity)
    {
        if (kind != "Road") return false;
        entity.Add(BuiltinComponents.Create(new Road()));
        return true;
    }
}
