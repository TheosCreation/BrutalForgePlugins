using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Scenes;

namespace BrutalForge.Terrain;

/// <summary>Editor entry point: Create Object / Terrain, plus the sculpt and paint tool.</summary>
public sealed class TerrainEditorPlugin : IEditorPlugin
{
    public string Name => "Terrain";

    public void Initialize(EditorPluginContext context)
    {
        TerrainRuntimePlugin.Register();
        context.RegisterSceneTool?.Invoke(tool => new TerrainSculptTool(tool));
        context.RegisterMenu("Terrain / Terrain", () => context.Change(() =>
        {
            var entity = context.Scene().CreateEntity("Terrain");
            entity.Add(BuiltinComponents.Create(new Terrain()));
            context.Select(entity);
        }));
    }
}
