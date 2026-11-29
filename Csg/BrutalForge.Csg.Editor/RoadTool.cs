using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Csg;

/// <summary>
/// Scene editing for <see cref="Road"/>: the curve and its edges are drawn while the road is selected; with Edit Points
/// on, click a point to select it and move it with the move gizmo, or drag a point to move it across the ground (Shift
/// moves it up and down). Ctrl+click adds a point after the last one, and Alt+click a point removes it. The road mesh
/// follows live while dragging; the scene is written once, on release.
/// </summary>
public sealed class RoadTool(EditorSceneToolContext context) : IEditorSceneTool
{
    private bool editing = true;
    private int dragged = -1, captureFrame = -1;
    private float3[]? dragPoints;
    private AssetNode? dragComponent, dragOwner;
    private bool dragPreviewed = true;
    private float dragPlaneY;
    private float2 dragMouseStart;
    private float dragStartY;
    // The selected point (of selectedComponent) carries the move gizmo.
    private int selected = -1;
    private AssetNode? selectedComponent;
    private bool gizmoDragging;
    private float4x4 gizmoModel;

    public void Reset()
    {
        FinishDrag();
        Select(null, -1);
    }

    private void Select(AssetNode? component, int index)
    {
        selectedComponent = index >= 0 ? component : null;
        selected = component == null ? -1 : index;
    }

    private int Selected(AssetNode component, int count) => ReferenceEquals(selectedComponent, component) && selected < count ? selected : -1;
    public bool Supports(AssetNode component) => (string?)component.Property("type") == Road.TypeId;
    public bool HidesField(AssetNode component, string name) => name is "points" or "texture";
    public bool CapturesMouse() => captureFrame == ImGui.GetFrameCount();

    private static Road Read(AssetNode component) => (Road)ComponentDocument.Load(typeof(Road), component, allowMissingAssetReferences: true);
    private static AssetNode? ActiveRoad(AssetNode owner)
        => owner.Children("component").FirstOrDefault(c => (string?)c.Property("type") == Road.TypeId && (bool?)c.Property("enabled") != false);

    /// <summary>Replaces the component's points with a freshly serialized copy, so the stored format is always the component's own.</summary>
    internal static void WritePoints(AssetNode component, float3[] points)
    {
        var road = Read(component);
        road.Points = points;
        var fresh = BuiltinComponents.Create(road).Children().First(c => (string?)c.Property("name") == "points");
        if (component.Children().FirstOrDefault(c => (string?)c.Property("name") == "points") is { } existing)
            existing.ReplaceWith(new AssetNode(fresh));
        else
            component.Add(new AssetNode(fresh));
    }

    private static void WriteTexture(AssetNode component, string id)
    {
        var road = Read(component);
        road.Texture = id;
        var fresh = BuiltinComponents.Create(road).Children().First(c => (string?)c.Property("name") == "texture");
        if (component.Children().FirstOrDefault(c => (string?)c.Property("name") == "texture") is { } existing)
            existing.ReplaceWith(new AssetNode(fresh));
        else
            component.Add(new AssetNode(fresh));
    }

    private void SetPoints(AssetNode component, float3[] points)
    {
        context.Change(() => WritePoints(component, points), false);
        context.RefreshViewport();
    }

    public void Inspector(AssetNode component)
    {
        var road = Read(component);
        ImGui.Separator();
        ImGui.Text("Texture"u8);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        context.AssetReference(road.Texture, "Engine.Texture2D", id =>
        {
            context.Change(() => WriteTexture(component, id), false);
            context.RefreshViewport();
        });
        if (ImGui.Button(editing ? "Stop Editing Points"u8 : "Edit Points"u8, new float2(-1, 0)))
        {
            editing = !editing;
            FinishDrag();
        }
        ImGui.TextWrapped("Click a point to select it and move it with the gizmo, or drag it (Shift: up/down). Ctrl+click adds a point after the last one; Alt+click a point removes it."u8);
        var points = road.Points;
        var current = Selected(component, points.Length);
        var remove = -1;
        var insert = -1;
        for (var i = 0; i < points.Length; i++)
        {
            ImGui.PushID(i);
            var point = points[i];
            if (ImGui.SmallButton(i == current ? ">"u8 : "o"u8)) Select(component, i);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Select this point"u8);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-60);
            if (ImGui.DragFloat3("##road-point"u8, ref point, .1f))
            {
                var edited = (float3[])points.Clone();
                edited[i] = point;
                context.Change(() => WritePoints(component, edited), ImGui.IsMouseDown(ImGuiMouseButton.Left));
                context.RefreshViewport();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("+"u8)) insert = i;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Insert a point after this one"u8);
            ImGui.SameLine();
            if (ImGui.SmallButton("X"u8)) remove = i;
            ImGui.PopID();
        }
        if (insert >= 0)
        {
            var list = points.ToList();
            var next = insert + 1 < points.Length ? points[insert + 1] : points[insert] + (insert > 0 ? points[insert] - points[insert - 1] : new float3(10, 0, 0));
            list.Insert(insert + 1, (points[insert] + next) * .5f);
            SetPoints(component, [.. list]);
            Select(component, insert + 1);
        }
        else if (remove >= 0 && points.Length > 2)
        {
            SetPoints(component, points.Where((_, i) => i != remove).ToArray());
            Select(component, current == remove ? -1 : current > remove ? current - 1 : current);
        }
        if (ImGui.Button("Reverse"u8))
            SetPoints(component, points.Reverse().ToArray());
    }

    private void FinishDrag()
    {
        if (dragPoints != null && dragComponent != null)
        {
            var target = dragComponent; var data = dragPoints;
            context.Change(() => WritePoints(target, data), false);
            context.EndGesture();
            if (dragPreviewed) context.KeepViewport();
            else context.RefreshViewport();
        }
        dragged = -1;
        dragPoints = null;
        dragComponent = dragOwner = null;
        dragPreviewed = true;
        gizmoDragging = false;
    }

    private void BeginDrag(AssetNode component, AssetNode owner, float3[] points, int index)
    {
        dragged = index;
        dragPoints = (float3[])points.Clone();
        dragComponent = component;
        dragOwner = owner;
        dragPreviewed = true;
    }

    public bool DrawGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var component = ActiveRoad(owner);
        if (component == null || !editing || context.Playing())
        {
            if (dragPoints != null && ReferenceEquals(dragComponent, component)) FinishDrag();
            return false;
        }
        var world = reflect * SceneDocument.World(owner) * reflect;
        if (!float4x4.Invert(world, out var inverse) || !float4x4.Invert(view * projection, out var inverseViewProjection))
            return false;
        var road = Read(component);
        var points = dragPoints != null && ReferenceEquals(dragComponent, component) ? dragPoints : road.Points;
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var inside = mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X <= origin.X + size.X && mouse.Y <= origin.Y + size.Y;
        var hovered = inside && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && !ImGui.IsMouseDown(ImGuiMouseButton.Right);
        var matrix = world * view * projection;
        bool Project(float3 local, out float2 screen)
        {
            var clip = float4.Transform(new float4(local, 1), matrix);
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f && clip.Z >= -clip.W && clip.Z <= clip.W;
        }
        // Mouse ray in entity-local space, and its crossing with the level plane at height y.
        var ndc = new float2((mouse.X - origin.X) / size.X * 2 - 1, 1 - (mouse.Y - origin.Y) / size.Y * 2);
        var rayStart = float3.Transform(Unproject(new float3(ndc.X, ndc.Y, -1), inverseViewProjection), inverse);
        var rayDirection = float3.Transform(Unproject(new float3(ndc.X, ndc.Y, 1), inverseViewProjection), inverse) - rayStart;
        float3? OnPlane(float y)
        {
            if (MathF.Abs(rayDirection.Y) < 1e-6f) return null;
            var t = (y - rayStart.Y) / rayDirection.Y;
            return t > 0 ? rayStart + rayDirection * t : null;
        }

        var hover = -1;
        var best = 9f * 9f;
        for (var i = 0; i < points.Length; i++)
            if (Project(points[i], out var screen) && float2.DistanceSquared(screen, mouse) < best)
            {
                best = float2.DistanceSquared(screen, mouse);
                hover = i;
            }
        if (hovered) captureFrame = ImGui.GetFrameCount();

        // Move gizmo on the selected point (world space). Hidden while a point is dragged directly.
        var current = Selected(component, points.Length);
        var gizmoBusy = false;
        if (current >= 0 && (dragPoints == null || gizmoDragging))
        {
            if (!gizmoDragging) gizmoModel = float4x4.CreateTranslation(float3.Transform(points[current], world));
            var snap = SceneTransformTools.SnapEnabled(context.SnapEnabled(), io.KeyShift);
            if (SceneGizmo.Draw(origin, size, view, projection, ref gizmoModel, 7, false, snap, context.SnapStep()))
            {
                if (!gizmoDragging)
                {
                    BeginDrag(component, owner, points, current);
                    gizmoDragging = true;
                }
                dragPoints![current] = float3.Transform(new float3(gizmoModel.M41, gizmoModel.M42, gizmoModel.M43), inverse);
                Preview(owner, road);
            }
            if (gizmoDragging && !SceneGizmo.bf_gizmo_using()) FinishDrag();
            gizmoBusy = gizmoDragging || SceneGizmo.bf_gizmo_over() || SceneGizmo.bf_gizmo_using();
            if (gizmoBusy) hover = -1;
        }

        if (hovered && !gizmoBusy && dragPoints == null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (io.KeyAlt && hover >= 0 && points.Length > 2)
            {
                SetPoints(component, points.Where((_, i) => i != hover).ToArray());
                Select(component, current == hover ? -1 : current > hover ? current - 1 : current);
            }
            else if (io.KeyCtrl && points.Length > 0 && OnPlane(points[^1].Y) is { } added)
            {
                SetPoints(component, [.. points, added]);
                Select(component, points.Length);
            }
            else if (hover >= 0)
            {
                Select(component, hover);
                BeginDrag(component, owner, points, hover);
                dragPlaneY = points[hover].Y;
                dragMouseStart = mouse;
                dragStartY = points[hover].Y;
            }
            else
                Select(component, -1);
        }
        if (dragPoints != null && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            FinishDrag();
        else if (dragPoints != null && dragged >= 0 && !gizmoDragging && ReferenceEquals(dragComponent, component))
        {
            var before = dragPoints[dragged];
            if (io.KeyShift)
            {
                // Vertical: screen pixels to height, scaled by the point's distance from the camera.
                var unit = Project(before, out var a) && Project(before + float3.UnitY, out var b) ? MathF.Max(1, float2.Distance(a, b)) : 20;
                dragPoints[dragged] = before with { Y = dragStartY + (dragMouseStart.Y - mouse.Y) / unit };
            }
            else
            {
                dragMouseStart = mouse;
                dragStartY = before.Y;
                if (OnPlane(dragPlaneY) is { } moved) dragPoints[dragged] = new(moved.X, dragPlaneY, moved.Z);
            }
            if (dragPoints[dragged] != before) Preview(owner, road);
            if (!io.KeyShift) dragPlaneY = dragPoints[dragged].Y;
        }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        foreach (var (from, to) in Curve(road, points))
            if (Project(from, out var a) && Project(to, out var b))
                draw.AddLine(a, b, new ImColor8(255, 200, 60), 2);
        for (var i = 0; i < points.Length; i++)
        {
            if (!Project(points[i], out var screen)) continue;
            var color = i == dragged || i == current ? new ImColor8(255, 230, 60) : i == hover ? new ImColor8(255, 255, 255) : new ImColor8(90, 200, 255);
            draw.AddCircleFilled(screen, i == hover || i == dragged || i == current ? 6 : 4.5f, color);
        }
        draw.PopClipRect();
        return true;
    }

    /// <summary>Shows the dragged points' mesh live; falls back to a scene reload on release if the viewport cannot.</summary>
    private void Preview(AssetNode owner, Road road)
    {
        if (!dragPreviewed || dragPoints == null) return;
        road.Points = dragPoints;
        var mesh = RoadMesh.Build(road, RoadGeometryProvider.RoadWorld(owner));
        dragPreviewed = mesh.Vertices.Length > 0 && context.PreviewGeometry(owner, mesh.Vertices, mesh.Indices, null);
    }

    /// <summary>The road's centre line as local-space line segments.</summary>
    private static IEnumerable<(float3 From, float3 To)> Curve(Road road, float3[] points)
    {
        var closed = road.Closed && points.Length > 2;
        var centre = RoadMesh.Sample(points, closed, road.SegmentLength);
        for (var i = 0; i + 1 < centre.Length; i++)
            yield return (centre[i], centre[i + 1]);
        if (closed && centre.Length > 2)
            yield return (centre[^1], centre[0]);
    }

    private static float3 Unproject(float3 ndc, float4x4 inverseViewProjection)
    {
        var p = float4.Transform(new float4(ndc, 1), inverseViewProjection);
        return new float3(p.X, p.Y, p.Z) / p.W;
    }

    public void DrawOutline(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (context.Playing() || ActiveRoad(owner) is not { } component || editing) return;
        var matrix = reflect * SceneDocument.World(owner) * reflect * view * projection;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        var road = Read(component);
        foreach (var (from, to) in Curve(road, road.Points))
            if (Project(from, out var a) && Project(to, out var b))
                draw.AddLine(a, b, new ImColor8(255, 200, 60), 2);
        draw.PopClipRect();
        bool Project(float3 point, out float2 screen)
        {
            var clip = float4.Transform(new float4(point, 1), matrix);
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f && clip.Z >= -clip.W && clip.Z <= clip.W;
        }
    }
}
