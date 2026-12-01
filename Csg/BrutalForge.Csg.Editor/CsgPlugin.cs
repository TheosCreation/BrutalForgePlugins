using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Csg;

/// <summary>Editor entry point for the CSG modeling tool. Ships as an editor-only plugin.</summary>
public sealed class CsgPlugin : IEditorPlugin
{
    public string Name => "CSG Modeling";

    public void Initialize(EditorPluginContext context)
    {
        CsgRuntimePlugin.Register();
        // One browser per editor: its current material is what the CSG menus give new brushes.
        var materials = new BrutalForge.Editor.CsgMaterialBrowser();
        BrutalForge.Editor.CsgEditorTool? csgTool = null;
        context.RegisterSceneTool?.Invoke(tool => csgTool = new BrutalForge.Editor.CsgEditorTool(tool, materials));
        // CSG mode: the toolbar toggle, face grid, CSG Tools panel and drag-to-create (CsgModeTool.cs).
        BrutalForge.Editor.CsgModeTool? csgMode = null;
        context.RegisterSceneTool?.Invoke(tool => csgMode = new BrutalForge.Editor.CsgModeTool(tool, materials, () => csgTool));
        context.RegisterMenu("CSG / CSG Mode", () => { if (csgMode != null) csgMode.Enabled = !csgMode.Enabled; });
        context.RegisterMenu("CSG / Snap Edges", () => Report(csgTool?.StartEdgeSnap()));
        context.RegisterMenu("CSG / Union Selected", () => Report(csgTool?.UnionSelectedBrushes()));
        context.RegisterMenu("CSG / Material Browser", () => materials.Open = true);
        context.RegisterSceneTool?.Invoke(tool => new RoadTool(tool));
        context.RegisterSceneTool?.Invoke(tool => new PrefabArrayTool(tool));
        context.RegisterMenu("CSG / Prefab Array", () => context.Change(() =>
        {
            var entity = context.Scene().CreateEntity("Prefab Array");
            entity.Add(BuiltinComponents.Create(new PrefabArray()));
            context.Select(entity);
        }));
        context.RegisterMenu("CSG / Road", () => context.Change(() =>
        {
            var entity = context.Scene().CreateEntity("Road");
            entity.Add(BuiltinComponents.Create(new Road()));
            context.Select(entity);
        }));
        context.RegisterMenu("CSG / Box", () => context.Change(() => Add(context, CsgBrushShape.Box, materials.Current)));
        context.RegisterMenu("CSG / Sphere", () => context.Change(() => Add(context, CsgBrushShape.Sphere, materials.Current)));
        context.RegisterMenu("CSG / Cylinder", () => context.Change(() => Add(context, CsgBrushShape.Cylinder, materials.Current)));
        context.RegisterMenu("CSG / Stairs", () => context.Change(() => Add(context, CsgBrushShape.Stairs, materials.Current)));
        context.RegisterMenu("CSG / Pillar", () => context.Change(() => Add(context, CsgBrushShape.Pillar, materials.Current)));
        context.RegisterMenu("CSG / Roof", () => context.Change(() => Add(context, CsgBrushShape.Roof, materials.Current)));
        context.RegisterMenu("CSG / Trim", () => context.Change(() => Add(context, CsgBrushShape.Trim, materials.Current)));
        context.RegisterMenu("CSG / Floor Plan", () => context.Change(() => Add(context, CsgBrushShape.FloorPlan, materials.Current)));
        context.RegisterMenu("CSG / Editable Mesh", () => context.Change(() =>
        {
            var entity = context.Scene().CreateEntity("Mesh Brush");
            var brush = new CsgBrush { Shape = CsgBrushShape.Mesh };
            brush.Mesh = brush.EditableMesh().Encode();
            entity.Add(WithMaterial(BuiltinComponents.Create(brush), materials.Current));
            context.Select(entity);
        }));
        context.RegisterMenu("CSG / Apply", () => Apply(context));

        void Report(string? error)
        {
            if (error != null)
                context.WriteConsole?.Invoke(error);
        }
    }

    private static void Add(EditorPluginContext context, CsgBrushShape shape, string material)
    {
        var entity = context.Scene().CreateEntity(shape + " Brush");
        var size = shape switch
        {
            CsgBrushShape.Stairs => new Brutal.Numerics.float3(1, 1, 2),
            CsgBrushShape.Pillar => new Brutal.Numerics.float3(.5f, 1.5f, .5f),
            CsgBrushShape.Roof => new Brutal.Numerics.float3(3, 1, 2),
            CsgBrushShape.Trim => new Brutal.Numerics.float3(2, .15f, 2),
            CsgBrushShape.FloorPlan => new Brutal.Numerics.float3(3, 1.5f, 3),
            _ => new Brutal.Numerics.float3(1)
        };
        entity.Add(WithMaterial(BuiltinComponents.Create(new CsgBrush { Shape = shape, Size = size }), material));
        context.Select(entity);
    }

    /// <summary>New brushes get the material browser's current material, as in TrenchBroom.</summary>
    private static AssetNode WithMaterial(AssetNode brush, string material)
    {
        if (material.Length > 0)
            BrutalForge.Editor.CsgMaterials.SetBrushMaterial(brush, material);
        return brush;
    }

    private static void Apply(EditorPluginContext context)
    {
        var scene = context.Scene();
        var brushes = new List<(CsgBrush Brush, AssetNode Entity)>();
        foreach (var entity in scene.Entities)
        {
            if (entity.AncestorsAndSelf("entity").Any(ancestor => (bool?)ancestor.Property("active") == false))
                continue;
            foreach (var component in entity.Children("component"))
            {
                if ((string?)component.Property("type") != "Engine.CsgBrush")
                    continue;
                brushes.Add((CsgSceneSolid.LoadBrush(component, scene.Materials?.Catalog), entity));
            }
        }
        if (brushes.Count == 0)
            return;
        var solid = CsgBrush.Combine(brushes.Select(brush => (brush.Brush, CsgSceneSolid.BrushWorld(brush.Entity))));
        if (solid == null)
            return;
        var mesh = CsgMeshBake.Build(solid, brushes[0].Brush.TextureScale);
        var materialId = brushes[0].Brush.Material?.Id ?? "";
        var meshId = context.RegisterMeshAsset(mesh, "CSG");
        context.Change(() =>
        {
            var result = scene.CreateEntity("CSG Result");
            result.Add(MeshRenderer(meshId, materialId));
            if (brushes.Any(brush => brush.Brush.Collider))
                result.Add(new AssetNode("collider", new AssetProperty("type", "MeshCollider"), new AssetProperty("mesh", meshId), new AssetProperty("enabled", true)));
            foreach (var entity in brushes.Select(brush => brush.Entity).Distinct())
                entity.Remove();
            context.Select(result);
        });
    }

    private static AssetNode MeshRenderer(string meshId, string materialId)
    {
        var renderer = BuiltinComponents.Create(new RendererComponent { RendererType = RendererKind.Mesh });
        renderer.Children().FirstOrDefault(node => (string?)node.Property("name") == "m_Mesh")?.SetProperty("ref", meshId);
        var item = renderer.Children().FirstOrDefault(node => (string?)node.Property("name") == "m_Materials")?.Children().FirstOrDefault();
        item?.SetProperty("ref", string.IsNullOrEmpty(materialId) ? "" : materialId);
        return renderer;
    }
}
