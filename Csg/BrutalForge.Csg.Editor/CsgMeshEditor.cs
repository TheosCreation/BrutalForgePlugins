using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Editor;

/// <summary>Element selection mode for editable CSG mesh brushes. Object mode edits the brush as a whole.</summary>
public enum CsgSelectMode { Object, Vertex, Edge, Face }

/// <summary>
/// ProBuilder/Blender-style element editing for <see cref="CsgBrushShape.Mesh"/> brushes: select vertices,
/// edges or faces in the scene view and move/rotate/scale them with the transform gizmo, plus topology
/// operations (extrude, inset, subdivide, connect, loop cut, merge, weld).
/// </summary>
/// <remarks>
/// Scene view shortcuts while the brush is selected: Tab toggles edit mode (converting primitives),
/// 1/2/3 pick vertex/edge/face, A selects all, Alt+A clears, Shift+click toggles, Alt+click selects a loop,
/// drag on empty space box-selects (Shift adds, Ctrl removes), Shift+drag the move gizmo extrudes faces,
/// Ctrl+E extrude, Ctrl+I inset, Ctrl+R loop cut at the hovered edge, Ctrl+M merge, Ctrl+J connect edges.
/// </remarks>
public sealed class CsgMeshEditor(EditorSceneToolContext context)
{
    public CsgSelectMode Mode { get; private set; }
    public HashSet<int> SelectedVertices { get; } = [];
    public HashSet<CsgEdge> SelectedEdges { get; } = [];
    public HashSet<int> SelectedFaces { get; } = [];
    public float ExtrudeDistance = .5f;
    public float InsetAmount = .25f;
    public float WeldDistance = .01f;

    private CsgSelectMode lastElementMode = CsgSelectMode.Vertex;
    private string? ownerId;
    private int captureFrame = -1;
    private bool dragging;
    private CsgEditableMesh? dragPreview;
    private CsgEditableMesh? dragStart;
    private HashSet<int> dragVertices = [];
    private float4x4 dragStartModel;
    private float4x4 gizmoModel;
    private bool pressing;
    private float2 pressPosition;
    private int hoverVertex = -1;
    private CsgEdge? hoverEdge;
    private int hoverFace = -1;

    /// <summary>True on frames where element editing owns left clicks in the scene view.</summary>
    public bool CapturesMouse => captureFrame == ImGui.GetFrameCount();

    public void Reset()
    {
        Mode = CsgSelectMode.Object;
        ownerId = null;
        ClearSelection();
        dragging = false;
        dragPreview = null;
        pressing = false;
    }

    public void ClearSelection()
    {
        SelectedVertices.Clear();
        SelectedEdges.Clear();
        SelectedFaces.Clear();
    }

    public static bool IsMesh(AssetNode component) => (string?)component.Children().FirstOrDefault(f => (string?)f.Property("name") == "shape")?.Value is "Mesh" or "4";

    public static CsgBrush Load(AssetNode component) => (CsgBrush)ComponentDocument.Load(typeof(CsgBrush), component, allowMissingAssetReferences: true);

    /// <summary>Stores mesh data and switches the brush to the Mesh shape; other fields stay intact.</summary>
    public static void Write(AssetNode component, CsgEditableMesh mesh)
    {
        Set("shape", "enum", "Mesh").SetProperty("options", string.Join("|", Enum.GetNames<CsgBrushShape>()));
        Set("mesh", "string", mesh.Encode());
        AssetNode Set(string name, string type, string value)
        {
            var field = component.Children().FirstOrDefault(f => (string?)f.Property("name") == name);
            if (field == null)
            {
                field = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", type));
                component.Add(field);
            }
            field.Value = value;
            return field;
        }
    }

    /// <summary>Converts a primitive brush into an editable mesh with the same shape and placement.</summary>
    public void Convert(AssetNode component)
    {
        var brush = Load(component);
        if (brush.Shape == CsgBrushShape.Mesh) return;
        var mesh = brush.EditableMesh();
        context.Change(() => Write(component, mesh), false);
        context.RefreshViewport();
    }

    public void SetMode(CsgSelectMode mode, AssetNode? component = null)
    {
        if (mode != CsgSelectMode.Object && component != null && !IsMesh(component)) Convert(component);
        if (mode != Mode && component != null && mode != CsgSelectMode.Object && Mode != CsgSelectMode.Object)
            ConvertSelection(Load(component).EditableMesh(), mode);
        Mode = mode;
        if (mode != CsgSelectMode.Object) lastElementMode = mode;
        context.ClearBoundsSelection();
    }

    /// <summary>Keeps the selection when switching modes, like ProBuilder: elements map to the touched vertices.</summary>
    private void ConvertSelection(CsgEditableMesh mesh, CsgSelectMode to)
    {
        var vertices = SelectionVertices(mesh);
        ClearSelection();
        if (to == CsgSelectMode.Vertex) SelectedVertices.UnionWith(vertices);
        else if (to == CsgSelectMode.Edge) SelectedEdges.UnionWith(mesh.Edges().Where(e => vertices.Contains(e.A) && vertices.Contains(e.B)));
        else
            for (var f = 0; f < mesh.Faces.Count; f++)
                if (mesh.Faces[f].All(vertices.Contains)) SelectedFaces.Add(f);
    }

    /// <summary>Vertices affected by the current selection.</summary>
    public HashSet<int> SelectionVertices(CsgEditableMesh mesh) => Mode switch
    {
        CsgSelectMode.Vertex => SelectedVertices.ToHashSet(),
        CsgSelectMode.Edge => SelectedEdges.SelectMany(e => new[] { e.A, e.B }).ToHashSet(),
        CsgSelectMode.Face => SelectedFaces.SelectMany(f => mesh.Faces[f]).ToHashSet(),
        _ => []
    };

    private void Validate(CsgEditableMesh mesh)
    {
        SelectedVertices.RemoveWhere(v => v >= mesh.Vertices.Count);
        SelectedFaces.RemoveWhere(f => f >= mesh.Faces.Count);
        if (SelectedEdges.Count > 0)
        {
            var edges = mesh.Edges().ToHashSet();
            SelectedEdges.RemoveWhere(e => !edges.Contains(e));
        }
    }

    // ------------------------------------------------------------------ operations

    /// <summary>Runs a topology/geometry edit as one undo step.</summary>
    public void Edit(AssetNode component, Action<CsgEditableMesh> edit)
    {
        var mesh = Load(component).EditableMesh();
        Validate(mesh);
        edit(mesh);
        context.Change(() => Write(component, mesh), false);
        context.RefreshViewport();
    }

    public void ExtrudeFaces(AssetNode component) => Edit(component, mesh => mesh.Extrude(SelectedFaces, ExtrudeDistance));

    /// <summary>Gives the selected faces material slot <paramref name="slot"/> (0 = the brush material, n = Face Materials entry n).</summary>
    public void AssignFaceMaterial(AssetNode component, int slot) => Edit(component, mesh =>
    {
        foreach (var face in SelectedFaces) mesh.SetFaceMaterial(face, slot);
    });

    public void InsetFaces(AssetNode component) => Edit(component, mesh => mesh.Inset(SelectedFaces, InsetAmount));

    public void SubdivideFaces(AssetNode component) => Edit(component, mesh =>
    {
        var before = mesh.Faces.Count;
        mesh.SubdivideFaces(SelectedFaces);
        SelectedFaces.UnionWith(Enumerable.Range(before, mesh.Faces.Count - before));
    });

    public void SubdivideEdges(AssetNode component) => Edit(component, mesh =>
    {
        var split = mesh.SplitEdges(SelectedEdges);
        SelectedEdges.Clear();
        foreach (var (edge, middle) in split)
        {
            SelectedEdges.Add(new(edge.A, middle));
            SelectedEdges.Add(new(middle, edge.B));
        }
    });

    public void ConnectEdges(AssetNode component) => Edit(component, mesh =>
    {
        var created = mesh.Connect(SelectedEdges);
        SelectedEdges.Clear();
        SelectedEdges.UnionWith(created);
    });

    /// <summary>Blender Ctrl+R: inserts an edge loop through the hovered (or first selected) edge.</summary>
    public void LoopCut(AssetNode component, CsgEdge? at = null)
    {
        var edge = at ?? hoverEdge ?? (SelectedEdges.Count > 0 ? SelectedEdges.First() : null);
        if (edge is not { } target) return;
        Edit(component, mesh =>
        {
            var created = mesh.LoopCut(target);
            ClearSelection();
            SelectedEdges.UnionWith(created);
        });
        Mode = lastElementMode = CsgSelectMode.Edge;
    }

    public void MergeVertices(AssetNode component) => Edit(component, mesh =>
    {
        var vertices = SelectionVertices(mesh);
        mesh.Merge(vertices);
        ClearSelection();
    });

    public void WeldVertices(AssetNode component) => Edit(component, mesh =>
    {
        var vertices = SelectionVertices(mesh);
        mesh.Weld(vertices.Count > 0 ? vertices : Enumerable.Range(0, mesh.Vertices.Count), WeldDistance);
        ClearSelection();
    });

    public void SelectAll(CsgEditableMesh mesh)
    {
        ClearSelection();
        if (Mode == CsgSelectMode.Vertex) SelectedVertices.UnionWith(Enumerable.Range(0, mesh.Vertices.Count));
        else if (Mode == CsgSelectMode.Edge) SelectedEdges.UnionWith(mesh.Edges());
        else if (Mode == CsgSelectMode.Face) SelectedFaces.UnionWith(Enumerable.Range(0, mesh.Faces.Count));
    }

    /// <summary>Moves the selection so its center lands at <paramref name="center"/> (brush-local units).</summary>
    public void MoveSelection(AssetNode component, float3 center)
    {
        var mesh = Load(component).EditableMesh();
        var vertices = SelectionVertices(mesh);
        if (vertices.Count == 0) return;
        var offset = center - Center(mesh, vertices);
        mesh.Transform(vertices, float4x4.CreateTranslation(offset));
        context.Change(() => Write(component, mesh), true);
        context.RefreshViewport();
    }

    public static float3 Center(CsgEditableMesh mesh, IReadOnlyCollection<int> vertices)
        => vertices.Count == 0 ? float3.Zero : vertices.Aggregate(float3.Zero, (sum, v) => sum + mesh.Vertices[v]) / vertices.Count;

    // ------------------------------------------------------------------ shortcuts

    /// <summary>Handles mode and operation shortcuts while the scene view is hovered.</summary>
    public void Shortcuts(AssetNode owner, AssetNode component, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        if (!ImGui.IsWindowHovered() || !ImGui.IsMouseHoveringRect(origin, origin + size) || io.WantTextInput || io.MouseDown[1] || dragging)
            return;
        Track(owner);
        if (ImGui.IsKeyPressed(ImGuiKey.Tab, false))
        {
            SetMode(Mode == CsgSelectMode.Object ? lastElementMode : CsgSelectMode.Object, component);
            return;
        }
        if (Mode == CsgSelectMode.Object || !IsMesh(component)) return;
        if (!io.KeyCtrl && !io.KeyAlt)
        {
            if (ImGui.IsKeyPressed(ImGuiKey._1, false)) SetMode(CsgSelectMode.Vertex, component);
            if (ImGui.IsKeyPressed(ImGuiKey._2, false)) SetMode(CsgSelectMode.Edge, component);
            if (ImGui.IsKeyPressed(ImGuiKey._3, false)) SetMode(CsgSelectMode.Face, component);
            if (ImGui.IsKeyPressed(ImGuiKey.A, false)) SelectAll(Load(component).EditableMesh());
        }
        if (io.KeyAlt && ImGui.IsKeyPressed(ImGuiKey.A, false)) ClearSelection();
        if (!io.KeyCtrl) return;
        if (ImGui.IsKeyPressed(ImGuiKey.E, false) && SelectedFaces.Count > 0) ExtrudeFaces(component);
        if (ImGui.IsKeyPressed(ImGuiKey.I, false) && SelectedFaces.Count > 0) InsetFaces(component);
        if (ImGui.IsKeyPressed(ImGuiKey.R, false)) LoopCut(component);
        if (ImGui.IsKeyPressed(ImGuiKey.M, false)) MergeVertices(component);
        if (ImGui.IsKeyPressed(ImGuiKey.J, false) && SelectedEdges.Count > 0) ConnectEdges(component);
    }

    private void Track(AssetNode owner)
    {
        var id = (string?)owner.Property("id");
        if (id == ownerId) return;
        ownerId = id;
        Mode = CsgSelectMode.Object;
        ClearSelection();
        dragging = false;
        dragPreview = null;
        pressing = false;
    }

    // ------------------------------------------------------------------ scene view

    private sealed class Frame(CsgEditableMesh mesh, float4x4 model)
    {
        public readonly CsgEditableMesh Mesh = mesh;
        public readonly float4x4 Model = model;
        public readonly float3[] World = mesh.Vertices.Select(v => float3.Transform(v, model)).ToArray();
        public readonly float2[] Screen = new float2[mesh.Vertices.Count];
        public readonly float[] Depth = new float[mesh.Vertices.Count];
        public readonly bool[] Visible = new bool[mesh.Vertices.Count];
        public readonly bool[] FrontFace = new bool[mesh.Faces.Count];
        public readonly HashSet<int> FrontVertices = [];
        public readonly HashSet<CsgEdge> FrontEdges = [];
        public readonly List<CsgEdge> Edges = mesh.Edges();

        public void Compute(float4x4 viewProjection, float2 origin, float2 size)
        {
            for (var i = 0; i < World.Length; i++)
            {
                var clip = float4.Transform(new float4(World[i], 1), viewProjection);
                Visible[i] = clip.W > .04f;
                var w = Math.Max(clip.W, .0001f);
                Screen[i] = origin + new float2((clip.X / w + 1) * size.X * .5f, (1 - clip.Y / w) * size.Y * .5f);
                Depth[i] = clip.Z / w;
            }
            var mirrored = Model.GetDeterminant() < 0;
            for (var f = 0; f < Mesh.Faces.Count; f++)
            {
                var face = Mesh.Faces[f];
                if (face.Any(i => !Visible[i])) continue;
                var area = 0f;
                for (var i = 0; i < face.Length; i++)
                {
                    var a = Screen[face[i]];
                    var b = Screen[face[(i + 1) % face.Length]];
                    area += a.X * b.Y - b.X * a.Y;
                }
                // Screen Y points down, so outward CCW faces have negative area.
                FrontFace[f] = mirrored ? area > 0 : area < 0;
                if (!FrontFace[f]) continue;
                for (var i = 0; i < face.Length; i++)
                {
                    FrontVertices.Add(face[i]);
                    FrontEdges.Add(new(face[i], face[(i + 1) % face.Length]));
                }
            }
        }
    }

    /// <summary>Draws and edits the element selection. Returns false in object mode or for non-mesh brushes.</summary>
    public bool Draw(AssetNode owner, AssetNode component, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        Track(owner);
        if (Mode == CsgSelectMode.Object) return false;
        if (!IsMesh(component))
        {
            Mode = CsgSelectMode.Object;
            return false;
        }
        captureFrame = ImGui.GetFrameCount();
        var brush = Load(component);
        var mesh = dragPreview ?? brush.EditableMesh();
        Validate(mesh);
        var model = float4x4.CreateTranslation(brush.Center) * reflect * SceneDocument.World(owner) * reflect;
        var viewProjection = view * projection;
        var frame = new Frame(mesh, model);
        frame.Compute(viewProjection, origin, size);
        var io = ImGui.GetIO();
        if (dragging && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            dragging = false;
            dragStart = null;
            dragPreview = null;
            return true;
        }
        var mouse = io.MousePos;
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, origin + size) && !io.MouseDown[1];

        var gizmoActive = DrawTransformGizmo(component, frame, view, projection, origin, size);
        var gizmoBusy = gizmoActive || SceneGizmo.bf_gizmo_over() || SceneGizmo.bf_gizmo_using();
        UpdateHover(frame, mouse, hovered && !gizmoBusy);
        if (hovered && !gizmoBusy && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            pressing = true;
            pressPosition = mouse;
        }
        if (pressing && !io.MouseDown[0])
        {
            pressing = false;
            var delta = mouse - pressPosition;
            if (delta.X * delta.X + delta.Y * delta.Y < 25) Click(frame, io.KeyShift, io.KeyCtrl, io.KeyAlt);
            else BoxSelect(frame, float2.Min(pressPosition, mouse), float2.Max(pressPosition, mouse), io.KeyShift, io.KeyCtrl);
        }
        Paint(frame, origin, size, mouse);
        return true;
    }

    private bool DrawTransformGizmo(AssetNode component, Frame frame, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var selection = SelectionVertices(frame.Mesh);
        if (selection.Count == 0 && !dragging) return false;
        if (!dragging)
        {
            var pivot = selection.Aggregate(float3.Zero, (sum, v) => sum + frame.World[v]) / selection.Count;
            gizmoModel = float4x4.CreateTranslation(pivot);
        }
        var tool = context.GetTransformTool();
        var operation = tool is 7 or 120 or 896 ? tool : 7;
        var io = ImGui.GetIO();
        var snap = SceneTransformTools.SnapEnabled(operation == 7 ? context.SnapEnabled() : io.KeyCtrl, io.KeyShift);
        var before = gizmoModel;
        var changed = SceneGizmo.Draw(origin, size, view, projection, ref gizmoModel, operation, false, snap, context.SnapStep());
        if (changed)
        {
            if (!dragging)
            {
                dragging = true;
                dragStartModel = before;
                dragStart = frame.Mesh.Clone();
                // ProBuilder: Shift+drag with the move gizmo extrudes the selected faces first.
                dragVertices = io.KeyShift && Mode == CsgSelectMode.Face && operation == 7 && SelectedFaces.Count > 0
                    ? dragStart.Extrude(SelectedFaces, 0)
                    : selection;
            }
            if (float4x4.Invert(dragStartModel, out var startInverse) && float4x4.Invert(frame.Model, out var modelInverse))
            {
                var local = frame.Model * (startInverse * gizmoModel) * modelInverse;
                var edited = dragStart!.Clone();
                edited.Transform(dragVertices, local);
                dragPreview = edited;
            }
        }
        if (dragging && !SceneGizmo.bf_gizmo_using())
        {
            if (dragPreview is { } edited)
                context.Change(() => Write(component, edited), false);
            dragging = false;
            dragStart = null;
            dragPreview = null;
        }
        return dragging;
    }

    private void UpdateHover(Frame frame, float2 mouse, bool active)
    {
        hoverVertex = -1;
        hoverEdge = null;
        hoverFace = -1;
        if (!active) return;
        var best = 10f;
        foreach (var v in frame.FrontVertices)
        {
            var distance = float2.Distance(frame.Screen[v], mouse);
            if (distance < best) { best = distance; hoverVertex = v; }
        }
        best = 8f;
        foreach (var edge in frame.FrontEdges)
        {
            var distance = SegmentDistance(mouse, frame.Screen[edge.A], frame.Screen[edge.B]);
            if (distance < best) { best = distance; hoverEdge = edge; }
        }
        var depth = float.MaxValue;
        for (var f = 0; f < frame.Mesh.Faces.Count; f++)
        {
            if (!frame.FrontFace[f]) continue;
            foreach (var (a, b, c) in frame.Mesh.Triangulate(f))
            {
                if (!InTriangle(mouse, frame.Screen[a], frame.Screen[b], frame.Screen[c])) continue;
                var z = (frame.Depth[a] + frame.Depth[b] + frame.Depth[c]) / 3;
                if (z < depth) { depth = z; hoverFace = f; }
            }
        }
    }

    private void Click(Frame frame, bool shift, bool ctrl, bool alt)
    {
        var additive = shift || ctrl;
        if (alt && hoverEdge is { } loopEdge)
        {
            if (!additive) ClearSelection();
            if (Mode == CsgSelectMode.Face)
            {
                var ring = frame.Mesh.EdgeRing(loopEdge).ToHashSet();
                for (var f = 0; f < frame.Mesh.Faces.Count; f++)
                {
                    var face = frame.Mesh.Faces[f];
                    if (Enumerable.Range(0, face.Length).Count(i => ring.Contains(new(face[i], face[(i + 1) % face.Length]))) >= 2) SelectedFaces.Add(f);
                }
            }
            else
            {
                var loop = frame.Mesh.EdgeLoop(loopEdge);
                if (Mode == CsgSelectMode.Edge) SelectedEdges.UnionWith(loop);
                else SelectedVertices.UnionWith(loop.SelectMany(e => new[] { e.A, e.B }));
            }
            return;
        }
        if (!additive) ClearSelection();
        switch (Mode)
        {
            case CsgSelectMode.Vertex when hoverVertex >= 0:
                if (!SelectedVertices.Add(hoverVertex) && additive) SelectedVertices.Remove(hoverVertex);
                break;
            case CsgSelectMode.Edge when hoverEdge is { } edge:
                if (!SelectedEdges.Add(edge) && additive) SelectedEdges.Remove(edge);
                break;
            case CsgSelectMode.Face when hoverFace >= 0:
                if (!SelectedFaces.Add(hoverFace) && additive) SelectedFaces.Remove(hoverFace);
                break;
        }
    }

    private void BoxSelect(Frame frame, float2 min, float2 max, bool add, bool subtract)
    {
        if (!add && !subtract) ClearSelection();
        bool Inside(float2 p) => p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y;
        void Apply<T>(HashSet<T> set, T item) { if (subtract) set.Remove(item); else set.Add(item); }
        switch (Mode)
        {
            case CsgSelectMode.Vertex:
                foreach (var v in frame.FrontVertices.Where(v => Inside(frame.Screen[v]))) Apply(SelectedVertices, v);
                break;
            case CsgSelectMode.Edge:
                foreach (var e in frame.FrontEdges.Where(e => Inside(frame.Screen[e.A]) && Inside(frame.Screen[e.B]))) Apply(SelectedEdges, e);
                break;
            case CsgSelectMode.Face:
                for (var f = 0; f < frame.Mesh.Faces.Count; f++)
                {
                    if (!frame.FrontFace[f]) continue;
                    var center = frame.Mesh.Faces[f].Aggregate(float2.Zero, (sum, v) => sum + frame.Screen[v]) / frame.Mesh.Faces[f].Length;
                    if (Inside(center)) Apply(SelectedFaces, f);
                }
                break;
        }
    }

    private void Paint(Frame frame, float2 origin, float2 size, float2 mouse)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        var selectedColor = new ImColor8(255, 160, 40);
        var hoverColor = new ImColor8(255, 235, 140);
        void FillFace(int f, ImColor8 color)
        {
            foreach (var (a, b, c) in frame.Mesh.Triangulate(f))
                if (frame.Visible[a] && frame.Visible[b] && frame.Visible[c])
                    draw.AddTriangleFilled(frame.Screen[a], frame.Screen[b], frame.Screen[c], color);
        }
        foreach (var f in SelectedFaces) FillFace(f, new ImColor8(255, 150, 40, 80));
        if (Mode == CsgSelectMode.Face && hoverFace >= 0 && !SelectedFaces.Contains(hoverFace)) FillFace(hoverFace, new ImColor8(255, 235, 140, 50));
        var selectedEdges = Mode == CsgSelectMode.Face
            ? SelectedFaces.SelectMany(f => frame.Mesh.Faces[f].Select((v, i) => new CsgEdge(v, frame.Mesh.Faces[f][(i + 1) % frame.Mesh.Faces[f].Length]))).ToHashSet()
            : SelectedEdges;
        foreach (var edge in frame.Edges)
        {
            if (!frame.Visible[edge.A] || !frame.Visible[edge.B]) continue;
            var front = frame.FrontEdges.Contains(edge);
            var color = selectedEdges.Contains(edge) ? selectedColor : front ? new ImColor8(225, 230, 240, 220) : new ImColor8(225, 230, 240, 55);
            draw.AddLine(frame.Screen[edge.A], frame.Screen[edge.B], color, selectedEdges.Contains(edge) ? 2.5f : front ? 1.5f : 1f);
        }
        if (Mode == CsgSelectMode.Edge && hoverEdge is { } hovered)
            draw.AddLine(frame.Screen[hovered.A], frame.Screen[hovered.B], hoverColor, 3f);
        if (Mode == CsgSelectMode.Vertex)
            for (var v = 0; v < frame.Screen.Length; v++)
            {
                if (!frame.Visible[v]) continue;
                var front = frame.FrontVertices.Contains(v);
                if (SelectedVertices.Contains(v)) draw.AddCircleFilled(frame.Screen[v], 5f, selectedColor);
                else if (v == hoverVertex) draw.AddCircleFilled(frame.Screen[v], 5f, hoverColor);
                else draw.AddCircleFilled(frame.Screen[v], front ? 3.5f : 2f, front ? new ImColor8(80, 200, 255) : new ImColor8(80, 200, 255, 70));
            }
        if (pressing)
        {
            var delta = mouse - pressPosition;
            if (delta.X * delta.X + delta.Y * delta.Y >= 25)
            {
                var min = float2.Min(pressPosition, mouse);
                var max = float2.Max(pressPosition, mouse);
                draw.AddRectFilled(min, max, new ImColor8(110, 205, 255, 35));
                draw.AddRect(min, max, new ImColor8(110, 205, 255, 210), 0, ImDrawFlags.None, 1);
            }
        }
        draw.PopClipRect();
    }

    /// <summary>Draws a mesh brush's edges in object mode.</summary>
    public static void DrawWire(CsgEditableMesh mesh, float4x4 matrix, float2 origin, float2 size, ImColor8 color)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        var screen = new float2[mesh.Vertices.Count];
        var visible = new bool[mesh.Vertices.Count];
        for (var i = 0; i < screen.Length; i++)
        {
            var clip = float4.Transform(new float4(mesh.Vertices[i], 1), matrix);
            visible[i] = clip.W > .04f;
            screen[i] = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
        }
        foreach (var edge in mesh.Edges())
            if (visible[edge.A] && visible[edge.B])
                draw.AddLine(screen[edge.A], screen[edge.B], color, 1.5f);
        draw.PopClipRect();
    }

    private static float SegmentDistance(float2 p, float2 a, float2 b)
    {
        var ab = b - a;
        var length = float2.Dot(ab, ab);
        var t = length < 1e-6f ? 0 : Math.Clamp(float2.Dot(p - a, ab) / length, 0, 1);
        return float2.Distance(p, a + ab * t);
    }

    private static bool InTriangle(float2 p, float2 a, float2 b, float2 c)
    {
        static float Cross(float2 u, float2 v) => u.X * v.Y - u.Y * v.X;
        var d1 = Cross(b - a, p - a);
        var d2 = Cross(c - b, p - b);
        var d3 = Cross(a - c, p - c);
        return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0));
    }
}
