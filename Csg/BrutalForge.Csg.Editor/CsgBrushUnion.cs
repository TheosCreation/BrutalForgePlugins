using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

internal static class CsgBrushUnion
{
    private sealed record Input(AssetNode Entity, AssetNode Component, CsgBrush Brush);

    internal static string? Combine(SceneDocument scene, IReadOnlyList<AssetNode> selection, Action<Action, bool> change, Action<AssetNode?> select)
    {
        if (selection.Count < 2)
            return "Select at least two additive CSG objects.";
        if (selection.Any(entity => entity.AncestorsAndSelf("entity").Any(node => node.Property("prefabPath") != null)))
            return "Open linked prefab sources to edit their brushes before combining.";

        var inputs = selection.SelectMany(entity => entity.Children("component")
            .Where(CsgBrushGizmos.Supported).Where(IsEnabled)
            .Select(component => new Input(entity, component, CsgMeshEditor.Load(component)))).ToArray();
        if (inputs.Select(input => input.Entity).Distinct().Count() != selection.Count
            || selection.Any(entity => !entity.AncestorsAndSelf().Contains(scene.Root) || !IsActive(entity))
            || inputs.Any(input => input.Brush.Operation != CsgOperation.Add))
            return "Each selected object must have an active additive brush.";

        var first = inputs[0];
        if (inputs.Any(input => input.Brush.Collider != first.Brush.Collider || input.Brush.GeometryLayer != first.Brush.GeometryLayer
                || input.Brush.SlopeCollider))
            return "Brushes must share collision settings and have no slope colliders.";
        if (inputs.Any(input => input.Brush.TextureScale != first.Brush.TextureScale || input.Brush.TextureSpace != CsgTextureSpace.World))
            return "Brushes must share a texture scale and use world texture space.";

        // An ancestor subtractor ignores its own children. A single result must keep the same cutter visibility.
        var subtractors = scene.Entities.Where(IsActive).Where(entity => entity.Children("component")
            .Any(component => IsEnabled(component) && CsgBrushGizmos.Supported(component) && CsgMeshEditor.Load(component).Operation == CsgOperation.Subtract))
            .ToHashSet();
        var inherited = first.Entity.Ancestors("entity").Where(subtractors.Contains).ToHashSet();
        if (selection.Any(entity => !inherited.SetEquals(entity.Ancestors("entity").Where(subtractors.Contains))))
            return "Selected brushes are affected by different subtractive parents.";

        var anchor = float4x4.CreateTranslation(first.Brush.Center) * CsgSceneSolid.BrushWorld(first.Entity);
        if (!float4x4.Invert(anchor, out var inverse))
            return "The first brush has a singular transform.";

        // Pass editable topology for every source so native booleans preserve its surface owner and material slot.
        var operands = new List<(CsgBrush Brush, float4x4 World)>();
        foreach (var input in inputs)
        {
            var mesh = input.Brush.EditableMesh();
            if (!CsgMeshConversion.IsSolid(mesh))
                return "Each source brush must be a closed solid.";
            var brush = new CsgBrush { Shape = CsgBrushShape.Mesh, Mesh = mesh.Encode(), Center = input.Brush.Center };
            operands.Add((brush, CsgSceneSolid.BrushWorld(input.Entity) * inverse));
        }
        var solid = CsgBrush.Combine(operands, Enumerable.Range(1, operands.Count).ToArray());
        if (solid is null)
            return "Could not calculate the brush union.";

        var triangles = new List<CsgSourceTriangle>();
        foreach (var polygon in solid.Polygons)
        {
            if (!CsgPolygon.TryReadSurface(polygon.Surface, out var owner, out var slot) || owner > inputs.Length)
                return "The union lost its source material information.";
            var material = slot < 0 ? CsgBrush.HiddenMaterial : CsgMaterials.SlotMaterial(inputs[owner - 1].Component, slot);
            var points = polygon.Vertices;
            for (var vertex = 1; vertex + 1 < points.Length; vertex++)
                triangles.Add(new(points[0], points[vertex], points[vertex + 1], material));
        }
        if (CsgMeshConversion.Convert(triangles, weld: CsgSolid.Epsilon) is not { Method: "closed" } result)
            return "The union did not produce closed geometry.";

        var merged = new AssetNode(first.Component);
        var baseMaterial = result.Materials.Contains("") ? "" : CsgMaterials.SlotMaterial(first.Component, 0);
        CsgMaterials.SetBrushMaterial(merged, baseMaterial);
        var slots = result.Materials.Select(id => id == CsgBrush.HiddenMaterial ? CsgEditableMesh.HiddenSlot : CsgMaterials.SlotFor(merged, id)).ToArray();
        for (var face = 0; face < result.Mesh.Faces.Count; face++)
            result.Mesh.SetFaceMaterial(face, slots[result.Mesh.FaceMaterial(face)]);
        CsgMeshEditor.Write(merged, result.Mesh);

        change(() =>
        {
            first.Component.ReplaceWith(merged);
            foreach (var input in inputs.Skip(1))
                input.Component.Remove();
            foreach (var entity in selection.Where(entity => entity != first.Entity))
            {
                // Leave children, attached gameplay objects and prefab links in place.
                if (entity.Parent?.Name != "prefab" && entity.Children().All(child => child.Name == "transform"))
                    entity.Remove();
            }
            select(first.Entity);
        }, false);
        return null;
    }

    private static bool IsEnabled(AssetNode component) => (bool?)component.Property("enabled") != false;
    private static bool IsActive(AssetNode entity) => entity.AncestorsAndSelf("entity").All(node => (bool?)node.Property("active") != false);
}
