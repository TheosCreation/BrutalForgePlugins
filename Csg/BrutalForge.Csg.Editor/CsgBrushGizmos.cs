using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using Brutal.Numerics;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Geometry;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Editor;

internal readonly record struct CsgBrushValues(CsgBrushShape Shape,float3 Center,float3 Size,string Mesh="");

internal static class CsgBrushGizmos
{
    internal static bool Supported(AssetNode component)=>(string?)component.Property("type")=="Engine.CsgBrush";
    internal static CsgBrushValues Read(AssetNode component)
    {
        var brush=(CsgBrush)ComponentDocument.Load(typeof(CsgBrush),component,allowMissingAssetReferences:true);
        return new(brush.Shape,brush.Center,float3.Max(brush.Size,new(.0005f)),brush.Shape==CsgBrushShape.Mesh ? brush.EditableMesh().Encode() : "");
    }
    private static CsgEditableMesh Mesh(CsgBrushValues brush)=>CsgEditableMesh.Parse(brush.Mesh) ?? CsgEditableMesh.Box(brush.Size);
    internal static float3 HalfSize(CsgBrushValues brush)=>brush.Shape switch
    {
        CsgBrushShape.Sphere=>new(brush.Size.X),
        CsgBrushShape.Cylinder=>new(brush.Size.X,brush.Size.Y,brush.Size.X),
        CsgBrushShape.Mesh=>(Bounds(brush).Max-Bounds(brush).Min)*.5f,
        _=>brush.Size
    };
    internal static (float3 Min,float3 Max) Bounds(CsgBrushValues brush)
    {
        if (brush.Shape!=CsgBrushShape.Mesh) return (brush.Center-HalfSize(brush),brush.Center+HalfSize(brush));
        var (min,max)=Mesh(brush).Bounds();
        return (brush.Center+min,brush.Center+max);
    }
    /// <summary>Applies an entity-local transform to every vertex of a mesh brush; the brush center stays put.</summary>
    private static CsgBrushValues TransformMesh(CsgBrushValues brush,float4x4 delta)
    {
        var mesh=Mesh(brush);
        mesh.Transform(Enumerable.Range(0,mesh.Vertices.Count),float4x4.CreateTranslation(brush.Center)*delta*float4x4.CreateTranslation(-brush.Center));
        return brush with { Mesh=mesh.Encode() };
    }
    internal static CsgBrushValues Resize(CsgBrushValues brush,float4x4 delta)
    {
        if (brush.Shape==CsgBrushShape.Mesh) return TransformMesh(brush,delta);
        var half=HalfSize(brush);
        var resized=ColliderGizmos.Resize(brush.Shape==CsgBrushShape.Sphere ? "SphereCollider" : "BoxCollider",
            new(brush.Center,half*2,half.X,half.Y*2,1),delta);
        var size=brush.Shape==CsgBrushShape.Sphere ? new float3(resized.Radius) : resized.Size*.5f;
        if (brush.Shape==CsgBrushShape.Cylinder)
        {
            var radius=Math.Abs(size.X-half.X)>=Math.Abs(size.Z-half.Z) ? size.X : size.Z;
            size=new(radius,size.Y,radius);
        }
        var center=resized.Center;
        size=float3.Max(size,new(.0005f));
        for (var axis=0;axis<3;axis++)
        {
            if (Math.Abs(size[axis]-brush.Size[axis])<.00001f) size[axis]=brush.Size[axis];
            if (Math.Abs(center[axis]-brush.Center[axis])<.00001f) center[axis]=brush.Center[axis];
        }
        return brush with { Center=center,Size=size };
    }
    internal static CsgBrushValues Extend(CsgBrushValues brush,int axis,int sign,float distance)
    {
        if (brush.Shape==CsgBrushShape.Mesh)
        {
            var (min,max)=Bounds(brush);
            var extent=max[axis]-min[axis];
            if (extent<1e-6f) return brush;
            var factor=new float3(1); factor[axis]=Math.Max(.001f,extent+distance)/extent;
            var anchor=sign>0 ? min : max;
            return TransformMesh(brush,float4x4.CreateTranslation(-anchor)*float4x4.CreateScale(factor)*float4x4.CreateTranslation(anchor));
        }
        var half=HalfSize(brush);
        var delta=Math.Max(-half[axis]*2+.001f,distance);
        var center=brush.Center; center[axis]+=sign*delta*.5f;
        half[axis]+=delta*.5f;
        if (brush.Shape==CsgBrushShape.Sphere) half=new(half[axis]);
        else if (brush.Shape==CsgBrushShape.Cylinder && axis!=1) half.X=half.Z=half[axis];
        return brush with { Center=center,Size=half };
    }
    internal static void Write(AssetNode component,CsgBrushValues brush)
    {
        if (brush.Shape==CsgBrushShape.Mesh)
        {
            CsgMeshEditor.Write(component,Mesh(brush));
            return;
        }
        Set("center",brush.Center); Set("size",brush.Size);
        // Only geometry fields change; unresolved material references and component identities stay intact.
        void Set(string name,float3 value)
        {
            var field=component.Children().FirstOrDefault(f=>(string?)f.Property("name")==name);
            if (field==null)
            {
                field=new AssetNode("property",new AssetProperty("name",name),new AssetProperty("type","float3"));
                component.Add(field);
            }
            field.Value=SceneDocument.Text(value);
        }
    }
}

public sealed class CsgEditorTool : IEditorSceneTool
{
    private readonly EditorSceneToolContext context;
    private readonly CsgMeshEditor mesh;
    private readonly CsgEdgeSnap edgeSnap;
    private readonly CsgGeneratorHandles generator;
    /// <summary>The material browser this editor shares with the CSG menus (see "TrenchBroom parity" in Plugins/Csg/README.md).</summary>
    public CsgMaterialBrowser Materials { get; }
    public CsgEditorTool(EditorSceneToolContext context, CsgMaterialBrowser? materials = null)
    {
        this.context=context;
        mesh=new(context);
        edgeSnap=new(context);
        generator=new(context);
        Materials=materials ?? new();
        Materials.Attach(context);
        Materials.SelectedFaces=SelectedFaces;
    }
    internal CsgMeshEditor MeshEditor => mesh;
    public void Reset() { csgGizmoOwnerId=null; csgGizmoIndex=-1; csgGizmoStart=null; csgGizmoPreview=null; csgGizmoDragging=false; mesh.Reset(); edgeSnap.Reset(); generator.Reset(); }
    public bool Supports(AssetNode component) => CsgBrushGizmos.Supported(component);
    public bool CapturesMouse() => edgeSnap.CapturesMouse || mesh.CapturesMouse || Materials.CapturesMouse || generator.CapturesMouse;
    /// <summary>Element modes use 1/2/3 for vertex, edge and face; otherwise the number keys set the grid size.</summary>
    public bool UsesNumberKeys() => mesh.Mode!=CsgSelectMode.Object;
    public void DrawScene(float4x4 view,float4x4 projection,float2 origin,float2 size)
    {
        if (edgeSnap.Active) edgeSnap.Draw(view,projection,origin,size);
        else Materials.DrawScene(context,view,projection,origin,size);
    }

    internal bool CanSnapEdges => !context.Playing() && context.Selection() is [var entity] && CsgEdgeSnap.CanStart(entity);

    internal string? StartEdgeSnap()
    {
        if (context.Playing() || context.Selection() is not [var entity] || !CsgEdgeSnap.CanStart(entity))
            return "Select one active additive CSG object to move.";
        Materials.Paint=false;
        generator.Reset();
        mesh.SetMode(CsgSelectMode.Object);
        edgeSnap.Start(entity);
        return null;
    }

    internal string? UnionSelectedBrushes()
    {
        if (context.Playing()) return "Stop play mode to combine brushes.";
        var error=CsgBrushUnion.Combine(context.Scene(),context.Selection(),context.Change,context.Select);
        if (error==null)
        {
            Reset();
            context.RefreshViewport();
        }
        return error;
    }
    public void DrawWindows() => Materials.DrawWindow(context);
    /// <summary>The faces selected in face mode on the selected mesh brush, for the material browser.</summary>
    private (AssetNode Component,IReadOnlyCollection<int> Faces)? SelectedFaces()
    {
        if (mesh.Mode!=CsgSelectMode.Face || mesh.SelectedFaces.Count==0) return null;
        var owner=context.Selection().FirstOrDefault();
        return owner!=null && ActiveCsgBrush(owner) is { } component && CsgMeshEditor.IsMesh(component) ? (component,mesh.SelectedFaces.ToArray()) : null;
    }
    public bool HidesField(AssetNode component,string name) => name=="mesh" || CsgMeshEditor.IsMesh(component) && name is "size" or "stepCount"
        || name=="slopeLayer" && Field(component,"slopeCollider") is not "true";
    private static string? Field(AssetNode component,string name)=>component.Children().FirstOrDefault(f=>(string?)f.Property("name")==name)?.Value;
    private int transformTool { get => context.GetTransformTool(); set => context.SetTransformTool(value); }
    private void Change(Action edit,bool gesture=false) => context.Change(edit,gesture);
    private void Select(AssetNode? node) => context.Select(node);
    private string? csgGizmoOwnerId;
    private int csgGizmoIndex=-1;
    private bool csgGizmoDragging;
    private CsgBrushValues? csgGizmoStart;
    private CsgBrushValues? csgGizmoPreview;
    private float csgExtendDistance=1;
    private bool csgExtrude;

    public void Inspector(AssetNode component)
    {
        var owner=component.Ancestors("entity").First();
        GeneratorInspector(component);
        MeshInspector(owner,component);
        if (ImGui.Button("Edit Brush Faces (T)"u8))
        {
            generator.Reset();
            csgGizmoOwnerId=(string?)owner.Property("id");
            csgGizmoIndex=owner.Children("component").Where(CsgBrushGizmos.Supported).TakeWhile(c=>!ReferenceEquals(c,component)).Count();
            csgGizmoStart=null;
            context.ClearBoundsSelection();
            transformTool=1024;
            mesh.SetMode(CsgSelectMode.Object);
        }
        ImGui.TextWrapped("Drag a face to extend or shrink the brush. Opposite face stays fixed. Snap follows the scene grid; Shift bypasses snap."u8);
        if (ImGui.Button("Material Browser"u8)) Materials.Open=true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pick materials for brushes and faces, paint faces (P), create materials."u8);
        var values=CsgBrushGizmos.Read(component);
        if (values.Shape==CsgBrushShape.Stairs)
            ImGui.TextWrapped("Stairs rise along local +Z. Size controls half width, half total height, and half run. Step Count is clamped to 1-128."u8);
        var world=SceneDocument.World(owner);
        var worldScale=new float3(float3.TransformNormal(float3.UnitX,world).Length(),float3.TransformNormal(float3.UnitY,world).Length(),float3.TransformNormal(float3.UnitZ,world).Length());
        var dimensions=CsgBrushGizmos.HalfSize(values)*2*worldScale;
        ImGui.Text("Dimensions (world units)"u8);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##csg-dimensions"u8,ref dimensions,.05f,.001f,100000))
        {
            var target=dimensions/float3.Max(worldScale,new(.0001f));
            var factor=target/(CsgBrushGizmos.HalfSize(values)*2);
            var bounds=CsgBrushGizmos.Bounds(values);
            var pivot=(bounds.Min+bounds.Max)*.5f;
            var delta=float4x4.CreateTranslation(-pivot)*float4x4.CreateScale(factor)*float4x4.CreateTranslation(pivot);
            var resized=CsgBrushGizmos.Resize(values,delta);
            Change(()=>CsgBrushGizmos.Write(component,resized));
        }
        ImGui.SetNextItemWidth(130);
        ImGui.DragFloat("Extend distance"u8,ref csgExtendDistance,.05f,-1000,1000,"%.2f"u8);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("World units added at the chosen face. A negative distance shrinks that face."u8);
        var operation=(CsgBrush)ComponentDocument.Load(typeof(CsgBrush),component,allowMissingAssetReferences:true);
        var canExtrude=values.Shape==CsgBrushShape.Box && operation.Operation!=CsgOperation.Intersect;
        ImGui.BeginDisabled(!canExtrude);
        ImGui.Checkbox("Create adjoining brush"u8,ref csgExtrude);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Extend a box face by creating an adjoining brush with the same material and boolean operation. Requires positive distance."u8);
        ImGui.BeginDisabled(csgExtrude && canExtrude && csgExtendDistance<=0);
        foreach (var (label,axis,sign) in new[] { ("-X",0,-1),("+X",0,1),("-Y",1,-1),("+Y",1,1),("-Z",2,-1),("+Z",2,1) })
        {
            if (axis!=0 || sign!= -1) ImGui.SameLine();
            if (ImGui.Button(U8.Get(label)))
            {
                var scale=float3.TransformNormal(axis==0 ? float3.UnitX : axis==1 ? float3.UnitY : float3.UnitZ,world).Length();
                var distance=csgExtendDistance/Math.Max(.0001f,scale);
                if (csgExtrude && canExtrude) ExtrudeCsgBrush(component,axis,sign,distance);
                else
                {
                    var next=CsgBrushGizmos.Extend(CsgBrushGizmos.Read(component),axis,sign,distance);
                    Change(()=>CsgBrushGizmos.Write(component,next),false);
                }
            }
        }
        ImGui.EndDisabled();
    }

    internal void GeneratorInspector(AssetNode component)
    {
        generator.Inspector(component);
        if (!generator.Active(component)) return;
        var owner = component.Ancestors("entity").First();
        csgGizmoOwnerId = (string?)owner.Property("id");
        csgGizmoIndex = owner.Children("component").Where(CsgBrushGizmos.Supported).TakeWhile(c => c != component).Count();
        context.ClearBoundsSelection();
        mesh.SetMode(CsgSelectMode.Object);
    }
    private float3 selectionCenter;
    private bool selectionCenterActive;
    private void MeshInspector(AssetNode owner,AssetNode component)
    {
        ImGui.SeparatorText("Mesh Editing"u8);
        if (!CsgMeshEditor.IsMesh(component))
        {
            if (ImGui.Button("Convert to Editable Mesh (Tab)"u8))
            {
                mesh.Convert(component);
                mesh.SetMode(CsgSelectMode.Vertex,component);
                csgGizmoOwnerId=(string?)owner.Property("id");
                csgGizmoIndex=owner.Children("component").Where(CsgBrushGizmos.Supported).TakeWhile(c=>!ReferenceEquals(c,component)).Count();
            }
            ImGui.TextWrapped("Turns this primitive into vertices, edges and faces you can move, extrude, inset, subdivide and loop-cut."u8);
            ImGui.Separator();
            return;
        }
        var editable=CsgMeshEditor.Load(component).EditableMesh();
        foreach (var (label,mode) in new[] { ("Object (Tab)",CsgSelectMode.Object),("Vertex (1)",CsgSelectMode.Vertex),("Edge (2)",CsgSelectMode.Edge),("Face (3)",CsgSelectMode.Face) })
        {
            if (mode!=CsgSelectMode.Object) ImGui.SameLine();
            if (ImGui.RadioButton(U8.Get(label),mesh.Mode==mode))
            {
                csgGizmoOwnerId=(string?)owner.Property("id");
                csgGizmoIndex=owner.Children("component").Where(CsgBrushGizmos.Supported).TakeWhile(c=>!ReferenceEquals(c,component)).Count();
                mesh.SetMode(mode,component);
            }
        }
        ImGui.Text(U8.Get($"{editable.Vertices.Count} vertices, {editable.Edges().Count} edges, {editable.Faces.Count} faces"));
        if (!editable.IsClosed())
            ImGui.TextColored(new float4(1,.6f,.3f,1),"Mesh is open or has overlapping edges; booleans fall back to the slower solver."u8);
        if (mesh.Mode==CsgSelectMode.Object)
        {
            ImGui.TextWrapped("Press Tab (or pick a mode) to edit elements. W/E/R switch move/rotate/scale."u8);
            ImGui.Separator();
            return;
        }
        var selected=mesh.SelectionVertices(editable);
        ImGui.Text(U8.Get($"Selected: {mesh.SelectedVertices.Count} vertices, {mesh.SelectedEdges.Count} edges, {mesh.SelectedFaces.Count} faces"));
        if (selected.Count>0)
        {
            if (!selectionCenterActive) selectionCenter=CsgMeshEditor.Center(editable,selected);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.DragFloat3("##csg-selection-center"u8,ref selectionCenter,.01f)) mesh.MoveSelection(component,selectionCenter);
            selectionCenterActive=ImGui.IsItemActive();
            if (ImGui.IsItemDeactivatedAfterEdit()) context.EndGesture();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Selection center in brush-local units. Drag or type to move the selection."u8);
        }
        if (ImGui.Button("Select All (A)"u8)) mesh.SelectAll(editable);
        ImGui.SameLine();
        if (ImGui.Button("Clear (Alt+A)"u8)) mesh.ClearSelection();

        var faces=mesh.SelectedFaces.Count>0 && mesh.Mode==CsgSelectMode.Face;
        ImGui.BeginDisabled(!faces);
        ImGui.SetNextItemWidth(110);
        ImGui.DragFloat("##csg-extrude"u8,ref mesh.ExtrudeDistance,.01f,-1000,1000,"%.2f"u8);
        ImGui.SameLine();
        if (ImGui.Button("Extrude Faces (Ctrl+E)"u8)) mesh.ExtrudeFaces(component);
        ImGui.SetNextItemWidth(110);
        ImGui.SliderFloat("##csg-inset"u8,ref mesh.InsetAmount,.01f,.99f,"%.2f"u8);
        ImGui.SameLine();
        if (ImGui.Button("Inset Faces (Ctrl+I)"u8)) mesh.InsetFaces(component);
        if (ImGui.Button("Subdivide Faces"u8)) mesh.SubdivideFaces(component);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Splits each selected face into quads around its center."u8);
        FaceMaterialSlots(component,editable,faces);

        var edges=mesh.SelectedEdges.Count>0 && mesh.Mode==CsgSelectMode.Edge;
        ImGui.BeginDisabled(!edges);
        if (ImGui.Button("Subdivide Edges"u8)) mesh.SubdivideEdges(component);
        ImGui.SameLine();
        if (ImGui.Button("Connect Edges (Ctrl+J)"u8)) mesh.ConnectEdges(component);
        ImGui.SameLine();
        if (ImGui.Button("Loop Cut"u8)) mesh.LoopCut(component);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Adds an edge loop around the quad ring through the selected edge. Ctrl+R cuts at the hovered edge."u8);

        ImGui.BeginDisabled(selected.Count<2);
        if (ImGui.Button("Merge to Center (Ctrl+M)"u8)) mesh.MergeVertices(component);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Weld"u8)) mesh.WeldVertices(component);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Merges selected vertices (or all, when nothing is selected) closer than the weld distance."u8);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        ImGui.DragFloat("##csg-weld"u8,ref mesh.WeldDistance,.001f,0,10,"%.3f"u8);
        ImGui.TextWrapped("Click to select, Shift+click toggles, Alt+click selects a loop, drag empty space to box select. Shift+drag the move gizmo on faces to extrude."u8);
        ImGui.Separator();
    }
    private int faceMaterialSlot;
    /// <summary>Assigns the selected faces one of the brush's materials: slot 0 is Material, slot n is Face Materials entry n.</summary>
    private void FaceMaterialSlots(AssetNode component,CsgEditableMesh editable,bool faces)
    {
        var brush=(CsgBrush)ComponentDocument.Load(typeof(CsgBrush),component,allowMissingAssetReferences:true);
        string Label(int slot)=>slot<0 ? "Hidden (solid, not drawn)" : slot==0 ? $"0: Brush material ({Name(brush.Material)})" : $"{slot}: {Name(brush.FaceMaterials[slot-1])}";
        static string Name(BrutalForge.Runtime.Assets.Material? material)=>material==null ? "none" : material.Id;
        faceMaterialSlot=Math.Clamp(faceMaterialSlot,CsgEditableMesh.HiddenSlot,brush.FaceMaterials.Length);
        if (faces && mesh.SelectedFaces.Count>0)
            ImGui.Text(U8.Get($"Selected face material: {Label(editable.FaceMaterial(mesh.SelectedFaces.First()))}"));
        ImGui.BeginDisabled(!faces);
        ImGui.SetNextItemWidth(-130);
        if (ImGui.BeginCombo("##csg-face-material"u8,U8.Get(Label(faceMaterialSlot))))
        {
            for (var slot=CsgEditableMesh.HiddenSlot;slot<=brush.FaceMaterials.Length;slot++)
                if (ImGui.Selectable(U8.Get(Label(slot)),slot==faceMaterialSlot)) faceMaterialSlot=slot;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Assign to Faces"u8)) mesh.AssignFaceMaterial(component,faceMaterialSlot);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Add materials to the brush's Face Materials list, then assign them to selected faces."u8);
    }
    private void ExtrudeCsgBrush(AssetNode source,int axis,int sign,float distance)
    {
        var original=(CsgBrush)ComponentDocument.Load(typeof(CsgBrush),source,allowMissingAssetReferences:true);
        if (original.Shape!=CsgBrushShape.Box || original.Operation==CsgOperation.Intersect || distance<=0) return;
        var owner=source.Ancestors("entity").First();
        var values=CsgBrushGizmos.Read(source);
        var center=values.Center;
        center[axis]+=sign*(values.Size[axis]+distance*.5f);
        var half=values.Size; half[axis]=distance*.5f;
        Change(()=>
        {
            var entity=context.Scene().CreateEntity("Extruded Brush",owner);
            entity.Child("transform")!.SetProperty("position",SceneDocument.Text(center));
            var brush=BuiltinComponents.Create(new CsgBrush { Shape=CsgBrushShape.Box,Size=half,Operation=original.Operation,Collider=original.Collider });
            if (source.Children().FirstOrDefault(p=>(string?)p.Property("name")=="material") is { } material)
                brush.Children().First(p=>(string?)p.Property("name")=="material").ReplaceWith(new AssetNode(material));
            entity.Add(brush);
            Select(entity); transformTool=1024;
        },false);
    }
    private AssetNode? ActiveCsgBrush(AssetNode owner)
    {
        var brushes=owner.Children("component").Where(CsgBrushGizmos.Supported).ToArray();
        var component=csgGizmoOwnerId==(string?)owner.Property("id") ? brushes.ElementAtOrDefault(csgGizmoIndex) : brushes.FirstOrDefault(c=>(bool?)c.Property("enabled")!=false);
        return component!=null && (bool?)component.Property("enabled")!=false ? component : null;
    }
    public bool DrawGizmo(AssetNode owner,float4x4 reflect,float4x4 view,float4x4 projection,float2 origin,float2 size)
    {
        if (edgeSnap.Active) return true;
        var component=ActiveCsgBrush(owner);
        if (component==null || context.Playing()) return false;
        if (generator.Draw(owner,component,view,projection,origin,size)) return true;
        mesh.Shortcuts(owner,component,origin,size);
        if (mesh.Draw(owner,component,reflect,view,projection,origin,size)) return true;
        if (transformTool!=1024) return false;
        if (!csgGizmoDragging && !SceneGizmo.bf_gizmo_using()) csgGizmoStart=CsgBrushGizmos.Read(component);
        var current=csgGizmoStart ?? CsgBrushGizmos.Read(component);
        var bounds=CsgBrushGizmos.Bounds(current);
        var world=reflect*SceneDocument.World(owner)*reflect;
        var model=world;
        var scale=new float3(new float3(world.M11,world.M12,world.M13).Length(),new float3(world.M21,world.M22,world.M23).Length(),new float3(world.M31,world.M32,world.M33).Length());
        var snap=new float3(context.SnapStep()/Math.Max(.0001f,scale.X),context.SnapStep()/Math.Max(.0001f,scale.Y),context.SnapStep()/Math.Max(.0001f,scale.Z));
        var changed=SceneGizmo.DrawBounds(origin,size,view,projection,ref model,bounds.Min,bounds.Max,
            SceneTransformTools.SnapEnabled(context.SnapEnabled(),ImGui.GetIO().KeyShift),snap,ColliderGizmos.Rgb(50,190,255));
        if (SceneGizmo.bf_gizmo_using()) csgGizmoDragging=true;
        if (changed && float4x4.Invert(world,out var inverse))
        {
            csgGizmoPreview=CsgBrushGizmos.Resize(current,model*inverse);
        }
        if (csgGizmoDragging && !SceneGizmo.bf_gizmo_using())
        {
            if (csgGizmoPreview is { } resized && resized!=current)
                Change(()=>CsgBrushGizmos.Write(component,resized));
            csgGizmoDragging=false; csgGizmoStart=null; csgGizmoPreview=null;
        }
        return true;
    }
    private sealed class SlopeOutline
    {
        private bool dirty = true;
        private float4x4 world;
        public readonly List<(float3 A, float3 B, float3 C)> Faces = [];
        public readonly List<(float3 A, float3 B)> Edges = [];

        public SlopeOutline(AssetNode component) => component.Changed += (_, _) => dirty = true;

        public void Update(AssetNode component, float4x4 placement)
        {
            if (!dirty && world == placement) return;
            dirty = false;
            world = placement;
            Faces.Clear();
            Edges.Clear();
            var brush = CsgMeshEditor.Load(component);
            if (!brush.SlopeCollider) return;
            BrutalForge.Runtime.Physics.CollisionHull[] hulls;
            try { hulls = brush.SlopeHulls(world); } catch { return; }
            foreach (var hull in hulls)
            {
                var normals = new List<float3>();
                foreach (var (a, b, c) in hull.Triangles())
                {
                    var normal = float3.Cross(b - a, c - a);
                    normals.Add(normal.LengthSquared() > 1e-12f ? float3.Normalize(normal) : float3.Zero);
                    if (normals[^1].Y > .1f) Faces.Add((a, b, c));
                }
                var edges = new Dictionary<(int, int), List<int>>();
                for (var t = 0; t * 3 + 2 < hull.Indices.Length; t++)
                    for (var e = 0; e < 3; e++)
                    {
                        var i = hull.Indices[t * 3 + e];
                        var j = hull.Indices[t * 3 + (e + 1) % 3];
                        var key = i < j ? (i, j) : (j, i);
                        if (!edges.TryGetValue(key, out var faces)) edges[key] = faces = [];
                        faces.Add(t);
                    }
                foreach (var (edge, faces) in edges)
                {
                    // Skip triangulation diagonals between coplanar faces.
                    if (faces.Count == 2 && float3.Dot(normals[faces[0]], normals[faces[1]]) > .999f) continue;
                    Edges.Add((hull.Vertices[edge.Item1], hull.Vertices[edge.Item2]));
                }
            }
        }
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetNode,SlopeOutline> slopeCache=new();
    /// <summary>Yellow fill and outline of the brush's smooth slope collider, so it is clear the brush has one.</summary>
    private static void DrawSlope(AssetNode component,float4x4 world,float4x4 viewProjection,float2 origin,float2 size)
    {
        var outline=slopeCache.GetValue(component,node=>new SlopeOutline(node));
        outline.Update(component,world);
        if (outline.Faces.Count==0 && outline.Edges.Count==0) return;
        var draw=ImGui.GetWindowDrawList();
        draw.PushClipRect(origin,origin+size,true);
        var fill=new ImColor8(255,215,0,60);
        var line=new ImColor8(255,215,0);
        foreach (var (a,b,c) in outline.Faces)
            if (Project(a,out var sa) && Project(b,out var sb) && Project(c,out var sc)) draw.AddTriangleFilled(sa,sb,sc,fill);
        foreach (var (a,b) in outline.Edges)
            if (Project(a,out var sa) && Project(b,out var sb)) draw.AddLine(sa,sb,line,2);
        draw.PopClipRect();
        bool Project(float3 point,out float2 screen)
        {
            var clip=float4.Transform(new float4(point,1),viewProjection);
            screen=origin+new float2((clip.X/clip.W+1)*size.X*.5f,(1-clip.Y/clip.W)*size.Y*.5f);
            return clip.W>.04f && clip.Z>=-clip.W && clip.Z<=clip.W;
        }
    }
    public void DrawOutline(AssetNode owner,float4x4 reflect,float4x4 view,float4x4 projection,float2 origin,float2 size)
    {
        if (context.Playing() || ActiveCsgBrush(owner) is not { } component) return;
        if (mesh.Mode!=CsgSelectMode.Object && CsgMeshEditor.IsMesh(component)) return;
        var matrix=reflect*SceneDocument.World(owner)*reflect*view*projection;
        DrawSlope(component,reflect*SceneDocument.World(owner)*reflect,view*projection,origin,size);
        var operation=component.Children().FirstOrDefault(f=>(string?)f.Property("name")=="operation")?.Value;
        var color=operation is "Subtract" or "1" ? new ImColor8(255,145,60) : operation is "Intersect" or "2" ? new ImColor8(210,110,255) : new ImColor8(50,190,255);
        if (CsgMeshEditor.IsMesh(component))
        {
            var brush=CsgMeshEditor.Load(component);
            var preview=csgGizmoPreview is { } draft ? CsgEditableMesh.Parse(draft.Mesh) : null;
            CsgMeshEditor.DrawWire(preview ?? brush.EditableMesh(),float4x4.CreateTranslation(brush.Center)*matrix,origin,size,color);
            return;
        }
        var bounds=CsgBrushGizmos.Bounds(csgGizmoPreview ?? CsgBrushGizmos.Read(component));
        var draw=ImGui.GetWindowDrawList();
        draw.PushClipRect(origin,origin+size,true);
        for (var i=0;i<8;i++) for (var axis=0;axis<3;axis++)
        {
            if ((i&(1<<axis))!=0) continue;
            if (Project(i,out var a) && Project(i|(1<<axis),out var b)) draw.AddLine(a,b,color,1.5f);
        }
        draw.PopClipRect();
        bool Project(int index,out float2 screen)
        {
            var point=new float3((index&1)==0 ? bounds.Min.X : bounds.Max.X,(index&2)==0 ? bounds.Min.Y : bounds.Max.Y,(index&4)==0 ? bounds.Min.Z : bounds.Max.Z);
            var clip=float4.Transform(new float4(point,1),matrix);
            screen=origin+new float2((clip.X/clip.W+1)*size.X*.5f,(1-clip.Y/clip.W)*size.Y*.5f);
            return clip.W>.04f && clip.Z>=-clip.W && clip.Z<=clip.W;
        }
    }
}
