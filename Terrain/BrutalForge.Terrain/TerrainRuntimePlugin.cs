using System.Runtime.CompilerServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Rendering;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Terrain;

public sealed class TerrainRuntimePlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => Register();
    public static void Register()
    {
        BuiltinComponents.Register<Terrain>(Terrain.TypeId);
        SceneGeometryExtensions.Register(new TerrainGeometryProvider());
        // The sculpt tool outlines terrain itself; a selection silhouette would rebuild over every triangle each sculpted frame.
        BrutalForge.Runtime.Rendering.SceneRenderer.ExcludeFromSelectionOutline(Terrain.TypeId);
    }
}

/// <summary>
/// Emits terrain render surfaces and static collision triangles at scene load. The active
/// physics backend (Jolt by default) builds its static mesh from <see cref="SceneGeometry.Collision"/>.
/// </summary>
public sealed class TerrainGeometryProvider : ISceneGeometryProvider
{
    public string Id => "brutalforge.terrain";
    public bool Supports(AssetNode component) => (string?)component.Property("type") == Terrain.TypeId;

    /// <summary>
    /// Terrain placement in render space. Imported (non-native) level entities keep converted-handedness
    /// transforms that render mirrored on Z, matching CSG brushes and editor gizmos.
    /// </summary>
    public static float4x4 TerrainWorld(AssetNode entity)
    {
        var world = SceneDocument.World(entity);
        var transform = entity.Child("transform");
        if ((bool?)transform?.Property("native") == true) return world;
        var root = entity.Ancestors().LastOrDefault() ?? entity;
        if (root.Name != "level" && !(root.Name == "prefab" && transform?.Property("world") != null)) return world;
        var reflect = float4x4.CreateScale(1, 1, -1);
        return reflect * world * reflect;
    }

    internal static IEnumerable<(AssetNode Entity, AssetNode Component, Terrain Terrain)> Find(AssetNode root, GameAssetCatalog? catalog = null)
        => root.DescendantsAndSelf("entity").Where(AcousticScene.Enabled).SelectMany(entity => entity.Children("component")
            .Where(c => (string?)c.Property("type") == Terrain.TypeId && (bool?)c.Property("enabled") != false)
            // A texture the game no longer ships (or a Workshop level picked from the full source catalog) is left unset
            // instead of failing the whole level.
            .Select(c => (entity, c, (Terrain)ComponentDocument.Load(typeof(Terrain), c, catalog, null, allowMissingAssetReferences: true))));

    public void Append(SceneGeometry scene, AssetNode document, GameAssetCatalog? catalog)
    {
        foreach (var (entity, _, terrain) in Find(document, catalog))
        {
            var field = TerrainHeightfield.From(terrain);
            var world = TerrainWorld(entity);
            var mesh = field.BuildMesh(world, terrain.TextureScale, terrain.FlatShading, terrain.WorldTexture);
            // Layers add one blended overlay surface per material over the base; empty layers use the base material.
            if (terrain.Layers.Length > 0)
                mesh = field.PaintLayers(mesh, terrain.Layers.Length);
            foreach (var vertex in mesh.Vertices)
            {
                scene.Min = float3.Min(scene.Min, vertex.Position);
                scene.Max = float3.Max(scene.Max, vertex.Position);
            }
            string Key(int slot)
            {
                var materialId = (slot > 0 && slot <= terrain.Layers.Length ? terrain.Layers[slot - 1] : null)?.Id ?? terrain.Material?.Id ?? "";
                var key = string.IsNullOrEmpty(materialId) ? "builtin/untextured" : materialId.ToLowerInvariant();
                if (catalog != null && !scene.Materials.ContainsKey(key))
                    scene.Materials[key] = GameMaterial.Load(catalog, materialId);
                return key;
            }
            scene.Surfaces.AddRange(mesh.ToSurfaces(Key, (string?)entity.Property("id")));
            if (terrain.GrassMaterial?.Id is { Length: > 0 } grassId)
            {
                var grassKey = grassId.ToLowerInvariant();
                if (catalog != null && !scene.Materials.ContainsKey(grassKey))
                    scene.Materials[grassKey] = GameMaterial.Load(catalog, grassId);
                if (TerrainGrass.Build(field, terrain, world, grassKey, (string?)entity.Property("id")) is { } grass)
                    scene.Surfaces.Add(grass);
            }
            if (terrain.Collider)
                scene.Collision.AddRange(field.CollisionTriangles(world));
        }
    }

    private sealed class Boundary : ISceneBoundary
    {
        private readonly SceneTriangle[] triangles;
        public Boundary(TerrainHeightfield field, float4x4 world)
        {
            var mesh = field.BuildMesh(world, 1, true);
            triangles = new SceneTriangle[mesh.Vertices.Length / 3];
            // Mesh indices stay counter-clockwise in local space; keep polygon winding consistent with the world normal.
            int second = mesh.Clockwise ? 2 : 1, third = mesh.Clockwise ? 1 : 2;
            for (var i = 0; i < triangles.Length; i++)
                triangles[i] = new(mesh.Vertices[i * 3].Position, mesh.Vertices[i * 3 + second].Position, mesh.Vertices[i * 3 + third].Position, mesh.Vertices[i * 3].Normal);
            Polygons = triangles.Select(t => new ScenePolygon([t.A, t.B, t.C], t.Normal, float3.Dot(t.Normal, t.A))).ToArray();
        }
        public IReadOnlyList<ScenePolygon> Polygons { get; }
        public IEnumerable<SceneTriangle> Triangulate() => triangles;
    }
    private sealed record CachedPart(string Signature, SceneGeometryPart Part);
    private static readonly ConditionalWeakTable<AssetNode, CachedPart> parts = new();

    /// <summary>Engine-native scene previews. Cached per component so unchanged terrain is not re-baked.</summary>
    public SceneGeometryPart[] GetParts(SceneDocument scene) => Find(scene.Root).Select(entry =>
    {
        var world = TerrainWorld(entry.Entity);
        var signature = entry.Component.ToJson() + world;
        if (parts.TryGetValue(entry.Component, out var cached) && cached.Signature == signature) return cached.Part;
        var part = new SceneGeometryPart(entry.Terrain.Material?.Id ?? "", entry.Terrain.Collider, new Boundary(TerrainHeightfield.From(entry.Terrain), world));
        parts.AddOrUpdate(entry.Component, new(signature, part));
        return part;
    }).ToArray();

    public void TransferCache(AssetNode source, AssetNode target) { }

    public IEnumerable<AcousticTriangle> AcousticGeometry(SceneDocument scene, GameAssetCatalog? catalog, IReadOnlyDictionary<string, int> materialByEntity)
    {
        foreach (var (entity, _, terrain) in Find(scene.Root, catalog))
        {
            var material = materialByEntity.GetValueOrDefault((string)entity.Property("id")!, -1);
            if (material < 0) continue;
            foreach (var t in TerrainHeightfield.From(terrain).CollisionTriangles(TerrainWorld(entity)))
                yield return new(t.A, t.B, t.C, material);
        }
    }

    public Func<AssetNode, IEnumerable<SceneTriangle>> PreparePicking(AssetNode scene)
    {
        var terrains = Find(scene).ToArray();
        return entity => terrains.Where(t => t.Entity == entity).SelectMany(t =>
            TerrainHeightfield.From(t.Terrain).CollisionTriangles(TerrainWorld(entity))
                .Select(c => new SceneTriangle(c.A, c.B, c.C, float3.Normalize(float3.Cross(c.B - c.A, c.C - c.A)))));
    }

    public (float3 Min, float3 Max)? Bounds(AssetNode component)
    {
        if (!Supports(component)) return null;
        var terrain = (Terrain)ComponentDocument.Load(typeof(Terrain), component, allowMissingAssetReferences: true);
        var (min, max) = TerrainHeightfield.From(terrain).HeightRange();
        var half = new float2(Math.Max(.01f, terrain.Size.X), Math.Max(.01f, terrain.Size.Y)) * .5f;
        return (new(-half.X, min, -half.Y), new(half.X, Math.Max(max, min + .01f), half.Y));
    }

    public bool CreateObject(string kind, SceneDocument scene, AssetNode entity)
    {
        if (kind != "Terrain") return false;
        entity.Add(BuiltinComponents.Create(new Terrain()));
        return true;
    }
}
