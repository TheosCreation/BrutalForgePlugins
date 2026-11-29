using Brutal.Numerics;
using BrutalForge.Runtime.Physics;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Physics.Box3D;

public sealed class Box3DPlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => context.RegisterPhysicsBackend3D(new Box3DFactory(context.Directory));
}

internal sealed class Box3DFactory(string root) : IPhysicsWorld3DFactory
{
    public string Id => "box3d";
    public string Name => "Box3D";
    public PhysicsBackend3D Backend => PhysicsBackend3D.Box3D;
    public bool Available => File.Exists(Path.Combine(root, "box3d.dll"));
    public PhysicsWorldCapabilities3D Capabilities => PhysicsWorldCapabilities3D.RigidBodies | PhysicsWorldCapabilities3D.StaticGeometry | PhysicsWorldCapabilities3D.SceneContacts | PhysicsWorldCapabilities3D.TriggerContacts | PhysicsWorldCapabilities3D.ShapeQueries | PhysicsWorldCapabilities3D.CharacterControllers;
    public IPhysicsWorld3D Create(float3 gravity) => new Box3DWorld(gravity);
}
