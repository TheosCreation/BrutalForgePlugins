using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrutalForge.Runtime.Audio;
using System.Reflection;
using BrutalForge.Editor;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Scenes;

System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;

void Require(bool condition,string message)
{
    if (!condition) throw new InvalidOperationException(message);
}
Require(!typeof(SceneDocument).Assembly.GetReferencedAssemblies().Any(a => a.Name!.Contains("Csg")),"Runtime references CSG.");
Require(!typeof(EditorApp).Assembly.GetReferencedAssemblies().Any(a => a.Name!.Contains("Csg")),"Editor references CSG.");
Require(BuiltinComponents.Resolve("Engine.CsgBrush") == null,"CSG registered before plugin loading.");
var scenePath = "Games/WalkingSim/Assets/Scenes/Main.scene.json";
var scene = SceneDocument.Load(scenePath);
var brushes = scene.Root.Descendants("component").Where(c => (string?)c.Property("type") == "Engine.CsgBrush").ToArray();
Require(brushes.Length > 0,"WalkingSim fixture has no brushes.");
var original = brushes.Select(c => new AssetNode(c)).ToArray();
var roundtrip = Path.GetFullPath(".build/csg-migration/missing-plugin.scene.json");
scene.Save(roundtrip);
var restored = SceneDocument.Load(roundtrip).Root.Descendants("component").Where(c => (string?)c.Property("type") == "Engine.CsgBrush").ToArray();
Require(original.Length == restored.Length && original.Zip(restored).All(p => AssetNode.DeepEquals(p.First,p.Second)),"Missing-plugin roundtrip lost brush data.");
PluginRuntime.Load("Games/WalkingSim");
var component = BuiltinComponents.Resolve("Engine.CsgBrush");
Require(component?.Class.Assembly.GetName().Name == "BrutalForge.Csg","Runtime plugin did not register legacy component ID.");
var native = component!.Class.Assembly.GetType("BrutalForge.Runtime.Geometry.CsgManifold")!;
Require((bool)native.GetProperty("Available",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!,"Installed CSG native backend did not load.");
Require(SceneGeometryExtensions.GetParts(scene).Length > 0,"Runtime plugin supplied no geometry.");
var expected = JsonDocument.Parse(File.ReadAllText("Plugins/Csg/Tests/CsgPlugin.Checks/WalkingSimGeometry.json"));
foreach (var file in expected.RootElement.EnumerateObject())
{
    var document = SceneDocument.Load(file.Name);
    var parts = SceneGeometryExtensions.GetParts(document);
    var boundary = new StringBuilder();
    var polygonCount = 0;
    var triangleCount = 0;
    foreach (var part in parts)
    {
        boundary.Append(part.MaterialId).Append(part.Collider);
        foreach (var polygon in part.Solid.Polygons)
        {
            polygonCount++;
            boundary.Append(polygon.PlaneNormal).Append(polygon.PlaneD);
            foreach (var vertex in polygon.Vertices) boundary.Append(vertex);
        }
        triangleCount += part.Solid.Triangulate().Count();
    }
    var dynamicAudio = AcousticScene.DynamicGeometry(document);
    var audio = string.Join(";",dynamicAudio.Triangles.Select(t => t.ToString()));
    if (AcousticScene.Settings(document) != null)
        audio += string.Join(";",AcousticScene.Export(document,catalog:document.Materials?.Catalog).Triangles.Select(t => t.ToString()));
    string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    Require(Hash(boundary.ToString()) == file.Value.GetProperty("BoundarySha256"u8).GetString(),"Boundary changed: " + file.Name);
    Require(Hash(audio) == file.Value.GetProperty("AudioSha256"u8).GetString(),"Acoustics changed: " + file.Name);
    Require(parts.Length == file.Value.GetProperty("Parts"u8).GetInt32() && polygonCount == file.Value.GetProperty("Polygons"u8).GetInt32()
        && triangleCount == file.Value.GetProperty("Triangles"u8).GetInt32(),"Geometry counts changed: " + file.Name);
}
using var editor = new EditorApp("Games/WalkingSim/game.project.json",scenePath);
var tools = (IEnumerable<IEditorSceneTool>)typeof(EditorApp).GetField("sceneTools",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(editor)!;
Require(tools.Any(tool => tool.GetType().Assembly.GetName().Name == "BrutalForge.Csg.Editor"),"Editor plugin did not register its scene tool.");
Console.WriteLine($"CSG plugin boundary checks passed: 26 WalkingSim geometry/acoustics snapshots, independent engine assemblies, {brushes.Length} preserved unknown brushes, runtime registration, geometry, editor tool loading.");
