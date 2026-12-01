using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal sealed class CsgGeneratorHandles(EditorSceneToolContext context)
{
    private const string PathField = "generatorPath", ProfileField = "generatorProfile";
    private sealed record Handle(string Label, float3 Point, string Field, int Index, Action<float3> Move);
    private AssetNode? target;
    private CsgBrush? draft;
    private CsgEditableMesh? wire;
    private int selected = -1;
    private int captureFrame = -1;
    private float4x4 model;
    private string error = "";

    public bool Active(AssetNode component) => target == component;
    public bool CapturesMouse => captureFrame == ImGui.GetFrameCount();
    public void Reset()
    {
        target = null;
        draft = null;
        wire = null;
        selected = -1;
        error = "";
    }

    public void Inspector(AssetNode component)
    {
        var brush = CsgMeshEditor.Load(component);
        if (brush.Shape is not (CsgBrushShape.Stairs or CsgBrushShape.Pillar or CsgBrushShape.Roof or CsgBrushShape.Trim or CsgBrushShape.FloorPlan))
            return;
        var active = Active(component);
        if (ImGui.Button(active ? "Stop Editing Shape"u8 : "Edit Shape in Scene"u8))
        {
            Reset();
            if (!active) target = component;
        }
        if (!Active(component)) return;
        ImGui.TextWrapped("Click a shape point, then move it with the gizmo. Escape cancels a drag."u8);
        if (brush.Shape == CsgBrushShape.Roof)
        {
            if (ImGui.Button(brush.RoofWing.Z == 0 ? "Add Roof Wing"u8 : "Remove Roof Wing"u8))
            {
                brush.RoofWing = brush.RoofWing.Z == 0 ? new(0, .45f, 1) : default;
                Commit(component, brush, "roofWing");
                selected = -1;
            }
        }
        var handles = Handles(brush);
        if (selected >= 0 && selected < handles.Count)
        {
            var handle = handles[selected];
            ImGui.Text(U8.Get(handle.Label));
            EditPoints(component, brush, handle);
        }
        if (brush.GeneratorProfile.Length > 0 && ImGui.Button("Reset Profile"u8))
        {
            brush.GeneratorProfile = [];
            Commit(component, brush, ProfileField);
            selected = -1;
        }
        if (brush.GeneratorPath.Length > 0 && ImGui.Button("Reset Path"u8))
        {
            brush.GeneratorPath = [];
            Commit(component, brush, PathField);
            selected = -1;
        }
        if (error.Length > 0) ImGui.TextWrapped(U8.Get(error));
    }

    private void EditPoints(AssetNode component, CsgBrush brush, Handle handle)
    {
        var size = float3.Max(brush.Size, new(.0005f));
        var field = handle.Field;
        var points = field == PathField ? CsgGeneratorGeometry.Path(brush) : field != ProfileField ? [] : brush.Shape switch
        {
            CsgBrushShape.Pillar => CsgGeneratorGeometry.PillarProfile(brush, size).Select(p => new float3(p.X, p.Y / size.Y, 0)).ToArray(),
            CsgBrushShape.Trim => CsgGeneratorGeometry.TrimProfile(brush),
            _ => CsgGeneratorGeometry.RoofProfile(brush)
        };
        if (points.Length == 0) return;
        var loop = brush.Shape == CsgBrushShape.Trim && (field == ProfileField || brush.ClosedPath) || brush.Shape == CsgBrushShape.FloorPlan;
        var index = handle.Index;
        var minimum = field == PathField && !loop || brush.Shape == CsgBrushShape.Pillar ? 2 : 3;
        if (points.Length < 64 && (loop || index < points.Length - 1) && ImGui.Button("Insert Point After"u8))
        {
            var list = points.ToList();
            var point = (points[index] + points[(index + 1) % points.Length]) * .5f;
            list.Insert(index + 1, point);
            Set([.. list]);
        }
        if (points.Length > minimum && (loop || index > 0 && index < points.Length - 1) && ImGui.Button("Remove Point"u8))
            Set(points.Where((_, i) => i != index).ToArray());

        void Set(float3[] edited)
        {
            if (field == PathField) brush.GeneratorPath = edited;
            else brush.GeneratorProfile = edited;
            if (Commit(component, brush, field)) selected = -1;
        }
    }

    public bool Draw(AssetNode owner, AssetNode component, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (!Active(component)) return false;
        var brush = draft ?? CsgMeshEditor.Load(component);
        var handles = Handles(brush);
        if (handles.Count == 0)
        {
            Reset();
            return false;
        }
        var world = float4x4.CreateTranslation(brush.Center) * CsgSceneSolid.BrushWorld(owner);
        if (!float4x4.Invert(world, out var inverse)) return false;
        var matrix = world * view * projection;
        var io = ImGui.GetIO();
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem)
            && ImGui.IsMouseHoveringRect(origin, origin + size) && !io.MouseDown[1];
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        if (draft != null && wire != null)
            CsgMeshEditor.DrawWire(wire, matrix, origin, size, new ImColor8(255, 185, 75));
        var nearest = -1;
        var distance = 100f;
        for (var i = 0; i < handles.Count; i++)
        {
            var clip = float4.Transform(new float4(handles[i].Point, 1), matrix);
            if (clip.W <= .04f || MathF.Abs(clip.Z) > clip.W) continue;
            var at = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            var squared = float2.DistanceSquared(io.MousePos, at);
            if (hovered && squared < distance) { distance = squared; nearest = i; }
            draw.AddCircleFilled(at, i == selected ? 6 : 4, i == selected ? new ImColor8(255, 185, 75) : new ImColor8(90, 220, 255));
            if (i == selected) draw.AddText(at + new float2(8, -10), new ImColor8(255, 235, 200), U8.Get(handles[i].Label));
        }
        draw.PopClipRect();
        if (nearest >= 0 || draft != null) captureFrame = ImGui.GetFrameCount();
        if (draft != null && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            draft = null;
            wire = null;
            selected = -1;
            return true;
        }

        if (selected >= 0 && selected < handles.Count)
        {
            var handle = handles[selected];
            if (draft == null) model = float4x4.CreateTranslation(float3.Transform(handle.Point, world));
            var snap = SceneTransformTools.SnapEnabled(context.SnapEnabled(), io.KeyShift);
            if (SceneGizmo.Draw(origin, size, view, projection, ref model, 7, false, snap, context.SnapStep()))
            {
                handle.Move(float3.Transform(new float3(model.M41, model.M42, model.M43), inverse));
                draft = brush;
                wire = brush.Shape == CsgBrushShape.Roof
                    ? CsgGeneratorGeometry.Roof(brush, float3.Max(brush.Size, new(.0005f)), preview: true)
                    : brush.EditableMesh();
            }
            if (draft != null && !SceneGizmo.bf_gizmo_using() && !io.MouseDown[0])
            {
                Commit(component, draft, handle.Field);
                draft = null;
                wire = null;
            }
        }
        if (nearest >= 0 && !SceneGizmo.bf_gizmo_over() && !SceneGizmo.bf_gizmo_using()
            && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            selected = nearest;
        return true;
    }

    private bool Commit(AssetNode component, CsgBrush brush, string field)
    {
        if (!CsgMeshConversion.IsSolid(brush.EditableMesh()))
        {
            error = "This edit would collapse or cross the shape. Move the points further apart.";
            return false;
        }
        error = "";
        var data = BuiltinComponents.Create(brush).Children().First(c => (string?)c.Property("name") == field);
        context.Change(() =>
        {
            if (component.Children().FirstOrDefault(c => (string?)c.Property("name") == field) is { } old)
                old.ReplaceWith(new AssetNode(data));
            else
                component.Add(new AssetNode(data));
        }, false);
        return true;
    }

    private static List<Handle> Handles(CsgBrush brush)
    {
        var size = float3.Max(brush.Size, new(.0005f));
        var handles = new List<Handle>();
        switch (brush.Shape)
        {
            case CsgBrushShape.Stairs:
                handles.Add(new("Stair bend", new(CsgGeneratorGeometry.StairBend(size, brush.StairBend) * size.Z, 0, 0), "stairBend", 0,
                    p => brush.StairBend = CsgGeneratorGeometry.StairBend(size, p.X / size.Z)));
                break;
            case CsgBrushShape.Pillar:
            {
                var rings = CsgGeneratorGeometry.PillarProfile(brush, size).Select(p => new float3(p.X, p.Y / size.Y, 0)).ToArray();
                for (var i = 0; i < rings.Length; i++)
                {
                    var j = i;
                    var label = rings[i].Y < -.5f ? "Base ring" : rings[i].Y > .5f ? "Capital ring" : "Shaft ring";
                    handles.Add(new(label, new(rings[i].X * size.X, rings[i].Y * size.Y, 0), ProfileField, i, p =>
                    {
                        var y = j == 0 || j == rings.Length - 1 ? rings[j].Y
                            : Math.Clamp(p.Y / size.Y, rings[j - 1].Y + .0001f, Math.Max(rings[j - 1].Y + .0001f, rings[j + 1].Y - .0001f));
                        rings[j] = new(Math.Clamp(p.X / size.X, .05f, 4), y, 0);
                        brush.GeneratorProfile = rings;
                    }));
                }
                break;
            }
            case CsgBrushShape.Trim or CsgBrushShape.FloorPlan:
            {
                var path = CsgGeneratorGeometry.Path(brush).ToArray();
                var positions = path.Select(p => p * size).ToArray();
                for (var i = 0; i < path.Length; i++)
                {
                    var j = i;
                    handles.Add(new(brush.Shape == CsgBrushShape.Trim ? "Trim path" : "Wall corner", positions[i], PathField, i, p =>
                    {
                        if (brush.Shape == CsgBrushShape.FloorPlan) p.Y = 0;
                        path[j] = p / size;
                        brush.GeneratorPath = path;
                    }));
                }
                if (brush.Shape != CsgBrushShape.Trim) break;
                var right = CsgGeneratorGeometry.SweepOffset(positions, 0, brush.ClosedPath)
                    * CsgGeneratorGeometry.SweepHalfWidth(brush, positions);
                var length = right.LengthSquared();
                if (length < 1e-12f) break;
                var profile = CsgGeneratorGeometry.TrimProfile(brush).ToArray();
                for (var i = 0; i < profile.Length; i++)
                {
                    var j = i;
                    handles.Add(new("Trim profile", positions[0] + right * profile[i].X + float3.UnitY * (profile[i].Y * size.Y),
                        ProfileField, i, p =>
                        {
                            p -= positions[0];
                            profile[j] = new(Math.Clamp(float3.Dot(p, right) / length, -2, 2), Math.Clamp(p.Y / size.Y, -3, 3), 0);
                            brush.GeneratorProfile = profile;
                        }));
                }
                break;
            }
            case CsgBrushShape.Roof:
            {
                var alongX = size.X >= size.Z;
                var (length, span) = alongX ? (size.X, size.Z) : (size.Z, size.X);
                float3 At(float a, float y, float b) => alongX ? new(a, y, b) : new(b, y, a);
                var profile = CsgGeneratorGeometry.RoofProfile(brush).ToArray();
                for (var i = 0; i < profile.Length; i++)
                {
                    var j = i;
                    var a = brush.RoofStyle == CsgRoofStyle.Hip
                        ? -length * (1 - Math.Min(.999f, span / length) * (profile[i].Y + 1) * .5f) : -length;
                    handles.Add(new(i == 0 || i == profile.Length - 1 ? "Eave" : "Roof profile",
                        At(a, profile[i].Y * size.Y, profile[i].X * span), ProfileField, i, p =>
                        {
                            var lo = j == 0 ? -4 : profile[j - 1].X + .001f;
                            var hi = j == profile.Length - 1 ? 4 : Math.Max(lo, profile[j + 1].X - .001f);
                            profile[j] = new(Math.Clamp((alongX ? p.Z : p.X) / span, lo, hi), Math.Clamp(p.Y / size.Y, -1, 1), 0);
                            brush.GeneratorProfile = profile;
                        }));
                }
                if (brush.RoofWing.Z != 0)
                {
                    var wing = brush.RoofWing;
                    var available = length * (1 - Math.Clamp(wing.Y, .1f, .85f));
                    var end = MathF.CopySign(span * (1 + MathF.Abs(wing.Z)), wing.Z);
                    handles.Add(new("Wing end", At(wing.X * available, -size.Y, end), "roofWing", 0, p =>
                    {
                        var across = (alongX ? p.Z : p.X) / span;
                        brush.RoofWing = new(Math.Clamp((alongX ? p.X : p.Z) / available, -.95f, .95f), wing.Y,
                            MathF.CopySign(Math.Clamp(MathF.Abs(across) - 1, .05f, 4), across));
                    }));
                    handles.Add(new("Wing width", At(wing.X * available + wing.Y * length, -size.Y, end), "roofWing", 1, p =>
                    {
                        var edge = (alongX ? p.X : p.Z) / length;
                        brush.RoofWing = new(wing.X, Math.Clamp((edge - wing.X) / (1 - wing.X), .1f, .85f), wing.Z);
                    }));
                }
                break;
            }
        }
        return handles;
    }
}
