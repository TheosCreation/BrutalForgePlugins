using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

/// <summary>
/// TrenchBroom's texture browser as a material browser, in the standalone and in-game editors (see
/// Plugins/Csg/README.md, "TrenchBroom parity"). Clicking a material makes it current and applies it to the selected faces of a
/// mesh brush (face mode) or to every face of the selected brushes. Paint mode (P) paints the face under the cursor with the
/// current material; Alt+click picks a face's material. New creates a material from a name and a texture.
/// </summary>
public sealed class CsgMaterialBrowser
{
    private const string MaterialType = "Engine.Material";
    private EditorSceneToolContext? context;
    private readonly ImInputString search = new(256), newName = new(256);
    private IReadOnlyList<EditorAssetEntry> materials = [];
    private HashSet<string> used = new(StringComparer.OrdinalIgnoreCase);
    private long listed;
    private bool usedOnly, creating;
    private float tileSize = 72;
    private string newTexture = "";
    private int captureFrame = -1;
    private CsgFaceHit? hover;
    private float2 hoverMouse = new(float.NaN);

    /// <summary>Whether the browser window is shown.</summary>
    public bool Open { get; set; }
    /// <summary>Paint mode: clicks in the Scene view paint brush faces instead of selecting.</summary>
    public bool Paint { get; set; }
    /// <summary>The current material: what clicks paint and what new brushes get. Empty when none is chosen.</summary>
    public string Current { get; set; } = "";
    /// <summary>The last result shown under the toolbar.</summary>
    public string Status { get; private set; } = "";
    /// <summary>The faces selected on a mesh brush in face mode, or null; supplied by the CSG tool.</summary>
    internal Func<(AssetNode Component, IReadOnlyCollection<int> Faces)?> SelectedFaces { get; set; } = () => null;
    /// <summary>True on frames where paint mode owns left clicks in the Scene view.</summary>
    public bool CapturesMouse => captureFrame == ImGui.GetFrameCount();

    /// <summary>The editor whose scene, selection and assets the browser works on (the last one to draw it).</summary>
    public void Attach(EditorSceneToolContext editor) => context = editor;

    /// <summary>
    /// Makes <paramref name="materialId"/> current and applies it like TrenchBroom: to the selected faces of a mesh brush in face
    /// mode, otherwise to every face of each selected brush (and the brushes under selected objects). One undo step.
    /// </summary>
    public void Apply(string materialId)
    {
        Current = materialId;
        if (context == null)
            return;
        var faces = SelectedFaces();
        var brushes = context.Selection().SelectMany(node => node.DescendantsAndSelf("entity")).Distinct()
            .SelectMany(entity => entity.Children("component").Where(CsgBrushGizmos.Supported)).ToArray();
        if (faces is { } selection && selection.Faces.Count > 0)
        {
            context.Change(() => CsgMaterials.PaintFaces(selection.Component, selection.Faces, materialId), false);
            Status = $"Painted {selection.Faces.Count} face(s).";
        }
        else if (brushes.Length > 0)
        {
            context.Change(() => { foreach (var brush in brushes) CsgMaterials.ApplyToBrush(brush, materialId); }, false);
            Status = $"Applied to {brushes.Length} brush(es).";
        }
        else
        {
            Status = "Current material set. Select brushes or turn on Paint to apply it.";
            return;
        }
        context.RefreshViewport();
        listed = 0;
    }

    /// <summary>Paints the face under a Scene view ray with the current material (Alt picks its material instead).</summary>
    internal bool PaintAt(float3 origin, float3 direction, bool pick)
    {
        if (context == null || CsgFacePicking.Pick(context.Scene(), origin, direction) is not { } hit)
            return false;
        if (pick)
        {
            var mesh = CsgMeshEditor.Load(hit.Component).EditableMesh();
            var material = CsgMaterials.SlotMaterial(hit.Component, mesh.FaceMaterial(hit.Face));
            if (material.Length > 0)
                Current = material;
            Status = material.Length > 0 ? "Picked " + Name(material) + "." : "That face has no material.";
            return material.Length > 0;
        }
        if (Current.Length == 0)
        {
            Status = "Choose a material to paint with.";
            return false;
        }
        context.Change(() => CsgMaterials.PaintFace(hit.Component, hit.Face, Current), false);
        context.RefreshViewport();
        listed = 0;
        Status = "Painted a face of " + ((string?)hit.Entity.Property("name") ?? "a brush") + ".";
        return true;
    }

    /// <summary>Scene view frame: P toggles paint, Escape leaves it; while painting the hovered face is outlined and clicks paint.</summary>
    public void DrawScene(EditorSceneToolContext editor, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        context = editor;
        var io = ImGui.GetIO();
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, origin + size) && !io.MouseDown[1];
        if (hovered && !io.WantTextInput && !io.KeyCtrl && !io.KeyAlt && ImGui.IsKeyPressed(ImGuiKey.P, false))
        {
            Paint = !Paint;
            Open |= Paint;
        }
        if (Paint && hovered && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
            Paint = false;
        if (!Paint || !hovered)
        {
            hover = null;
            hoverMouse = new(float.NaN);
            return;
        }
        captureFrame = ImGui.GetFrameCount();
        var (rayOrigin, direction) = CsgFacePicking.Ray(view, projection, origin, size, io.MousePos);
        if (io.MousePos != hoverMouse)
        {
            hover = CsgFacePicking.Pick(editor.Scene(), rayOrigin, direction);
            hoverMouse = io.MousePos;
        }
        if (hover is { } face)
        {
            var draw = ImGui.GetWindowDrawList();
            var viewProjection = view * projection;
            var points = face.Outline.Select(p => Screen(p, viewProjection, origin, size)).ToArray();
            if (points.All(p => p != null))
                for (var i = 0; i < points.Length; i++)
                    draw.AddLine(points[i]!.Value, points[(i + 1) % points.Length]!.Value, io.KeyAlt ? new ImColor8(120, 200, 255) : new ImColor8(255, 210, 60), 3f);
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            PaintAt(rayOrigin, direction, io.KeyAlt);
            hoverMouse = new(float.NaN);
        }
    }

    private static float2? Screen(float3 point, float4x4 viewProjection, float2 origin, float2 size)
    {
        var clip = float4.Transform(new float4(point, 1), viewProjection);
        if (clip.W <= 1e-5f)
            return null;
        return origin + new float2((clip.X / clip.W + 1) * .5f * size.X, (1 - clip.Y / clip.W) * .5f * size.Y);
    }

    private string Name(string id) => materials.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;

    /// <summary>The browser window: search, Used filter, Paint, New, tile size, then the material tiles.</summary>
    public void DrawWindow(EditorSceneToolContext editor)
    {
        if (!Open)
            return;
        context = editor;
        if (Environment.TickCount64 - listed > 1000)
        {
            materials = editor.Assets(MaterialType).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            used = CsgMaterials.Used(editor.Scene());
            listed = Environment.TickCount64;
        }
        ImGui.SetNextWindowSize(new float2(400, 560), ImGuiCond.FirstUseEver);
        var open = Open;
        if (!ImGui.Begin("Material Browser###csg-material-browser"u8, ref open))
        {
            ImGui.End();
            Open = open;
            return;
        }
        Open = open;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##csg-material-search"u8, "Search materials (all words match)"u8, search);
        ImGui.Checkbox("Used"u8, ref usedOnly);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Only materials on brushes in this scene."u8);
        ImGui.SameLine();
        var paint = Paint;
        if (ImGui.Checkbox("Paint (P)"u8, ref paint)) Paint = paint;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click brush faces in the Scene view to paint them with the current material. Alt+click picks a face's material. Esc stops."u8);
        ImGui.SameLine();
        if (ImGui.Button("New..."u8)) { creating = true; newName.SetValue("New Material".AsSpan()); newTexture = ""; }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderFloat("##csg-material-size"u8, ref tileSize, 40, 160, "%.0f px"u8);
        ImGui.TextDisabled(U8.Get("Current: " + (Current.Length == 0 ? "none" : Name(Current))));
        if (Status.Length > 0) ImGui.TextWrapped(U8.Get(Status));
        if (creating) NewMaterial(editor);
        ImGui.Separator();
        if (ImGui.BeginChild("##csg-material-tiles"u8, new float2(0, 0)))
            Tiles(editor);
        ImGui.EndChild();
        ImGui.End();
    }

    private void Tiles(EditorSceneToolContext editor)
    {
        var words = search.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = materials.Where(m => (!usedOnly || used.Contains(m.Id)) && words.All(w => m.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (shown.Length == 0)
        {
            ImGui.TextDisabled(materials.Count == 0 ? "No materials yet (the content index may still be loading). Use New... to make one."u8 : "No material matches."u8);
            return;
        }
        var labelHeight = ImGui.GetTextLineHeight() + 4;
        var spacing = 6f;
        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing) / (tileSize + spacing)));
        var draw = ImGui.GetWindowDrawList();
        for (var i = 0; i < shown.Length; i++)
        {
            var material = shown[i];
            if (i % columns != 0) ImGui.SameLine(0, spacing);
            ImGui.PushID(U8.Get(material.Id));
            var start = ImGui.GetCursorScreenPos();
            var clicked = ImGui.InvisibleButton("##tile"u8, new float2(tileSize, tileSize + labelHeight));
            var hoveredTile = ImGui.IsItemHovered();
            if (ImGui.IsItemVisible())
            {
                var image = new float2(tileSize);
                draw.AddRectFilled(start, start + image, new ImColor8(38, 42, 49));
                if (!editor.DrawAssetThumbnail(material.Id, start, image))
                    draw.AddText(start + new float2(6, tileSize * .5f - 7), new ImColor8(150, 156, 166), "..."u8);
                // TrenchBroom's marks: red for the current material, yellow for materials in use.
                var current = string.Equals(material.Id, Current, StringComparison.OrdinalIgnoreCase);
                if (current) draw.AddRect(start - new float2(2), start + image + new float2(2), new ImColor8(235, 60, 50), 0, ImDrawFlags.None, 3);
                else if (used.Contains(material.Id)) draw.AddRect(start - new float2(1), start + image + new float2(1), new ImColor8(235, 200, 40), 0, ImDrawFlags.None, 2);
                else if (hoveredTile) draw.AddRect(start, start + image, new ImColor8(160, 170, 185), 0, ImDrawFlags.None, 1);
                draw.PushClipRect(start + new float2(0, tileSize), start + new float2(tileSize, tileSize + labelHeight), true);
                draw.AddText(start + new float2(2, tileSize + 2), new ImColor8(220, 224, 230), U8.Get(material.Name));
                draw.PopClipRect();
            }
            if (hoveredTile) ImGui.SetTooltip(U8.Get(material.Name + "\nClick: make current and apply to the selection. Right-click: edit."));
            if (clicked) Apply(material.Id);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) editor.InspectAsset(material.Id);
            ImGui.PopID();
        }
    }

    private void NewMaterial(EditorSceneToolContext editor)
    {
        ImGui.Separator();
        ImGui.Text("New material"u8);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##csg-new-material"u8, "Name"u8, newName);
        ImGui.TextDisabled("Texture (optional)"u8);
        editor.AssetReference(newTexture, "Engine.Texture2D", id => newTexture = id);
        if (ImGui.Button("Create"u8))
        {
            try
            {
                var id = editor.CreateMaterial(newName.ToString(), newTexture.Length == 0 ? null : newTexture);
                Current = id;
                creating = false;
                listed = 0;
                Status = "Created " + newName + ". Click a brush or paint faces to use it; its shader and settings are in the inspector.";
                editor.InspectAsset(id);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                Status = "Could not create the material: " + error.Message;
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8)) creating = false;
    }
}
