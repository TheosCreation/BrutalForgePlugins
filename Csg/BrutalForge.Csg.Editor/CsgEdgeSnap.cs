using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal sealed class CsgEdgeSnap(EditorSceneToolContext context)
{
    private readonly record struct Edge(float3 A, float3 B);
    private AssetNode? mover;
    private Edge? source;
    private float4x4 sourceWorld;
    private string? feedback;
    private int captureFrame = -1;

    internal bool Active => mover != null;
    internal bool CapturesMouse => captureFrame == ImGui.GetFrameCount();

    internal void Start(AssetNode entity)
    {
        mover = entity;
        source = null;
        feedback = null;
        context.ClearBoundsSelection();
    }

    internal void Reset()
    {
        mover = null;
        source = null;
        feedback = null;
    }

    internal static bool CanStart(AssetNode entity) => entity.Child("rect-transform") == null
        && entity.Ancestors("entity").All(node => node.Property("prefabPath") == null)
        && entity.AncestorsAndSelf("entity").All(node => (bool?)node.Property("active") != false)
        && entity.Children("component").Any(component => CsgBrushGizmos.Supported(component)
            && (bool?)component.Property("enabled") != false && CsgMeshEditor.Load(component).Operation == CsgOperation.Add)
        && !(entity.Parent?.Name == "prefab");

    internal void Draw(float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (mover is not { } moving)
            return;
        if (!moving.Ancestors().Contains(context.Scene().Root) || !context.Selection().Contains(moving))
        {
            Reset();
            return;
        }
        var world = CsgSceneSolid.BrushWorld(moving);
        if (source != null && world != sourceWorld)
            source = null;

        var mouse = ImGui.GetIO().MousePos;
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(origin, origin + size)
            && !ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.IsMouseDown(ImGuiMouseButton.Middle);
        if (hovered && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            Reset();
            return;
        }

        var viewProjection = view * projection;
        var candidate = hovered ? Pick(moving, view, projection, origin, size, mouse, source == null) : null;
        var compatible = source == null || candidate is { } target && TryTranslation(source.Value.A, source.Value.B, target.A, target.B, out _);
        if (hovered)
        {
            captureFrame = ImGui.GetFrameCount();
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && candidate is { } clicked)
            {
                feedback = null;
                if (source is not { } start)
                {
                    source = clicked;
                    sourceWorld = world;
                }
                else if (!TryTranslation(start.A, start.B, clicked.A, clicked.B, out var offset))
                    feedback = "Pick a parallel target edge.";
                else if (TryMove(moving, offset))
                {
                    Reset();
                    return;
                }
                else
                    feedback = "The object has a singular parent transform.";
            }
        }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        if (source is { } selected)
            DrawEdge(selected, new ImColor8(50, 190, 255));
        if (candidate is { } edge)
            DrawEdge(edge, compatible ? new ImColor8(110, 235, 150) : new ImColor8(255, 145, 85));
        var hint = feedback ?? (source == null ? "Pick an edge on the selected brush. Esc cancels." : "Pick a parallel edge on another brush. Esc cancels.");
        var label = origin + new float2(12, Math.Max(8, size.Y - 38));
        draw.AddRectFilled(label, label + ImGui.CalcTextSize(U8.Get(hint)) + new float2(16, 12), new ImColor8(24, 28, 34, 240), 4);
        draw.AddText(label + new float2(8, 6), new ImColor8(240, 245, 250), U8.Get(hint));
        draw.PopClipRect();

        void DrawEdge(Edge edge, ImColor8 color)
        {
            if (Project(edge.A, viewProjection, origin, size, out var a) && Project(edge.B, viewProjection, origin, size, out var b))
                draw.AddLine(a, b, color, 3);
        }
    }

    private Edge? Pick(AssetNode moving, float4x4 view, float4x4 projection, float2 origin, float2 size, float2 mouse, bool pickingSource)
    {
        var (rayOrigin, direction) = CsgFacePicking.Ray(view, projection, origin, size, mouse);
        var hit = CsgFacePicking.Pick(context.Scene(), rayOrigin, direction);
        if (hit == null || (hit.Entity == moving) != pickingSource
            || !pickingSource && hit.Entity.Ancestors("entity").Contains(moving))
            return null;

        var matrix = view * projection;
        var best = 12f * 12f;
        Edge? edge = null;
        for (var index = 0; index < hit.Outline.Length; index++)
        {
            var a = hit.Outline[index];
            var b = hit.Outline[(index + 1) % hit.Outline.Length];
            if (!Project(a, matrix, origin, size, out var screenA) || !Project(b, matrix, origin, size, out var screenB))
                continue;
            var line = screenB - screenA;
            var length = line.LengthSquared();
            if (length < 1)
                continue;
            var fraction = Math.Clamp(float2.Dot(mouse - screenA, line) / length, 0, 1);
            var distance = (mouse - (screenA + line * fraction)).LengthSquared();
            if (distance < best)
            {
                best = distance;
                edge = new(a, b);
            }
        }
        return edge;
    }

    private static bool Project(float3 point, float4x4 matrix, float2 origin, float2 size, out float2 screen)
    {
        var clip = float4.Transform(new float4(point, 1), matrix);
        if (clip.W <= .0001f || clip.Z < -clip.W || clip.Z > clip.W)
        {
            screen = default;
            return false;
        }
        screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
        return true;
    }

    private bool TryMove(AssetNode entity, float3 renderOffset)
    {
        var parent = entity.Parent;
        var inverseParent = float4x4.Identity;
        if (parent?.Name == "entity" && !float4x4.Invert(SceneDocument.World(parent), out inverseParent))
            return false;

        // BrushWorld mirrors the Z axis of legacy level and imported prefab transforms.
        var transform = entity.Child("transform");
        var root = context.Scene().Root;
        if ((bool?)transform?.Property("native") != true && (root.Name == "level" || root.Name == "prefab" && transform?.Property("world") != null))
            renderOffset.Z = -renderOffset.Z;
        var previous = SceneObjects.LocalPosition(entity);
        var position = previous + float3.TransformNormal(renderOffset, inverseParent);
        if (!float.IsFinite(position.LengthSquared()))
            return false;
        if (position != previous)
        {
            context.Change(() => entity.Transform.Position = position, false);
            context.RefreshViewport();
        }
        return true;
    }

    internal static bool TryTranslation(float3 a, float3 b, float3 c, float3 d, out float3 offset)
    {
        var sourceAxis = b - a;
        var targetAxis = d - c;
        var sourceLength = sourceAxis.LengthSquared();
        var targetLength = targetAxis.LengthSquared();
        offset = default;
        if (sourceLength < 1e-12f || targetLength < 1e-12f
            || !(float3.Cross(sourceAxis, targetAxis).LengthSquared() <= sourceLength * targetLength * 1e-8f))
            return false;
        offset = (c - a) + (targetAxis - sourceAxis) * .5f;
        return float.IsFinite(offset.LengthSquared());
    }
}
