using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Csg;

internal sealed class PrefabArrayTool(EditorSceneToolContext context) : IEditorSceneTool
{
    private AssetNode? target;
    private PrefabArray? draft;
    private int selected = -1, captureFrame = -1;
    private bool moving;
    private float4x4 model;
    private string error = "";

    public bool Supports(AssetNode component) => (string?)component.Property("type") == "Engine.PrefabArray";
    public bool HidesField(AssetNode component, string name) => Supports(component);
    public bool CapturesMouse() => captureFrame == ImGui.GetFrameCount();
    public void Reset()
    {
        target = null;
        draft = null;
        moving = false;
        selected = -1;
        error = "";
    }

    private static PrefabArray Read(AssetNode component) =>
        (PrefabArray)ComponentDocument.Load(typeof(PrefabArray), component, allowMissingAssetReferences: true);
    private static AssetNode? Field(AssetNode component, string name) =>
        component.Children().FirstOrDefault(c => (string?)c.Property("name") == name);
    private static string Source(AssetNode component) => (string?)Field(component, "prefab")?.Property("ref") ?? "";

    public void Inspector(AssetNode component)
    {
        var source = Source(component);
        context.AssetReference(source, "Engine.GameObject", id => Apply(component, Read(component), id));
        var active = target == component;
        if (ImGui.Button(active ? "Stop Editing Array Path"u8 : "Edit Array Path in Scene"u8))
        {
            Reset();
            if (!active) target = component;
        }
        var array = target == component && draft != null ? draft : Read(component);
        if (ImGui.DragFloat("Spacing"u8, ref array.Spacing, .05f, .01f, 10000))
        {
            target = component;
            draft = array;
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) { Apply(component, array, source); draft = null; }
        if (ImGui.DragFloat("Offset"u8, ref array.Offset, .05f, 0, 10000))
        {
            target = component;
            draft = array;
        }
        if (ImGui.IsItemDeactivatedAfterEdit()) { Apply(component, array, source); draft = null; }
        if (ImGui.Checkbox("Fit spacing"u8, ref array.FitSpacing)) Apply(component, array, source);
        if (ImGui.Checkbox("Align to path"u8, ref array.Align)) Apply(component, array, source);
        ImGui.BeginDisabled(array.Points.Length < 3);
        if (ImGui.Checkbox("Closed"u8, ref array.Closed)) Apply(component, array, source);
        ImGui.EndDisabled();
        ImGui.Text(U8.Get($"{array.Placements().Length} placements (max 512)"));
        if (target == component)
        {
            ImGui.TextWrapped("Select a point in the scene. Move it with the gizmo or insert another point after it."u8);
            var i = selected >= 0 && selected < array.Points.Length ? selected : array.Points.Length - 1;
            if (array.Points.Length < 64 && i >= 0 && ImGui.Button("Insert Point"u8))
            {
                var points = array.Points.ToList();
                var next = i + 1 < points.Count ? points[i + 1] : array.Closed ? points[0]
                    : points[i] + (i > 0 ? points[i] - points[i - 1] : float3.UnitX);
                points.Insert(i + 1, (points[i] + next) * .5f);
                array.Points = [.. points];
                if (Apply(component, array, source)) selected = i + 1;
            }
            if (selected >= 0 && selected < array.Points.Length && array.Points.Length > (array.Closed ? 3 : 2)
                && ImGui.Button("Remove Point"u8))
            {
                array.Points = array.Points.Where((_, index) => index != selected).ToArray();
                if (Apply(component, array, source)) selected = -1;
            }
        }
        if (error.Length > 0) ImGui.TextWrapped(U8.Get(error));
    }

    public bool DrawGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (target?.Parent != owner || context.Playing()) return false;
        var component = target;
        var array = draft ?? Read(component);
        var world = CsgSceneSolid.BrushWorld(owner);
        if (!float4x4.Invert(world, out var inverse)) return false;
        var matrix = world * view * projection;
        var draw = ImGui.GetWindowDrawList();
        var io = ImGui.GetIO();
        var nearest = -1;
        var best = 100f;
        var hover = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && ImGui.IsMouseHoveringRect(origin, origin + size) && !io.MouseDown[1];
        draw.PushClipRect(origin, origin + size, true);
        foreach (var (point, _) in array.Placements())
            if (Project(point, out var screen))
                draw.AddCircleFilled(screen, 2, new ImColor8(255, 190, 90));
        for (var i = 0; i < array.Points.Length; i++)
        {
            if (!Project(array.Points[i], out var at)) continue;
            if ((i + 1 < array.Points.Length || array.Closed)
                && Project(array.Points[(i + 1) % array.Points.Length], out var next))
                draw.AddLine(at, next, new ImColor8(90, 220, 255));
            draw.AddCircleFilled(at, selected == i ? 6 : 4, new ImColor8(90, 220, 255));
            var distance = float2.DistanceSquared(at, io.MousePos);
            if (hover && distance < best) { best = distance; nearest = i; }
        }
        draw.PopClipRect();
        if (nearest >= 0 || moving) captureFrame = ImGui.GetFrameCount();
        if (moving && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            moving = false;
            draft = null;
            selected = -1;
            return true;
        }
        if (selected >= 0 && selected < array.Points.Length)
        {
            if (!moving) model = float4x4.CreateTranslation(float3.Transform(array.Points[selected], world));
            var snap = SceneTransformTools.SnapEnabled(context.SnapEnabled(), io.KeyShift);
            if (SceneGizmo.Draw(origin, size, view, projection, ref model, 7, false, snap, context.SnapStep()))
            {
                array.Points[selected] = float3.Transform(new float3(model.M41, model.M42, model.M43), inverse);
                draft = array;
                moving = true;
            }
            if (moving && !SceneGizmo.bf_gizmo_using() && !io.MouseDown[0])
            {
                Apply(component, array, Source(component));
                draft = null;
                moving = false;
            }
        }
        if (nearest >= 0 && !SceneGizmo.bf_gizmo_over() && !SceneGizmo.bf_gizmo_using()
            && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            selected = nearest;
        return true;

        bool Project(float3 point, out float2 at)
        {
            var clip = float4.Transform(new float4(point, 1), matrix);
            at = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f && MathF.Abs(clip.Z) <= clip.W;
        }
    }

    private bool Apply(AssetNode component, PrefabArray array, string source)
    {
        try
        {
            var owner = component.Parent!;
            if (owner.Children("component").First(Supports) != component)
                throw new InvalidOperationException("Use one prefab array per object.");
            var placements = source.Length == 0 ? [] : array.Placements();
            var children = owner.Children("entity").Where(c => c.Property("csgArraySlot") != null).ToArray();
            var bySlot = children.Where(c => (string?)c.Property("csgArrayPrefab") == source)
                .ToLookup(c => (int)c.Property("csgArraySlot")!);
            Func<AssetNode>? create = null;
            var keep = new HashSet<AssetNode>();
            var instances = new AssetNode[placements.Length];
            for (var i = 0; i < instances.Length; i++)
            {
                var instance = bySlot[i].FirstOrDefault();
                if (instance == null)
                {
                    create ??= context.PreparePrefabInstances?.Invoke(source)
                        ?? throw new InvalidOperationException("This editor cannot place prefab instances.");
                    instance = create();
                    instance.SetProperty("csgArraySlot", i);
                    instance.SetProperty("csgArrayPrefab", source);
                }
                keep.Add(instances[i] = instance);
            }
            var fields = BuiltinComponents.Create(array);
            Field(fields, "prefab")!.SetProperty("ref", source);
            context.Change(() =>
            {
                component.ReplaceChildren(fields.Children().Select(c => new AssetNode(c)));
                for (var i = 0; i < instances.Length; i++)
                {
                    var instance = instances[i];
                    var (position, yaw) = placements[i];
                    var transform = instance.Transform;
                    if ((bool?)instance.Child("transform")?.Property("native") != true)
                    {
                        // Imported prefab transforms retain their authored handedness.
                        position.Z = -position.Z;
                        yaw = -yaw;
                    }
                    var previousYaw = (float?)instance.Property("csgArrayYaw") ?? 0;
                    var nextYaw = array.Align ? yaw : 0;
                    // Apply the heading delta so rotations authored on the prefab instance survive path edits.
                    if (nextYaw != previousYaw)
                        transform.Rotation = floatQuat.CreateFromAxisAngle(float3.UnitY, nextYaw - previousYaw) * transform.Rotation;
                    transform.Position = position;
                    instance.SetProperty("csgArrayYaw", nextYaw);
                    if (instance.Parent == null) owner.Add(instance);
                }
                foreach (var extra in children)
                    if (!keep.Contains(extra)) extra.Remove();
            }, false);
            error = "";
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException)
        {
            error = ex.Message;
            return false;
        }
    }

    public void DrawOutline(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size) { }
}
