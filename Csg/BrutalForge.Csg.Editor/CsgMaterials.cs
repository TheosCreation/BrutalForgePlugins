using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>
/// Material references on <see cref="CsgBrush"/> components, edited on the stored nodes so unresolved references and other
/// fields stay as they are: the brush material (face slot 0) and the Face Materials list (slots 1..n).
/// </summary>
internal static class CsgMaterials
{
    private const string MaterialType = "Engine.Material";

    private static AssetNode? Field(AssetNode component, string name) => component.Children().FirstOrDefault(f => (string?)f.Property("name") == name);
    private static string Ref(AssetNode? node) => (string?)node?.Property("ref") ?? "";

    /// <summary>The material ID of face slot <paramref name="slot"/>: the brush material, a Face Materials entry, or "" (none, hidden or missing).</summary>
    internal static string SlotMaterial(AssetNode component, int slot)
    {
        if (slot < 0)
            return "";
        if (slot == 0)
            return Ref(Field(component, "material"));
        var items = Field(component, "faceMaterials")?.Children("item").ToArray() ?? [];
        return slot <= items.Length ? Ref(items[slot - 1]) : Ref(Field(component, "material"));
    }

    /// <summary>Every material ID referenced by the scene's brushes.</summary>
    internal static HashSet<string> Used(SceneDocument scene)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in scene.Entities)
            foreach (var component in entity.Children("component").Where(CsgBrushGizmos.Supported))
            {
                if (Ref(Field(component, "material")) is { Length: > 0 } brush)
                    used.Add(brush);
                foreach (var item in Field(component, "faceMaterials")?.Children("item") ?? [])
                    if (Ref(item) is { Length: > 0 } face)
                        used.Add(face);
            }
        return used;
    }

    /// <summary>Sets the brush material reference (slot 0).</summary>
    internal static void SetBrushMaterial(AssetNode component, string materialId)
    {
        var field = Field(component, "material");
        if (field == null)
        {
            field = new AssetNode("property", new AssetProperty("assetType", MaterialType), new AssetProperty("name", "material"), new AssetProperty("type", "ObjectReference"));
            component.Add(field);
        }
        field.Value = "";
        field.SetProperty("ref", materialId);
    }

    /// <summary>
    /// Applies a material to the whole brush, as TrenchBroom applies a material to every face of a selected brush: the brush
    /// material becomes <paramref name="materialId"/> and painted faces go back to it. Hidden faces stay hidden.
    /// </summary>
    internal static void ApplyToBrush(AssetNode component, string materialId)
    {
        SetBrushMaterial(component, materialId);
        if (!CsgMeshEditor.IsMesh(component))
            return;
        var mesh = CsgMeshEditor.Load(component).EditableMesh();
        if (!mesh.HasFaceMaterials)
            return;
        for (var face = 0; face < mesh.Faces.Count; face++)
            if (mesh.FaceMaterial(face) > 0)
                mesh.SetFaceMaterial(face, 0);
        CsgMeshEditor.Write(component, mesh);
        foreach (var item in Field(component, "faceMaterials")?.Children("item").ToArray() ?? [])
            item.Remove();
    }

    /// <summary>
    /// The face slot that draws <paramref name="materialId"/> on this brush: 0 for its own material, an existing Face Materials
    /// entry, or a new entry added for it.
    /// </summary>
    internal static int SlotFor(AssetNode component, string materialId)
    {
        if (string.Equals(Ref(Field(component, "material")), materialId, StringComparison.OrdinalIgnoreCase))
            return 0;
        var list = Field(component, "faceMaterials");
        if (list == null)
        {
            list = new AssetNode("property", new AssetProperty("assetType", MaterialType), new AssetProperty("elementType", typeof(BrutalForge.Runtime.Assets.Material).FullName!),
                new AssetProperty("name", "faceMaterials"), new AssetProperty("type", "array"));
            component.Add(list);
        }
        var items = list.Children("item").ToArray();
        for (var i = 0; i < items.Length; i++)
            if (string.Equals(Ref(items[i]), materialId, StringComparison.OrdinalIgnoreCase))
                return i + 1;
        // An empty array may hold its old text form ("" or a separated list); setting Value would also drop existing items.
        if (items.Length == 0)
            list.Value = "";
        list.Add(new AssetNode("item", new AssetProperty("type", "ObjectReference"), new AssetProperty("ref", materialId)));
        return items.Length + 1;
    }

    /// <summary>
    /// Gives one face the material, converting a primitive brush into an editable mesh (same shape and placement) so a single
    /// face can differ. <paramref name="face"/> indexes the faces of <see cref="CsgBrush.EditableMesh"/>.
    /// </summary>
    internal static void PaintFace(AssetNode component, int face, string materialId)
    {
        var mesh = CsgMeshEditor.Load(component).EditableMesh();
        if (face < 0 || face >= mesh.Faces.Count)
            return;
        mesh.SetFaceMaterial(face, SlotFor(component, materialId));
        CsgMeshEditor.Write(component, mesh);
    }

    /// <summary>Gives the listed faces of a mesh brush the material (face mode selection).</summary>
    internal static void PaintFaces(AssetNode component, IEnumerable<int> faces, string materialId)
    {
        var mesh = CsgMeshEditor.Load(component).EditableMesh();
        var slot = SlotFor(component, materialId);
        foreach (var face in faces)
            mesh.SetFaceMaterial(face, slot);
        CsgMeshEditor.Write(component, mesh);
    }
}
