using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Terrain;

/// <summary>
/// Sculpt and vertex-paint brushes for <see cref="Terrain"/>. LMB applies the brush, Ctrl inverts
/// (lower / erase paint), Shift smooths. Strokes edit a working heightfield and push the rebuilt mesh
/// straight to the viewport every changed frame; the scene document is written once, as one undo step,
/// on release. Viewports without live geometry previews fall back to a reload after the stroke.
/// </summary>
public sealed class TerrainSculptTool(EditorSceneToolContext context) : IEditorSceneTool
{
    private static readonly string[] modeNames = ["Raise", "Lower", "Smooth", "Flatten", "Paint"];
    private bool sculpting;
    private TerrainBrushMode mode = TerrainBrushMode.Raise;
    private float radius = 6, strength = 4, flattenHeight, hillHeight = 6, hillSize = 16, terraceStep = 1;
    private float3 paintColor = new(.45f, .6f, .25f);
    // Paint tab: vertex colour or material layers. Slot 0 is the terrain's own material, n is Layers[n - 1].
    private bool paintMaterial = true;
    private int paintSlot = 1;
    // Weight a material stroke settles at; below 1 the layer stays see-through over what is under it.
    private float paintOpacity = 1;
    private bool flattenFromClick = true;
    private int hillSeed = 1;
    private int captureFrame = -1;
    // Stroke state: a working copy is edited every frame and written to the document once, on release.
    private AssetNode? strokeComponent, strokeOwner;
    private TerrainHeightfield? stroke;
    private bool strokePending, strokePreviewed = true;
    // Set once the viewport accepts a live mesh; the brush wireframe is then redundant.
    private bool livePreview;
    // Render mesh kept for the stroke; each frame only the rows under the brush are rewritten and uploaded.
    private TerrainMesh? strokeMesh;
    private int strokeLayers;
    private float4x4 strokeWorld;
    private float strokeTextureScale;
    private bool strokeFlat, strokeWorldTexture;
    // The last stroke's mesh and the exact field values it wrote, so the next stroke can start without a rebuild.
    private TerrainMesh? keptMesh;
    private AssetNode? keptComponent;
    private string? keptHeights, keptColors, keptWeights;
    private int keptLayers;
    private float4x4 keptWorld;
    private float keptTextureScale;
    private bool keptFlat, keptWorldTexture;
    // Decoding the base64 heightfield is the expensive part of reading a terrain; reuse it until the fields change.
    private AssetNode? cachedComponent;
    private string? cachedHeights, cachedColors, cachedPaint, cachedWeights, cachedLayers, cachedResolution, cachedSize;
    private Terrain? cachedTerrain;
    private TerrainHeightfield? cachedField;

    public void Reset() => FinishStroke();
    public bool Supports(AssetNode component) => (string?)component.Property("type") == Terrain.TypeId;
    public bool HidesField(AssetNode component, string name) => name is "heights" or "colors" or "paint" or "weights" or "layers";
    public bool CapturesMouse() => captureFrame == ImGui.GetFrameCount();

    private static Terrain Read(AssetNode component) => (Terrain)ComponentDocument.Load(typeof(Terrain), component, allowMissingAssetReferences: true);

    private static string? Raw(AssetNode component, string name) => component.Children().FirstOrDefault(f => (string?)f.Property("name") == name)?.Value;
    private static string Layers(AssetNode component) => component.Children().FirstOrDefault(f => (string?)f.Property("name") == "layers")?.ToJson() ?? "";

    /// <summary>The decoded heightfield for the component, decoded again only when its data fields change.</summary>
    private TerrainHeightfield Field(AssetNode component, out Terrain terrain)
    {
        string? heights = Raw(component, "heights"), colors = Raw(component, "colors"), paint = Raw(component, "paint"), weights = Raw(component, "weights"),
            resolution = Raw(component, "resolution"), size = Raw(component, "size");
        var layers = Layers(component);
        if (cachedField == null || !ReferenceEquals(cachedComponent, component) || !ReferenceEquals(cachedHeights, heights) || !ReferenceEquals(cachedColors, colors)
            || !ReferenceEquals(cachedPaint, paint) || !ReferenceEquals(cachedWeights, weights) || cachedLayers != layers || cachedResolution != resolution || cachedSize != size)
        {
            cachedTerrain = Read(component);
            cachedField = TerrainHeightfield.From(cachedTerrain);
            (cachedComponent, cachedHeights, cachedColors, cachedPaint, cachedWeights, cachedLayers, cachedResolution, cachedSize) = (component, heights, colors, paint, weights, layers, resolution, size);
        }
        terrain = cachedTerrain!;
        return cachedField;
    }

    /// <summary>Rebuilds the render mesh and hands it to the viewport. False when the viewport needs a reload instead.</summary>
    private bool Preview(AssetNode owner, AssetNode component, TerrainHeightfield field)
    {
        Field(component, out var terrain);
        if (terrain.Resolution != field.Resolution) return false;
        var mesh = field.BuildMesh(TerrainGeometryProvider.TerrainWorld(owner), terrain.TextureScale, terrain.FlatShading, terrain.WorldTexture);
        if (terrain.Layers.Length > 0) mesh = field.PaintLayers(mesh, terrain.Layers.Length);
        return Send(owner, mesh, null);
    }

    /// <summary>Hands a mesh to the viewport: one surface, or one per material slot when the terrain has layers.</summary>
    private bool Send(AssetNode owner, TerrainMesh mesh, BrutalForge.Runtime.Rendering.MeshRange? range)
        => mesh.SlotIndices == null
            ? context.PreviewGeometry(owner, mesh.Vertices, mesh.Indices, range)
            : context.PreviewSurfaces(owner, mesh.ToSurfaces(_ => "", null), range);

    /// <summary>Uploads only the brushed chunks. The stroke's mesh starts as the terrain the viewport already shows.
    /// <paramref name="painted"/> is the sample rectangle a material stroke changed; otherwise samples under the brush moved.</summary>
    private bool PreviewStroke(float2 center, float localRadius, (int X0, int Z0, int X1, int Z1)? painted = null)
    {
        if (strokeMesh == null)
        {
            Field(strokeComponent!, out var terrain);
            if (terrain.Resolution != stroke!.Resolution) return false;
            strokeWorld = TerrainGeometryProvider.TerrainWorld(strokeOwner!);
            strokeTextureScale = terrain.TextureScale;
            strokeFlat = terrain.FlatShading;
            strokeWorldTexture = terrain.WorldTexture;
            strokeLayers = terrain.Layers.Length;
            // Reuse the previous stroke's mesh while the terrain still holds exactly what that stroke wrote.
            strokeMesh = keptMesh != null && ReferenceEquals(keptComponent, strokeComponent) && keptWorld == strokeWorld
                && keptTextureScale == strokeTextureScale && keptFlat == strokeFlat && keptWorldTexture == strokeWorldTexture && keptLayers == strokeLayers
                && ReferenceEquals(keptHeights, Raw(strokeComponent!, "heights")) && ReferenceEquals(keptColors, Raw(strokeComponent!, "colors"))
                && ReferenceEquals(keptWeights, Raw(strokeComponent!, "weights"))
                ? keptMesh : Build(stroke);
        }
        BrutalForge.Runtime.Rendering.MeshRange range;
        if (painted is var (px0, pz0, px1, pz1))
            range = stroke!.UpdatePaint(strokeMesh, px0, pz0, px1, pz1);
        else if (TerrainSculpt.BrushSamples(stroke!, center, localRadius) is var (x0, z0, x1, z1))
            range = stroke!.UpdateMesh(strokeMesh, strokeWorld, strokeTextureScale, strokeFlat, x0, z0, x1, z1, strokeWorldTexture);
        else
            return true;
        return Send(strokeOwner!, strokeMesh, range);

        TerrainMesh Build(TerrainHeightfield field)
        {
            var mesh = field.BuildMesh(strokeWorld, strokeTextureScale, strokeFlat, strokeWorldTexture);
            return strokeLayers > 0 ? field.PaintLayers(mesh, strokeLayers) : mesh;
        }
    }

    private static void Write(AssetNode component, TerrainHeightfield field)
    {
        Set("heights", field.EncodeHeights());
        Set("colors", field.EncodeColors());
        Set("weights", field.EncodeWeights());
        // Legacy per-cell paint now lives in the weights.
        Set("paint", "");
        void Set(string name, string value)
        {
            var node = component.Children().FirstOrDefault(f => (string?)f.Property("name") == name);
            if (node == null)
            {
                if (value.Length == 0) return;
                node = new AssetNode("property", new AssetProperty("name", name), new AssetProperty("type", "string"));
                component.Add(node);
            }
            if (node.Value != value) node.Value = value;
        }
    }

    private void Edit(AssetNode component, Action<TerrainHeightfield> edit)
    {
        var field = TerrainHeightfield.From(Read(component));
        edit(field);
        context.Change(() => Write(component, field), false);
        if (component.Parent is { } owner && Preview(owner, component, field))
            context.KeepViewport();
        else
            context.RefreshViewport();
    }

    public void Inspector(AssetNode component)
    {
        ImGui.Separator();
        if (ImGui.Button(sculpting ? "Stop Sculpting"u8 : "Sculpt / Paint"u8, new float2(-1, 0)))
        {
            sculpting = !sculpting;
            FinishStroke();
        }
        if (!sculpting)
            ImGui.TextWrapped("Enable sculpting, then drag LMB over the terrain in the Scene view. Ctrl inverts, Shift smooths. RMB still flies the camera."u8);
        for (var i = 0; i < modeNames.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (ImGui.RadioButton(U8.Get(modeNames[i]), (int)mode == i)) mode = (TerrainBrushMode)i;
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderFloat("##terrain-radius"u8, ref radius, .5f, 64, "Radius %.1f"u8);
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderFloat("##terrain-strength"u8, ref strength, .1f, 40, "Strength %.1f"u8);
        if (mode == TerrainBrushMode.Flatten)
        {
            ImGui.Checkbox("Use height under first click"u8, ref flattenFromClick);
            if (!flattenFromClick)
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.DragFloat("##terrain-flatten"u8, ref flattenHeight, .05f, -10000, 10000, "Height %.2f"u8);
            }
        }
        if (mode == TerrainBrushMode.Paint)
            PaintInspector(component);

        if (ImGui.CollapsingHeader("Generate"u8))
        {
            ImGui.SetNextItemWidth(120);
            ImGui.DragFloat("Hill height"u8, ref hillHeight, .1f, 0, 1000);
            ImGui.SetNextItemWidth(120);
            ImGui.DragFloat("Hill size"u8, ref hillSize, .1f, .5f, 1000);
            ImGui.SetNextItemWidth(120);
            ImGui.InputInt("Seed"u8, ref hillSeed);
            if (ImGui.Button("Add Hills"u8)) Edit(component, f => TerrainSculpt.AddHills(f, hillHeight, hillSize, hillSeed++));
            ImGui.SameLine();
            if (ImGui.Button("Flatten All"u8)) Edit(component, f => Array.Clear(f.Heights));
            ImGui.SameLine();
            if (ImGui.Button("Clear Paint"u8)) Edit(component, f => f.Colors = null);
            ImGui.SetNextItemWidth(120);
            ImGui.DragFloat("##terrace-step"u8, ref terraceStep, .05f, .05f, 100, "Step %.2f"u8);
            ImGui.SameLine();
            if (ImGui.Button("Terrace"u8)) Edit(component, f => TerrainSculpt.Terrace(f, terraceStep));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Rounds every height to the step for blocky, stepped hills."u8);
        }
    }

    /// <summary>
    /// Paint tab: vertex colour, or material layers. Slot 0 is the inspector's Material (every unpainted cell); Add appends
    /// an empty layer whose material is assigned with the usual inspector reference field.
    /// </summary>
    private void PaintInspector(AssetNode component)
    {
        if (ImGui.RadioButton("Materials"u8, paintMaterial)) paintMaterial = true;
        ImGui.SameLine();
        if (ImGui.RadioButton("Vertex colour"u8, !paintMaterial)) paintMaterial = false;
        if (!paintMaterial)
        {
            ImGui.ColorEdit3("Paint colour"u8, ref paintColor);
            return;
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderFloat("##terrain-opacity"u8, ref paintOpacity, 0, 1, "Opacity %.2f"u8);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Weight the stroke settles at: 0.5 leaves half of what is underneath showing. Strength sets how fast it gets there."u8);
        var items = LayerItems(component);
        paintSlot = Math.Clamp(paintSlot, 0, items.Count);
        if (ImGui.RadioButton("Base (Material field, unpainted cells)"u8, paintSlot == 0)) paintSlot = 0;
        var remove = -1;
        for (var i = 0; i < items.Count; i++)
        {
            ImGui.PushID(i);
            if (ImGui.RadioButton("##terrain-layer"u8, paintSlot == i + 1)) paintSlot = i + 1;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Paint with this layer"u8);
            ImGui.SameLine();
            ImGui.Text(U8.Get($"Layer {i + 1}"));
            ImGui.SameLine();
            var item = items[i];
            ImGui.SetNextItemWidth(-30);
            context.AssetReference((string?)item.Property("ref") ?? "", "Engine.Material", id =>
            {
                // A layer's material is a surface material: reload once so the viewport loads it.
                context.Change(() => item.SetProperty("ref", id), false);
                context.RefreshViewport();
            });
            ImGui.SameLine();
            if (ImGui.SmallButton("X"u8)) remove = i + 1;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove this layer; its cells return to the base material."u8);
            ImGui.PopID();
        }
        if (ImGui.Button("Add"u8, new float2(-1, 0)))
        {
            context.Change(() =>
            {
                LayersNode(component).Add(new AssetNode("item", new AssetProperty("assetType", "Engine.Material"), new AssetProperty("ref", ""), new AssetProperty("type", "ObjectReference")));
            }, false);
            context.RefreshViewport();
            paintSlot = items.Count + 1;
        }
        if (remove > 0) RemoveLayer(component, remove);
        ImGui.TextWrapped("Select a layer and drag on the terrain; edges blend with a soft falloff. Ctrl paints the base material back."u8);
    }

    private static List<AssetNode> LayerItems(AssetNode component)
        => component.Children().FirstOrDefault(c => (string?)c.Property("name") == "layers")?.Children("item").ToList() ?? [];

    /// <summary>The component's "layers" array property, created empty when the terrain has none yet.</summary>
    private static AssetNode LayersNode(AssetNode component)
    {
        if (component.Children().FirstOrDefault(c => (string?)c.Property("name") == "layers") is { } existing) return existing;
        var fresh = new AssetNode(BuiltinComponents.Create(new Terrain()).Children().First(c => (string?)c.Property("name") == "layers"));
        foreach (var item in fresh.Children("item").ToList()) item.Remove();
        component.Add(fresh);
        return fresh;
    }

    private void RemoveLayer(AssetNode component, int slot)
    {
        var field = TerrainHeightfield.From(Read(component));
        // The removed layer's weight returns to the base material; later layers shift down one slot.
        field.RemoveLayer(slot);
        context.Change(() =>
        {
            Write(component, field);
            LayerItems(component)[slot - 1].Remove();
        }, false);
        context.RefreshViewport();
        paintSlot = slot - 1;
    }

    private static AssetNode? ActiveTerrain(AssetNode owner)
        => owner.Children("component").FirstOrDefault(c => (string?)c.Property("type") == Terrain.TypeId && (bool?)c.Property("enabled") != false);

    private void FinishStroke()
    {
        if (stroke != null && strokeComponent != null && strokePending)
        {
            var target = strokeComponent; var data = stroke;
            context.Change(() => Write(target, data), false);
            context.EndGesture();
            // The viewport already shows the stroke; reload only when it could not preview it.
            if (strokePreviewed)
                context.KeepViewport();
            else
                context.RefreshViewport();
            if (strokePreviewed && strokeMesh != null)
                (keptMesh, keptComponent, keptHeights, keptColors, keptWeights, keptLayers, keptWorld, keptTextureScale, keptFlat, keptWorldTexture)
                    = (strokeMesh, target, Raw(target, "heights"), Raw(target, "colors"), Raw(target, "weights"), strokeLayers, strokeWorld, strokeTextureScale, strokeFlat, strokeWorldTexture);
        }
        stroke = null;
        strokeMesh = null;
        strokeComponent = strokeOwner = null;
        strokePending = false;
        strokePreviewed = true;
    }

    public bool DrawGizmo(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        var component = ActiveTerrain(owner);
        if (component == null || !sculpting || context.Playing())
        {
            if (stroke != null && ReferenceEquals(strokeComponent, component)) FinishStroke();
            return false;
        }
        var world = reflect * SceneDocument.World(owner) * reflect;
        if (!float4x4.Invert(world, out var inverse) || !float4x4.Invert(view * projection, out var inverseViewProjection))
            return false;
        var field = stroke != null && ReferenceEquals(strokeComponent, component) ? stroke : Field(component, out _);
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var inside = mouse.X >= origin.X && mouse.Y >= origin.Y && mouse.X <= origin.X + size.X && mouse.Y <= origin.Y + size.Y;
        // While LMB is held the scene view's camera button is the active item; keep brushing through it.
        var hovered = inside && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && !ImGui.IsMouseDown(ImGuiMouseButton.Right);
        var unitScale = MathF.Max(.0001f, float3.TransformNormal(float3.UnitX, world).Length());
        var localRadius = radius / unitScale;

        float3? hit = null;
        if (hovered)
        {
            var ndc = new float2((mouse.X - origin.X) / size.X * 2 - 1, 1 - (mouse.Y - origin.Y) / size.Y * 2);
            var near = Unproject(new float3(ndc.X, ndc.Y, -1), inverseViewProjection);
            var far = Unproject(new float3(ndc.X, ndc.Y, 1), inverseViewProjection);
            var localNear = float3.Transform(near, inverse);
            var localDirection = float3.Transform(far, inverse) - localNear;
            if (field.Raycast(localNear, localDirection, out var t)) hit = localNear + localDirection * t;
        }
        if (hovered) captureFrame = ImGui.GetFrameCount();

        if (hit is { } point && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && stroke == null)
        {
            stroke = TerrainHeightfield.From(Read(component));
            strokeComponent = component;
            strokeOwner = owner;
            field = stroke;
            if (flattenFromClick) flattenHeight = point.Y;
        }
        if (stroke != null && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            FinishStroke();
        else if (stroke != null && hit is { } at)
        {
            var activeMode = io.KeyShift ? TerrainBrushMode.Smooth
                : io.KeyCtrl && mode == TerrainBrushMode.Raise ? TerrainBrushMode.Lower
                : io.KeyCtrl && mode == TerrainBrushMode.Lower ? TerrainBrushMode.Raise
                : mode;
            var color = io.KeyCtrl && mode == TerrainBrushMode.Paint ? float3.One : paintColor;
            var rate = activeMode is TerrainBrushMode.Raise or TerrainBrushMode.Lower ? strength / unitScale : strength * .5f;
            if (activeMode == TerrainBrushMode.Paint && paintMaterial)
            {
                // Ctrl paints the base material back, at the same opacity.
                var layers = Math.Min(254, Read(component).Layers.Length);
                var slot = io.KeyCtrl ? 0 : Math.Clamp(paintSlot, 0, layers);
                if (TerrainSculpt.PaintLayer(stroke, new(at.X, at.Z), localRadius, slot, paintOpacity, rate * io.DeltaTime, layers) is { } samples)
                {
                    strokePending = true;
                    if (strokePreviewed)
                        livePreview = strokePreviewed = PreviewStroke(new(at.X, at.Z), localRadius, samples);
                }
            }
            else if (TerrainSculpt.Apply(stroke, activeMode, new(at.X, at.Z), localRadius, rate, io.DeltaTime, flattenHeight, color))
            {
                strokePending = true;
                // Live mesh every changed frame; no document writes until the stroke ends.
                if (strokePreviewed)
                    livePreview = strokePreviewed = PreviewStroke(new(at.X, at.Z), localRadius);
            }
        }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        var matrix = world * view * projection;
        bool Project(float3 local, out float2 screen)
        {
            var clip = float4.Transform(new float4(local, 1), matrix);
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f && clip.Z >= -clip.W && clip.Z <= clip.W;
        }
        if (hit is { } center)
        {
            // Wireframe feedback only where the viewport cannot show the sculpted mesh live.
            if (!livePreview)
            {
                var reach = localRadius * 1.6f;
                var lo = field.Grid(center.X - reach, center.Z - reach);
                var hi = field.Grid(center.X + reach, center.Z + reach);
                int x0 = Math.Max(0, (int)lo.X), z0 = Math.Max(0, (int)lo.Y);
                int x1 = Math.Min(field.Resolution, (int)MathF.Ceiling(hi.X)), z1 = Math.Min(field.Resolution, (int)MathF.Ceiling(hi.Y));
                var wire = new ImColor8(255, 255, 255, (byte)(stroke != null ? 140 : 60));
                for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    if (!Project(field.Local(x, z), out var a)) continue;
                    if (x < x1 && Project(field.Local(x + 1, z), out var b)) draw.AddLine(a, b, wire, 1);
                    if (z < z1 && Project(field.Local(x, z + 1), out var c)) draw.AddLine(a, c, wire, 1);
                }
            }
            var ring = mode == TerrainBrushMode.Paint && paintMaterial ? new ImColor8(90, 200, 255)
                : mode == TerrainBrushMode.Paint ? new ImColor8((byte)(paintColor.X * 255), (byte)(paintColor.Y * 255), (byte)(paintColor.Z * 255)) : new ImColor8(255, 210, 60);
            const int segments = 48;
            float2 previous = default; var previousVisible = false;
            for (var i = 0; i <= segments; i++)
            {
                var angle = i * MathF.Tau / segments;
                var x = center.X + MathF.Cos(angle) * localRadius; var z = center.Z + MathF.Sin(angle) * localRadius;
                var visible = Project(new float3(x, field.Inside(x, z) ? field.HeightAt(x, z) : center.Y, z), out var screen);
                if (visible && previousVisible) draw.AddLine(previous, screen, ring, 2);
                previous = screen; previousVisible = visible;
            }
        }
        draw.PopClipRect();
        return true;
    }

    private static float3 Unproject(float3 ndc, float4x4 inverseViewProjection)
    {
        var p = float4.Transform(new float4(ndc, 1), inverseViewProjection);
        return new float3(p.X, p.Y, p.Z) / p.W;
    }

    public void DrawOutline(AssetNode owner, float4x4 reflect, float4x4 view, float4x4 projection, float2 origin, float2 size)
    {
        if (context.Playing() || ActiveTerrain(owner) is not { } component) return;
        var field = stroke != null && ReferenceEquals(strokeComponent, component) ? stroke : Field(component, out _);
        var matrix = reflect * SceneDocument.World(owner) * reflect * view * projection;
        var draw = ImGui.GetWindowDrawList();
        var color = new ImColor8(120, 220, 120);
        draw.PushClipRect(origin, origin + size, true);
        // Perimeter following the surface edge.
        for (var i = 0; i < field.Resolution; i++)
        {
            Edge(i, 0, i + 1, 0); Edge(i, field.Resolution, i + 1, field.Resolution);
            Edge(0, i, 0, i + 1); Edge(field.Resolution, i, field.Resolution, i + 1);
        }
        draw.PopClipRect();
        void Edge(int ax, int az, int bx, int bz)
        {
            if (Project(field.Local(ax, az), out var a) && Project(field.Local(bx, bz), out var b)) draw.AddLine(a, b, color, 1.5f);
        }
        bool Project(float3 point, out float2 screen)
        {
            var clip = float4.Transform(new float4(point, 1), matrix);
            screen = origin + new float2((clip.X / clip.W + 1) * size.X * .5f, (1 - clip.Y / clip.W) * size.Y * .5f);
            return clip.W > .04f && clip.Z >= -clip.W && clip.Z <= clip.W;
        }
    }
}
