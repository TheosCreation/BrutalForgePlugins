using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

/// <summary>
/// CSG mode, after TrenchBroom and ProBuilder Tools: a Scene view toolbar toggle that draws the snap grid on brush faces and
/// opens the CSG Tools panel. The panel keeps every CSG option in one place: drag-to-create for each brush shape (draw the base
/// on a face or the ground, move the mouse for the height, click), the selected brush's shape settings and element modes,
/// mesh operations including Bevel, and object tools (centre pivot, snap to grid).
/// </summary>
public sealed class CsgModeTool(EditorSceneToolContext context, CsgMaterialBrowser materials, Func<CsgEditorTool?> brushTool) : IEditorSceneTool
{
    /// <summary>The shapes the Create section offers, in panel order.</summary>
    public static readonly (CsgBrushShape Shape, string Label)[] Shapes =
    [
        (CsgBrushShape.Box, "Box"), (CsgBrushShape.Wedge, "Wedge"), (CsgBrushShape.Cylinder, "Cylinder"),
        (CsgBrushShape.Cone, "Cone"), (CsgBrushShape.Sphere, "Sphere"), (CsgBrushShape.Pipe, "Pipe"),
        (CsgBrushShape.Stairs, "Stairs"), (CsgBrushShape.Arch, "Arch"), (CsgBrushShape.Pillar, "Pillar"),
        (CsgBrushShape.Roof, "Roof"), (CsgBrushShape.Trim, "Trim"), (CsgBrushShape.FloorPlan, "Floor Plan")
    ];

    /// <summary>CSG mode is on: the face grid and the CSG Tools panel show.</summary>
    public bool Enabled { get; set; }
    /// <summary>The shape the next drag in the Scene view creates, or null.</summary>
    public CsgBrushShape? Creating { get; set; }
    /// <summary>How brushes made with the Create tool combine with the brushes before them.</summary>
    public CsgOperation NewOperation { get; set; } = CsgOperation.Add;
    public float BevelAmount = .1f;
    public int BevelSegments = 1;
    /// <summary>The last tool message shown in the panel.</summary>
    public string Status { get; private set; } = "";

    private enum Phase { None, Base, Height }
    private Phase phase;
    private int axis = 1;
    private float plane;
    private float grow = 1;
    private float3 start, corner;
    private float height;
    private int captureFrame = -1;
    private bool editingSettings;

    /// <summary>Selection changes cancel a drag in progress; the armed shape stays (Shift-click keeps creating).</summary>
    public void Reset() => phase = Phase.None;
    private void Disarm()
    {
        phase = Phase.None;
        Creating = null;
    }
    public bool Supports(AssetNode component) => CsgBrushGizmos.Supported(component);
    public bool CapturesMouse() => captureFrame == ImGui.GetFrameCount();
    public bool ShowsFaceGrid() => Enabled;
    /// <summary>CSG mode stays on or off across editor sessions.</summary>
    public string? ToolbarState() => Enabled ? "on" : "off";
    public void RestoreToolbarState(string state) => Enabled = state == "on";
    public bool DrawGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size) => false;
    public void DrawOutline(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size) { }

    public void Inspector(AssetNode component)
    {
        if (Enabled) return;
        if (ImGui.Button("Open CSG Tools"u8)) Enabled = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("CSG mode: the grid on brush faces, drag-to-create, shape settings, bevel and the other CSG tools in one panel."u8);
    }

    /// <summary>Settings that only some shapes use are hidden from the inspector for the others.</summary>
    private static readonly Dictionary<string, CsgBrushShape[]> shapeFields = new(StringComparer.Ordinal)
    {
        ["stepCount"] = [CsgBrushShape.Stairs, CsgBrushShape.CurvedStairs],
        ["sides"] = [CsgBrushShape.Cone, CsgBrushShape.Arch, CsgBrushShape.Pipe, CsgBrushShape.Pillar],
        ["thickness"] = [CsgBrushShape.Arch, CsgBrushShape.Pipe, CsgBrushShape.CurvedStairs, CsgBrushShape.Trim, CsgBrushShape.FloorPlan],
        ["angle"] = [CsgBrushShape.Arch, CsgBrushShape.CurvedStairs],
        ["innerRadius"] = [CsgBrushShape.CurvedStairs], ["clockwise"] = [CsgBrushShape.CurvedStairs], ["filled"] = [CsgBrushShape.CurvedStairs],
        ["roofStyle"] = [CsgBrushShape.Roof],
        ["baseHeight"] = [CsgBrushShape.Pillar], ["capitalHeight"] = [CsgBrushShape.Pillar], ["shaftScale"] = [CsgBrushShape.Pillar]
    };
    public bool HidesField(AssetNode component, string name) => name is "generatorPath" or "generatorProfile" or "roofWing"
        || name == "closedPath" && ShapeOf(component) != CsgBrushShape.Trim
        || name == "stairBend" && ShapeOf(component) != CsgBrushShape.Stairs
        || shapeFields.TryGetValue(name, out var shapes) && !shapes.Contains(ShapeOf(component));
    private static CsgBrushShape ShapeOf(AssetNode component)
        => Enum.TryParse<CsgBrushShape>(component.Children().FirstOrDefault(f => (string?)f.Property("name") == "shape")?.Value, out var shape)
           && Enum.IsDefined(shape) ? shape : CsgBrushShape.Box;

    // ------------------------------------------------------------------ toolbar and panel

    public void DrawToolbar()
    {
        ImGui.SameLine();
        if (Enabled) ImGui.PushStyleColor(ImGuiCol.Button, new float4(.2f, .45f, .85f, 1));
        if (ImGui.Button("CSG"u8))
        {
            Enabled = !Enabled;
            if (!Enabled) Disarm();
        }
        if (Enabled) ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("CSG mode: draws the grid on brush faces and opens the CSG Tools panel (create brushes by dragging, shape settings, bevel and more)."u8);
    }

    public void DrawWindows()
    {
        if (!Enabled) return;
        ImGui.SetNextWindowSize(new float2(340, 600), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin("CSG Tools###csg-tools"u8, ref open))
            Panel();
        ImGui.End();
        if (!open)
        {
            Enabled = false;
            Disarm();
        }
    }

    private void Panel()
    {
        ImGui.SeparatorText("Create"u8);
        foreach (var operation in Enum.GetValues<CsgOperation>())
        {
            if (operation != CsgOperation.Add) ImGui.SameLine();
            if (ImGui.RadioButton(U8.Get(operation.ToString()), NewOperation == operation)) NewOperation = operation;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How new brushes combine: Add builds, Subtract cuts holes (doorways, windows), Intersect keeps the overlap."u8);
        var width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X * 2) / 3;
        for (var i = 0; i < Shapes.Length; i++)
        {
            var (shape, label) = Shapes[i];
            if (i % 3 != 0) ImGui.SameLine();
            var armed = Creating == shape;
            if (armed) ImGui.PushStyleColor(ImGuiCol.Button, new float4(.2f, .45f, .85f, 1));
            if (ImGui.Button(U8.Get(label), new float2(width, 0)))
            {
                Creating = armed ? null : shape;
                phase = Phase.None;
            }
            if (armed) ImGui.PopStyleColor();
        }
        if (Creating != null)
            ImGui.TextWrapped("Drag on a face or the ground to draw the base, move the mouse to set the height, then click. Shift keeps the tool for another; Esc cancels."u8);
        if (ImGui.Button("Prefab Array"u8))
        {
            Disarm();
            context.Change(() =>
            {
                var entity = context.Scene().CreateEntity("Prefab Array", context.NewObjectParent());
                entity.Add(BuiltinComponents.Create(new BrutalForge.Csg.PrefabArray()));
                context.Select(entity);
            }, false);
        }

        var selection = context.Selection().Where(CsgSceneSolid.HasCsgBrush).ToList();
        ImGui.SeparatorText("Selection"u8);
        if (selection.Count == 0)
            ImGui.TextDisabled("Select a brush, or create one above."u8);
        else if (selection.Count == 1 && ActiveBrush(selection[0]) is { } component)
            SelectedBrush(selection[0], component);
        else
        {
            ImGui.Text(U8.Get($"{selection.Count} brush objects selected"));
            ObjectTools(selection);
        }

        ImGui.SeparatorText("Material"u8);
        var current = materials.Current.Length == 0 ? "none" : context.Assets("Engine.Material").FirstOrDefault(a => a.Id == materials.Current)?.Name ?? materials.Current;
        ImGui.TextWrapped(U8.Get($"Current: {current}"));
        if (ImGui.Button("Material Browser"u8)) materials.Open = true;
        ImGui.SameLine();
        var paint = materials.Paint;
        if (ImGui.Checkbox("Paint faces (P)"u8, ref paint))
        {
            materials.Paint = paint;
            materials.Open |= paint;
        }
        if (Status.Length > 0)
        {
            ImGui.Separator();
            ImGui.TextWrapped(U8.Get(Status));
        }
    }

    private void SelectedBrush(AssetNode entity, AssetNode component)
    {
        var brush = CsgMeshEditor.Load(component);
        ImGui.Text(U8.Get($"{(string?)entity.Property("name") ?? "Brush"}: {Label(brush.Shape)}"));
        foreach (var operation in Enum.GetValues<CsgOperation>())
        {
            if (operation != CsgOperation.Add) ImGui.SameLine();
            if (ImGui.RadioButton(U8.Get(operation + "##brush-operation"), brush.Operation == operation))
                Edit(component, "operation", operation.ToString(), false);
        }
        var editor = brushTool()?.MeshEditor;
        if (editor != null)
        {
            foreach (var (label, mode) in new[] { ("Object", CsgSelectMode.Object), ("Vertex", CsgSelectMode.Vertex), ("Edge", CsgSelectMode.Edge), ("Face", CsgSelectMode.Face) })
            {
                if (mode != CsgSelectMode.Object) ImGui.SameLine();
                if (ImGui.RadioButton(U8.Get(label + "##csg-mode"), editor.Mode == mode)) editor.SetMode(mode, component);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Tab toggles element editing; 1/2/3 pick vertex, edge and face. Picking an element mode turns a shape into an editable mesh."u8);
        }
        if (brush.Shape != CsgBrushShape.Mesh)
        {
            ShapeSettings(component, brush);
            brushTool()?.GeneratorInspector(component);
        }
        else
        {
            var mesh = brush.EditableMesh();
            ImGui.TextDisabled(U8.Get($"Editable mesh: {mesh.Vertices.Count} vertices, {mesh.Faces.Count} faces"));
        }
        MeshTools(component, brush, editor);
        ObjectTools([entity]);
    }

    /// <summary>The selected shape's own settings, edited live (one undo step per drag).</summary>
    private void ShapeSettings(AssetNode component, CsgBrush brush)
    {
        var dimensions = brush.Size * 2;
        ImGui.SetNextItemWidth(-60);
        if (ImGui.DragFloat3("Size"u8, ref dimensions, .05f, .001f, 100000))
            Edit(component, "size", SceneDocument.Text(float3.Max(dimensions, new(.001f)) * .5f), true);
        Finish();
        var shape = brush.Shape;
        if (shape is CsgBrushShape.Stairs or CsgBrushShape.CurvedStairs)
            Int("Steps", "stepCount", brush.StepCount, 1, 128);
        if (shape is CsgBrushShape.Cone or CsgBrushShape.Arch or CsgBrushShape.Pipe or CsgBrushShape.Pillar)
            Int("Sides", "sides", brush.Sides, 3, 64);
        if (shape is CsgBrushShape.Arch or CsgBrushShape.Pipe or CsgBrushShape.Trim or CsgBrushShape.FloorPlan
            || shape == CsgBrushShape.CurvedStairs && !brush.Filled)
            Float("Thickness", "thickness", brush.Thickness, .005f, .001f, 1000);
        if (shape == CsgBrushShape.Trim && CsgGeneratorGeometry.Path(brush).Length >= 3)
            Bool("Closed path", "closedPath", brush.ClosedPath);
        if (shape == CsgBrushShape.Stairs)
        {
            Bool("Smooth collider", "slopeCollider", brush.SlopeCollider);
            Float("Bend", "stairBend", brush.StairBend, .005f,
                CsgGeneratorGeometry.StairBend(brush.Size, -1), CsgGeneratorGeometry.StairBend(brush.Size, 1));
        }
        if (shape is CsgBrushShape.Arch or CsgBrushShape.CurvedStairs)
            Float("Angle", "angle", brush.Angle, 1, 10, shape == CsgBrushShape.Arch ? 180 : brush.Filled ? 350 : 1440);
        if (shape == CsgBrushShape.CurvedStairs)
        {
            Float("Inner radius", "innerRadius", brush.InnerRadius, .01f, .01f, 1000);
            Bool("Clockwise", "clockwise", brush.Clockwise);
            ImGui.SameLine();
            Bool("Filled", "filled", brush.Filled);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Filled stairs reach the floor (up to 350 degrees). Off makes floating steps Thickness deep that can wind past a full turn."u8);
        }
        if (shape == CsgBrushShape.Roof)
        {
            ImGui.SetNextItemWidth(-60);
            if (ImGui.BeginCombo("Style"u8, U8.Get(brush.RoofStyle.ToString())))
            {
                foreach (var style in Enum.GetValues<CsgRoofStyle>())
                    if (ImGui.Selectable(U8.Get(style.ToString()), style == brush.RoofStyle))
                        Edit(component, "roofStyle", style.ToString(), false);
                ImGui.EndCombo();
            }
        }
        if (shape == CsgBrushShape.Pillar && brush.GeneratorProfile.Length == 0)
        {
            Float("Base height", "baseHeight", brush.BaseHeight, .01f, 0, 1000);
            Float("Capital height", "capitalHeight", brush.CapitalHeight, .01f, 0, 1000);
            Float("Shaft width", "shaftScale", brush.ShaftScale, .01f, .1f, 1);
        }

        void Int(string label, string field, int value, int min, int max)
        {
            ImGui.SetNextItemWidth(-110);
            if (ImGui.SliderInt(U8.Get(label), ref value, min, max))
                Edit(component, field, value.ToString(CultureInfo.InvariantCulture), true);
            Finish();
        }
        void Float(string label, string field, float value, float speed, float min, float max)
        {
            ImGui.SetNextItemWidth(-110);
            if (ImGui.DragFloat(U8.Get(label), ref value, speed, min, max, "%.3f"u8))
                Edit(component, field, Math.Clamp(value, min, max).ToString("R", CultureInfo.InvariantCulture), true);
            Finish();
        }
        void Bool(string label, string field, bool value)
        {
            if (ImGui.Checkbox(U8.Get(label), ref value))
                Edit(component, field, value ? "true" : "false", false);
        }
        void Finish()
        {
            if (ImGui.IsItemDeactivatedAfterEdit() && editingSettings)
            {
                editingSettings = false;
                context.EndGesture();
            }
        }
    }

    /// <summary>Element operations for the current mode, and Bevel (edges, a face selection's outline, or every edge).</summary>
    private void MeshTools(AssetNode component, CsgBrush brush, CsgMeshEditor? editor)
    {
        ImGui.SeparatorText("Modelling"u8);
        var mode = editor?.Mode ?? CsgSelectMode.Object;
        if (editor != null && mode != CsgSelectMode.Object)
        {
            if (ImGui.Button("Select All (A)"u8)) editor.SelectAll(brush.EditableMesh());
            ImGui.SameLine();
            if (ImGui.Button("Clear (Alt+A)"u8)) editor.ClearSelection();
        }
        if (editor != null && mode == CsgSelectMode.Face)
        {
            var any = editor.SelectedFaces.Count > 0;
            ImGui.BeginDisabled(!any);
            ImGui.SetNextItemWidth(90);
            ImGui.DragFloat("##csg-mode-extrude"u8, ref editor.ExtrudeDistance, .01f, -1000, 1000, "%.2f"u8);
            ImGui.SameLine();
            if (ImGui.Button("Extrude (Ctrl+E)"u8)) editor.ExtrudeFaces(component);
            ImGui.SetNextItemWidth(90);
            ImGui.SliderFloat("##csg-mode-inset"u8, ref editor.InsetAmount, .01f, .99f, "%.2f"u8);
            ImGui.SameLine();
            if (ImGui.Button("Inset (Ctrl+I)"u8)) editor.InsetFaces(component);
            if (ImGui.Button("Subdivide"u8)) editor.SubdivideFaces(component);
            ImGui.EndDisabled();
        }
        if (editor != null && mode == CsgSelectMode.Edge)
        {
            ImGui.BeginDisabled(editor.SelectedEdges.Count == 0);
            if (ImGui.Button("Subdivide"u8)) editor.SubdivideEdges(component);
            ImGui.SameLine();
            if (ImGui.Button("Connect (Ctrl+J)"u8)) editor.ConnectEdges(component);
            ImGui.SameLine();
            if (ImGui.Button("Loop Cut"u8)) editor.LoopCut(component);
            ImGui.EndDisabled();
        }
        if (editor != null && mode == CsgSelectMode.Vertex)
        {
            if (ImGui.Button("Merge (Ctrl+M)"u8)) editor.MergeVertices(component);
            ImGui.SameLine();
            if (ImGui.Button("Weld"u8)) editor.WeldVertices(component);
        }
        ImGui.SetNextItemWidth(90);
        ImGui.DragFloat("##csg-bevel-amount"u8, ref BevelAmount, .005f, .001f, 1000, "%.3f"u8);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("How far the bevel reaches into each face."u8);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        ImGui.SliderInt("##csg-bevel-segments"u8, ref BevelSegments, 1, 12);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Segments: 1 is a flat chamfer, more round the edge."u8);
        var target = mode switch { CsgSelectMode.Edge => "Edges", CsgSelectMode.Face => "Outline", _ => "All Edges" };
        if (ImGui.Button(U8.Get($"Bevel {target} (Ctrl+B)"))) Bevel(component, editor);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Edge mode bevels the selected edges, Face mode the outline of the selected faces, Object mode every sharp edge."u8);
        if (brush.Shape != CsgBrushShape.Mesh && ImGui.Button("Convert to Editable Mesh (Tab)"u8))
            editor?.Convert(component);
    }

    /// <summary>Object tools: move pivots to the brushes' centres, snap positions to the grid, and the selection's combine/snap tools.</summary>
    private void ObjectTools(IReadOnlyList<AssetNode> entities)
    {
        ImGui.SeparatorText("Object"u8);
        if (ImGui.Button("Center Pivot"u8)) CenterPivots(entities);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moves each object's origin to the centre of its brushes (snapped to the grid); the brushes stay where they are."u8);
        ImGui.SameLine();
        if (ImGui.Button("Snap to Grid"u8)) SnapToGrid(entities);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Rounds each object's position to the grid."u8);
        if (brushTool() is not { } tool) return;
        if (entities.Count == 1)
        {
            ImGui.BeginDisabled(!tool.CanSnapEdges);
            if (ImGui.Button("Snap Edge to Edge"u8)) Status = tool.StartEdgeSnap() ?? "Click an edge of the selected object, then the edge it should sit flush against.";
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Moves the object (its mesh is unchanged) so one of its edges lies flush on another object's edge."u8);
        }
        else
        {
            if (ImGui.Button("Combine (Union)"u8)) Status = tool.UnionSelectedBrushes() ?? "Combined the selected brushes into one.";
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Merges the selected additive brushes into one editable mesh brush."u8);
        }
    }

    // ------------------------------------------------------------------ operations

    private void Bevel(AssetNode component, CsgMeshEditor? editor)
    {
        var mesh = CsgMeshEditor.Load(component).EditableMesh();
        var edges = editor?.Mode switch
        {
            CsgSelectMode.Edge => editor.SelectedEdges.ToList(),
            CsgSelectMode.Face => CsgBevel.OutlineEdges(mesh, editor.SelectedFaces),
            CsgSelectMode.Vertex => [],
            _ => CsgBevel.SharpEdges(mesh)
        };
        if (edges.Count == 0)
        {
            Status = "Select edges (Edge mode) or faces (Face mode) to bevel; Object mode bevels every edge.";
            return;
        }
        var result = CsgBevel.Bevel(mesh, edges, BevelAmount, BevelSegments);
        if (result == null)
        {
            Status = "Bevel failed: the amount may be larger than the faces allow. Try a smaller amount.";
            return;
        }
        context.Change(() => CsgMeshEditor.Write(component, result), false);
        context.RefreshViewport();
        editor?.ClearSelection();
        Status = $"Bevelled {edges.Count} edge{(edges.Count == 1 ? "" : "s")}.";
    }

    private void CenterPivots(IReadOnlyList<AssetNode> entities)
    {
        var moved = 0;
        context.Change(() =>
        {
            foreach (var entity in SceneTransformTools.Roots(entities))
            {
                var brushes = entity.Children("component").Where(CsgBrushGizmos.Supported).ToList();
                if (brushes.Count == 0) continue;
                var render = CsgSceneSolid.BrushWorld(entity);
                var points = brushes.SelectMany(c =>
                {
                    var brush = CsgMeshEditor.Load(c);
                    var matrix = float4x4.CreateTranslation(brush.Center) * render;
                    return brush.EditableMesh().Vertices.Select(v => float3.Transform(v, matrix));
                }).ToList();
                if (points.Count == 0 || !float4x4.Invert(render, out var toBrush)) continue;
                var min = points.Aggregate(float3.Min);
                var max = points.Aggregate(float3.Max);
                var centre = SnapPoint((min + max) * .5f);
                var shift = centre - render.Translation;
                if (shift.LengthSquared() < 1e-12f) continue;
                // Brush centres move back by the shift in brush space, so the geometry stays put.
                var brushShift = float3.TransformNormal(shift, toBrush);
                foreach (var c in brushes)
                    Edit(c, "center", SceneDocument.Text(CsgMeshEditor.Load(c).Center - brushShift));
                // Imported (mirrored) entities render with Z flipped, so their transform moves the other way on Z.
                var world = SceneDocument.World(entity);
                var mirrored = !Same(world, render);
                var entityShift = mirrored ? new float3(shift.X, shift.Y, -shift.Z) : shift;
                MoveEntity(entity, world.Translation + entityShift);
                if (float4x4.Invert(world, out var toLocal))
                {
                    var childShift = float3.TransformNormal(entityShift, toLocal);
                    foreach (var child in entity.Children("entity"))
                        if (child.Child("transform") is { } transform)
                            transform.SetProperty("position", SceneDocument.Text(SceneDocument.Vector((string?)transform.Property("position")) - childShift));
                }
                moved++;
            }
        }, false);
        context.RefreshViewport();
        Status = moved == 0 ? "Pivots already at the brushes' centres." : $"Centred {moved} pivot{(moved == 1 ? "" : "s")}.";
    }

    private void SnapToGrid(IReadOnlyList<AssetNode> entities)
    {
        context.Change(() =>
        {
            foreach (var entity in SceneTransformTools.Roots(entities))
                MoveEntity(entity, SnapPoint(SceneDocument.World(entity).Translation, force: true));
        }, false);
        context.RefreshViewport();
        Status = $"Snapped to the {context.SnapStep():0.###} m grid.";
    }

    /// <summary>Puts an entity's origin at a world position (through its parent's transform).</summary>
    private static void MoveEntity(AssetNode entity, float3 world)
    {
        var local = world;
        if (entity.Ancestors("entity").FirstOrDefault() is { } parent && float4x4.Invert(SceneDocument.World(parent), out var toParent))
            local = float3.Transform(world, toParent);
        entity.Child("transform")?.SetProperty("position", SceneDocument.Text(local));
    }

    private float3 SnapPoint(float3 point, bool force = false)
    {
        var step = context.SnapStep();
        if (!(force || context.SnapEnabled()) || !(step > 0)) return point;
        return new(MathF.Round(point.X / step) * step, MathF.Round(point.Y / step) * step, MathF.Round(point.Z / step) * step);
    }

    private static bool Same(float4x4 a, float4x4 b)
    {
        float[] x = [a.M11, a.M12, a.M13, a.M21, a.M22, a.M23, a.M31, a.M32, a.M33, a.M41, a.M42, a.M43];
        float[] y = [b.M11, b.M12, b.M13, b.M21, b.M22, b.M23, b.M31, b.M32, b.M33, b.M41, b.M42, b.M43];
        for (var i = 0; i < x.Length; i++)
            if (MathF.Abs(x[i] - y[i]) > 1e-5f) return false;
        return true;
    }

    /// <summary>Writes one brush field (creating it from the component template when missing) as an undo step.</summary>
    private void Edit(AssetNode component, string name, string value, bool gesture)
    {
        if (gesture) editingSettings = true;
        context.Change(() => Edit(component, name, value), gesture);
        context.RefreshViewport();
    }

    private static void Edit(AssetNode component, string name, string value)
    {
        var field = component.Children().FirstOrDefault(f => (string?)f.Property("name") == name);
        if (field == null)
        {
            field = new AssetNode(BuiltinComponents.Create(new CsgBrush()).Children().First(f => (string?)f.Property("name") == name));
            component.Add(field);
        }
        field.Value = value;
    }

    private static AssetNode? ActiveBrush(AssetNode entity)
        => entity.Children("component").Where(CsgBrushGizmos.Supported).FirstOrDefault(c => (bool?)c.Property("enabled") != false);

    private static string Label(CsgBrushShape shape) => Shapes.FirstOrDefault(s => s.Shape == shape).Label ?? shape.ToString();

    // ------------------------------------------------------------------ scene view: create tool and shortcuts

    public void DrawScene(float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (context.Playing() || !Enabled)
        {
            phase = Phase.None;
            return;
        }
        var io = ImGui.GetIO();
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(origin, origin + size)
            && !io.MouseDown[1] && !io.WantTextInput;
        if (hovered && io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.B, false)
            && context.Selection().FirstOrDefault() is { } selected && ActiveBrush(selected) is { } bevelled)
            Bevel(bevelled, brushTool()?.MeshEditor);
        if (Creating is not { } shape)
        {
            phase = Phase.None;
            return;
        }
        if (hovered || phase != Phase.None) captureFrame = ImGui.GetFrameCount();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) && (hovered || phase != Phase.None))
        {
            if (phase == Phase.None) Creating = null;
            phase = Phase.None;
            return;
        }
        var viewProjection = view * projection;
        var (rayOrigin, direction) = CsgFacePicking.Ray(view, projection, origin, size, io.MousePos);
        var snap = SceneTransformTools.SnapEnabled(context.SnapEnabled(), io.KeyShift) ? context.SnapStep() : 0;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        var color = NewOperation switch { CsgOperation.Subtract => new ImColor8(255, 145, 60), CsgOperation.Intersect => new ImColor8(210, 110, 255), _ => new ImColor8(50, 190, 255) };
        switch (phase)
        {
            case Phase.None:
                if (hovered && BasePlane(rayOrigin, direction) && OnPlane(rayOrigin, direction) is { } point)
                {
                    var at = InPlane(point, snap);
                    Marker(at);
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    {
                        start = corner = at;
                        phase = Phase.Base;
                    }
                }
                break;
            case Phase.Base:
                if (OnPlane(rayOrigin, direction) is { } dragged) corner = InPlane(dragged, snap);
                Rectangle();
                if (!io.MouseDown[0])
                {
                    // A click or a line becomes a default-sized footprint centred on it.
                    var minimum = Math.Max(snap, .5f);
                    for (var a = 0; a < 3; a++)
                        if (a != axis && MathF.Abs(corner[a] - start[a]) < 1e-4f)
                        {
                            start[a] -= minimum * .5f;
                            corner[a] += minimum * .5f;
                        }
                    height = grow * Math.Max(snap, .5f);
                    phase = Phase.Height;
                }
                break;
            case Phase.Height:
                var centre = (start + corner) * .5f;
                var normal = Axis(axis);
                var b = float3.Dot(normal, direction);
                if (1 - b * b > 1e-5f)
                {
                    var w0 = centre - rayOrigin;
                    var along = (b * float3.Dot(direction, w0) - float3.Dot(normal, w0)) / (1 - b * b);
                    var snapped = snap > 0 ? MathF.Round(along / snap) * snap : along;
                    if (MathF.Abs(snapped) < 1e-3f) snapped = (along < 0 ? -1 : 1) * Math.Max(snap, .01f);
                    height = snapped;
                }
                var (minPoint, maxPoint) = Box();
                var preview = Brush(shape, minPoint, maxPoint);
                CsgMeshEditor.DrawWire(preview.EditableMesh(), float4x4.CreateTranslation((minPoint + maxPoint) * .5f) * viewProjection, origin, size, color);
                var extent = maxPoint - minPoint;
                draw.AddText(io.MousePos + new float2(16, 12), new ImColor8(235, 238, 244), U8.Get($"{extent.X:0.###} x {extent.Y:0.###} x {extent.Z:0.###} m"));
                if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsKeyPressed(ImGuiKey.Enter, false))
                {
                    Create(shape, minPoint, maxPoint);
                    phase = Phase.None;
                    if (!io.KeyShift) Creating = null;
                }
                break;
        }
        draw.PopClipRect();

        void Marker(float3 at)
        {
            if (!Project(at, out var screen)) return;
            draw.AddLine(screen - new float2(7, 0), screen + new float2(7, 0), color, 2);
            draw.AddLine(screen - new float2(0, 7), screen + new float2(0, 7), color, 2);
        }
        void Rectangle()
        {
            var (u, v) = ((axis + 1) % 3, (axis + 2) % 3);
            var corners = new float3[4];
            for (var i = 0; i < 4; i++)
            {
                var p = start;
                p[u] = (i & 1) == 0 ? start[u] : corner[u];
                p[v] = (i & 2) == 0 ? start[v] : corner[v];
                corners[i] = p;
            }
            foreach (var (i, j) in new[] { (0, 1), (1, 3), (3, 2), (2, 0) })
                if (Project(corners[i], out var a) && Project(corners[j], out var c)) draw.AddLine(a, c, color, 2);
            var extent = corner - start;
            extent = new float3(MathF.Abs(extent.X), MathF.Abs(extent.Y), MathF.Abs(extent.Z));
            draw.AddText(io.MousePos + new float2(16, 12), new ImColor8(235, 238, 244), U8.Get($"{extent[u]:0.###} x {extent[v]:0.###} m"));
        }
        bool Project(float3 point, out float2 screen)
        {
            var clip = float4.Transform(new float4(point, 1), viewProjection);
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f;
        }
    }

    /// <summary>
    /// The plane new brushes start on, like TrenchBroom: the axis-aligned plane of the brush face under the cursor (the brush
    /// grows out of it), or the ground.
    /// </summary>
    private bool BasePlane(float3 rayOrigin, float3 direction)
    {
        if (CsgFacePicking.Pick(context.Scene(), rayOrigin, direction) is { } hit)
        {
            var normal = float3.Zero;
            for (var i = 0; i < hit.Outline.Length; i++)
            {
                var p = hit.Outline[i];
                var q = hit.Outline[(i + 1) % hit.Outline.Length];
                normal += new float3((p.Y - q.Y) * (p.Z + q.Z), (p.Z - q.Z) * (p.X + q.X), (p.X - q.X) * (p.Y + q.Y));
            }
            if (float3.Dot(normal, direction) > 0) normal = -normal;
            var magnitude = new float3(MathF.Abs(normal.X), MathF.Abs(normal.Y), MathF.Abs(normal.Z));
            axis = magnitude.X >= magnitude.Y && magnitude.X >= magnitude.Z ? 0 : magnitude.Y >= magnitude.Z ? 1 : 2;
            grow = normal[axis] >= 0 ? 1 : -1;
            plane = (rayOrigin + direction * hit.Distance)[axis];
            return true;
        }
        if (MathF.Abs(direction.Y) < 1e-5f) return false;
        axis = 1;
        plane = 0;
        grow = rayOrigin.Y >= 0 ? 1 : -1;
        return -rayOrigin.Y / direction.Y > 0;
    }

    private float3? OnPlane(float3 rayOrigin, float3 direction)
    {
        if (MathF.Abs(direction[axis]) < 1e-6f) return null;
        var t = (plane - rayOrigin[axis]) / direction[axis];
        return t > 0 ? rayOrigin + direction * t : null;
    }

    private float3 InPlane(float3 point, float snap)
    {
        for (var a = 0; a < 3; a++)
            point[a] = a == axis ? plane : snap > 0 ? MathF.Round(point[a] / snap) * snap : point[a];
        return point;
    }

    private (float3 Min, float3 Max) Box()
    {
        var a = start;
        var b = corner;
        b[axis] = plane + height;
        return (float3.Min(a, b), float3.Max(a, b));
    }

    private static float3 Axis(int index) => index == 0 ? float3.UnitX : index == 1 ? float3.UnitY : float3.UnitZ;

    /// <summary>A brush of <paramref name="shape"/> filling the box, with settings scaled to its size.</summary>
    private CsgBrush Brush(CsgBrushShape shape, float3 min, float3 max)
    {
        var half = float3.Max((max - min) * .5f, new(.001f));
        var brush = new CsgBrush { Shape = shape, Size = half, Operation = NewOperation };
        var rise = half.Y * 2;
        switch (shape)
        {
            case CsgBrushShape.Sphere:
                brush.Size = new(Math.Min(half.X, Math.Min(half.Y, half.Z)));
                break;
            case CsgBrushShape.Cylinder:
                brush.Size = new(Math.Min(half.X, half.Z), half.Y, Math.Min(half.X, half.Z));
                break;
            case CsgBrushShape.Stairs or CsgBrushShape.CurvedStairs:
                // Risers of about 20 cm.
                brush.StepCount = Math.Clamp((int)MathF.Round(rise / .2f), 2, 128);
                brush.InnerRadius = half.X * .3f;
                break;
            case CsgBrushShape.Arch:
                brush.Sides = 12;
                brush.Thickness = Math.Min(half.X, rise) * .25f;
                break;
            case CsgBrushShape.Pipe:
                brush.Thickness = Math.Min(half.X, half.Z) * .2f;
                break;
            case CsgBrushShape.Pillar:
                brush.BaseHeight = brush.CapitalHeight = rise * .1f;
                break;
            case CsgBrushShape.FloorPlan or CsgBrushShape.Trim:
                brush.Thickness = Math.Min(half.X, half.Z) * .2f;
                break;
        }
        return brush;
    }

    private void Create(CsgBrushShape shape, float3 min, float3 max)
    {
        var brush = Brush(shape, min, max);
        var centre = (min + max) * .5f;
        context.Change(() =>
        {
            var entity = context.Scene().CreateEntity(Label(shape), context.NewObjectParent());
            MoveEntity(entity, centre);
            var node = BuiltinComponents.Create(brush);
            if (materials.Current.Length > 0) CsgMaterials.SetBrushMaterial(node, materials.Current);
            entity.Add(node);
            context.Select(entity);
        }, false);
        context.RefreshViewport();
        Status = $"Created a {Label(shape).ToLowerInvariant()} brush. Select it to change its settings here.";
    }
}
