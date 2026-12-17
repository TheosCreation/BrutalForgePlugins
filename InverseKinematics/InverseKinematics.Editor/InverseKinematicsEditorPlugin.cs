using Brutal.Numerics;
using Brutal.ImGuiApi;
using BrutalForge.Runtime.Documents;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Scenes;

namespace InverseKinematics;

/// <summary>
/// Editor entry point, loaded from <c>editorAssembly</c> in plugin.json. Add menus,
/// scene tools, windows and settings sections here.
/// </summary>
public sealed class InverseKinematicsEditorPlugin : IEditorPlugin
{
    public string Name => "InverseKinematics";

    public void Initialize(EditorPluginContext context)
    {
        InverseKinematicsRuntimePlugin.Register();
        context.RegisterSceneTool?.Invoke(_ => new ChainPreview());
        context.RegisterMenu("Rigging / Two Bone IK Preview", () => context.Change(() =>
        {
            var entity = context.Scene().CreateEntity("InverseKinematics");
            entity.Add(BuiltinComponents.Create(new InverseKinematicsComponent()));
            context.Select(entity);
        }));
    }
}

internal sealed class ChainPreview : IEditorSceneTool
{
    public bool Supports(AssetNode component) => (string?)component.Property("type")==InverseKinematicsComponent.TypeId;
    public void Inspector(AssetNode component) { }
    public void DrawOutline(AssetNode owner,float4x4 reflect,float4x4 view,float4x4 projection,float2 origin,float2 size) { }
    public bool DrawGizmo(AssetNode owner,float4x4 reflect,float4x4 view,float4x4 projection,float2 origin,float2 size)
    {
        var node=owner.Children("component").FirstOrDefault(Supports);
        if(node==null) return false;
        var c=ComponentDocument.Load<InverseKinematicsComponent>(node);
        if(c.Upper<=0 || c.Lower<=0) return false;
        var (joint,end)=TwoBone.Solve(float3.Zero,c.Target,c.Pole,c.Upper,c.Lower);
        var matrix=SceneDocument.World(owner)*reflect*view*projection;
        void Line(float3 a,float3 b,ImColor8 color)
        {
            var p=float4.Transform(new float4(a,1),matrix);
            var q=float4.Transform(new float4(b,1),matrix);
            float2 Screen(float4 v)=>origin+size*new float2(1+v.X/v.W,1-v.Y/v.W)*.5f;
            if(p.W>0 && q.W>0) ImGui.GetWindowDrawList().AddLine(Screen(p),Screen(q),color,2);
        }
        Line(float3.Zero,joint,new(40,220,255));
        Line(joint,end,new(40,220,255));
        Line(joint,c.Pole,new(255,170,40));
        Line(end,c.Target,new(255,60,60));
        return false;
    }
}

