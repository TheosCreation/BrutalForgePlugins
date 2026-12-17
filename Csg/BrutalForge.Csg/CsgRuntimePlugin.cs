using System.Runtime.CompilerServices;
using Brutal.Numerics;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Csg;
public sealed class CsgRuntimePlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => Register();
    public static void Register()
    {
        BuiltinComponents.Register<CsgBrush>("Engine.CsgBrush");
        SceneGeometryExtensions.Register(new CsgGeometryProvider());
        BuiltinComponents.Register<Road>(Road.TypeId);
        BuiltinComponents.Register<PrefabArray>("Engine.PrefabArray");
        SceneGeometryExtensions.Register(new RoadGeometryProvider());
    }
}
public sealed class CsgGeometryProvider : ISceneGeometryProvider
{
    public string Id => "brutalforge.csg";
    public bool Supports(AssetNode component) => (string?)component.Property("type") == "Engine.CsgBrush";
    private sealed class Boundary(CsgSolid solid) : ISceneBoundary
    {
        public IReadOnlyList<ScenePolygon> Polygons { get; } = solid.Polygons.Select(p => new ScenePolygon(p.Vertices,p.PlaneNormal,p.PlaneD)).ToArray();
        public IEnumerable<SceneTriangle> Triangulate() => solid.Triangulate().Select(t => new SceneTriangle(t.A,t.B,t.C,t.Normal));
    }
    private static readonly ConditionalWeakTable<CsgSolid,Boundary> boundaries = new();
    /// <summary>Engine-native previews draw these parts, so hidden faces are left out (scene emission still collides with them).</summary>
    public SceneGeometryPart[] GetParts(SceneDocument scene) => CsgSceneSolid.GetParts(scene).Where(p => p.Visible)
        .Select(p => new SceneGeometryPart(p.MaterialId,p.Collider,boundaries.GetValue(p.Solid,s => new Boundary(s)))
        {
            Projection = new SceneTextureProjection(p.TextureFrame, p.TextureScale)
        }).ToArray();
    public void Append(SceneGeometry scene, AssetNode document, GameAssetCatalog? catalog) => CsgSceneEmission.Append(scene,document,catalog);
    public void TransferCache(AssetNode source,AssetNode target) => CsgSceneSolid.TransferCache(source,target);
    public void ClearCache(AssetNode root) => CsgSceneSolid.ClearCache(root);
    public IEnumerable<AcousticTriangle> AcousticGeometry(SceneDocument scene, GameAssetCatalog? catalog, IReadOnlyDictionary<string,int> materialByEntity)
    {
        // Apply all cutters regardless of hierarchy order, preserving their own descendant solids.
        var brushes = scene.Entities.Where(AcousticScene.Enabled).SelectMany(entity => entity.Children("component")
            .Where(c => (string?)c.Property("type") == "Engine.CsgBrush" && (bool?)c.Property("enabled") != false)
            .Select(c => (Entity: entity, Brush: CsgSceneSolid.LoadBrush(c, catalog), World: CsgSceneSolid.BrushWorld(entity),
                Material: materialByEntity.GetValueOrDefault((string)entity.Property("id")!, -1)))).ToArray();
        foreach (var material in brushes.Where(b => b.Brush.Operation == CsgOperation.Add && b.Material >= 0).Select(b => b.Material).Distinct())
        {
            var modifiers = brushes.Where(b => b.Brush.Operation != CsgOperation.Add).ToArray();
            var groups = brushes.Where(b => b.Brush.Operation == CsgOperation.Add && b.Material == material)
                .GroupBy(add => string.Join(",", modifiers.Select((modifier, i) => (modifier, i))
                    .Where(m => m.modifier.Brush.Operation != CsgOperation.Subtract || !add.Entity.Ancestors("entity").Contains(m.modifier.Entity))
                    .Select(m => m.i)));
            BrutalForge.Runtime.Geometry.CsgSolid? combined = null;
            foreach (var group in groups)
            {
                var applicable = group.Key.Length == 0 ? [] : group.Key.Split(',').Select(i => modifiers[int.Parse(i)]).ToArray();
                if (CsgBrush.Combine(group.Concat(applicable).Select(b => (b.Brush, b.World))) is { } solid)
                    combined = combined == null ? solid : combined.Union(solid);
            }
            if (combined != null)
                foreach (var triangle in combined.Triangulate()) yield return new(triangle.A, triangle.B, triangle.C, material);
        }
    }
    private sealed class PickingCache
    {
        public Func<AssetNode, IEnumerable<SceneTriangle>>? Pick;
        public PickingCache(AssetNode root) => root.Changed += (_, _) => Pick = null;
    }
    private static readonly ConditionalWeakTable<AssetNode, PickingCache> picking = new();
    public Func<AssetNode,IEnumerable<SceneTriangle>> PreparePicking(AssetNode scene)
    {
        var cache = picking.GetValue(scene, root => new PickingCache(root));
        if (cache.Pick is { } existing) return existing;
        var brushes = scene.DescendantsAndSelf("entity")
            .Where(e => e.AncestorsAndSelf("entity").All(a => (bool?)a.Property("active") != false && (bool?)a.Property("activeInHierarchy") != false))
            .SelectMany(e => e.Children("component").Where(c => Supports(c) && (bool?)c.Property("enabled") != false)
                .Select(c => (Entity:e,Brush:(CsgBrush)ComponentDocument.Load(typeof(CsgBrush),c,allowMissingAssetReferences:true)))).ToArray();
        var additions = brushes.Where(b => b.Brush.Operation == CsgOperation.Add).ToLookup(b => b.Entity);
        var modifiers = brushes.Where(b => b.Brush.Operation != CsgOperation.Add)
            .Select(b => (b.Entity, b.Brush, World: CsgSceneSolid.BrushWorld(b.Entity))).ToArray();
        var triangles = new Dictionary<AssetNode, SceneTriangle[]>();
        return cache.Pick = Pick;

        IEnumerable<SceneTriangle> Pick(AssetNode entity)
        {
            if (!additions.Contains(entity)) return [];
            if (triangles.TryGetValue(entity, out var found)) return found;
            var result = new List<SceneTriangle>();
            var world = CsgSceneSolid.BrushWorld(entity);
            var cutters = modifiers
                .Where(b => b.Brush.Operation != CsgOperation.Subtract || !entity.Ancestors("entity").Contains(b.Entity))
                .Select(b => (b.Brush, b.World)).ToArray();
            foreach (var entry in additions[entity])
            {
                if (CsgBrush.Combine(new[] { (entry.Brush, world) }.Concat(cutters)) is { } solid)
                    result.AddRange(solid.Triangulate().Select(t => new SceneTriangle(t.A, t.B, t.C, t.Normal)));
            }
            return triangles[entity] = [.. result];
        }
    }
    public (float3 Min,float3 Max)? Bounds(AssetNode component)
    {
        if (!Supports(component)) return null;
        var b = (CsgBrush)ComponentDocument.Load(typeof(CsgBrush),component,allowMissingAssetReferences:true);
        if (b.Shape == CsgBrushShape.Mesh)
        {
            var (min,max) = b.EditableMesh().Bounds();
            return (b.Center+min,b.Center+max);
        }
        var half = b.Shape == CsgBrushShape.Sphere ? new float3(b.Size.X) : b.Shape == CsgBrushShape.Cylinder ? new float3(b.Size.X,b.Size.Y,b.Size.X) : b.Size;
        return (b.Center-half,b.Center+half);
    }
    public bool CreateObject(string kind, SceneDocument scene, AssetNode entity)
    {
        if (kind is not ("Sphere" or "Cylinder" or "Stairs" or "Capsule")) return false;
        entity.Add(BuiltinComponents.Create(new CsgBrush { Shape = kind == "Sphere" ? CsgBrushShape.Sphere : kind == "Stairs" ? CsgBrushShape.Stairs : CsgBrushShape.Cylinder, Size = kind == "Stairs" ? new(1,1,2) : new(.5f) }));
        if (kind == "Capsule")
        {
            // Rounded caps and the cylinder combine into one editable CSG solid.
            foreach (var y in new[] { -.5f,.5f })
            {
                var cap=scene.CreateEntity("Cap",entity);
                cap.Child("transform")!.SetProperty("position",SceneDocument.Text(new(0,y,0)));
                cap.Add(BuiltinComponents.Create(new CsgBrush { Shape=CsgBrushShape.Sphere,Size=new(.5f) }));
            }
        }
        return true;
    }
}
