using Brutal.Numerics;
using BrutalForge.Runtime.Audio;
using BrutalForge.Audio.SteamAudio;
using BrutalForge.Runtime.Documents;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.Assets;

BrutalForge.Csg.CsgRuntimePlugin.Register();
if (args.Length == 3 && args[0] == "--package-worker")
{
    BrutalForge.Runtime.Plugins.PluginRuntime.Load(args[1]);
    if (AudioAcoustics.Factory?.Id != "steamaudio" || AudioBackendRegistry.All.Any(f=>f.Id=="steamaudio"))
        throw new Exception("Installed plugin did not register as an independent acoustics provider.");
    using var engine = new AudioEngine(noSoundOutput:true,saveSettings:false,projectBackend:"openal");
    if (!engine.Available || engine.BackendId!="openal") throw new Exception(engine.Status);
    engine.LoadAcoustics(args[2]);
    var wave=Path.Combine(args[1],"tone.wav");
    File.WriteAllBytes(wave,Wave());
    engine.Play(new(null,new float3(-2,0,0),1) { AssetPath=wave });
    engine.Update(new AudioEvents(),default,new(0,0,-1),false);
    if(engine.PlayedSounds==0) throw new Exception("Installed plugin did not play a positional sound.");
    engine.ClearAcoustics();
    Console.WriteLine("PASS: installed plugin load context, native runtime, AudioEngine playback, unchanged OpenAL backend ID.");
    return;
}
static void Require(bool ok, string message) { if (!ok) throw new Exception(message); }
static byte[] Wave()
{
    using var stream = new MemoryStream();
    using var w = new BinaryWriter(stream);
    const int n = 4800;
    w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16);
    w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000); w.Write((short)2); w.Write((short)16);
    w.Write("data"u8); w.Write(n * 2);
    for (int i = 0; i < n; i++) w.Write((short)(Math.Sin(i * 2 * Math.PI * 700 / 48000) * 12000));
    return stream.ToArray();
}
static double Energy(float[] data, int channel) => data.Where((_, i) => i % 2 == channel).Sum(x => (double)x * x);
using var backend = new SteamAudioProcessor(new OpenAlBackendFactory().Create(true), true);
using var sample = backend.CreateSample(Wave());
var output = new float[1024];
using var voice = backend.Play(sample, AudioBus.Effects, true, new float3(-3, 0, 0), 30, 1, 1);
for (int i = 0; i < 4; i++) backend.Render(output);
Require(output.All(float.IsFinite), "Non-finite HRTF output");
Require(Energy(output, 0) > Energy(output, 1) * 1.2, "Left HRTF direction incorrect");
((IAudioSpatialVoice)voice).SetPosition(new float3(3, 0, 0));
for (int i = 0; i < 4; i++) backend.Render(output);
Require(Energy(output, 1) > Energy(output, 0) * 1.2, "Moving source did not change HRTF direction");
backend.Update(default, new(0, 0, -1), new(0, 1, 0), 1, 1, 1, true);
backend.Render(output);
Require(output.All(x => x == 0) && voice.Playing, "Pause did not preserve silent live voice");
backend.Update(default, new(0, 0, -1), new(0, 1, 0), 1, 1, 1, false);
voice.Dispose();
using var oneShot = backend.Play(sample, AudioBus.Effects, false, new float3(0, 0, -2), 30, 1, 2);
for (int i = 0; i < 30; i++) backend.Render(output);
Require(!oneShot.Playing, "One-shot HRTF tail never finished");
using var flat = backend.Play(sample, AudioBus.Music, true, null, 30, 1, 1);
backend.Render(output);
Require(output.Any(x => x != 0), "No stereo music");
Require(Enumerable.Range(0, 512).All(i => output[i * 2] == output[i * 2 + 1]), "Nonpositional mono was spatialized");
flat.Volume = 0;
backend.Render(output);
Require(output.All(x => x == 0), "Voice volume ignored");
sample.Dispose();
backend.Render(output);
Require(!flat.Playing, "Disposed sample still playing");
for (int i = 0; i < 8; i++) { using var b = new SteamAudioProcessor(new OpenAlBackendFactory().Create(true), true); using var s = b.CreateSample(Wave()); using var v = b.Play(s, AudioBus.Effects, false, new float3(0, 0, -1), 10, 1, 1); b.Render(output); }
Console.WriteLine("PASS: native HRTF direction, movement, pause, loop, pitch, tail completion, music, volume, sample and context cleanup.");

// The selected OpenAL backend owns the output clock and consumes effect PCM.
using (var nativeOutput = new OpenAlBackendFactory().Create(true))
{
    var counting = new CountingStream();
    using var sink = ((IAudioStreamBackend)nativeOutput).OpenStream(counting);
    for (var i = 0; i < 4; i++) nativeOutput.Update(default, new(0,0,-1), new(0,1,0), 1,1,1,false);
    Require(counting.ReadCount > 0, "OpenAL never consumed processed PCM.");
}
var bakePath = Path.GetFullPath(".build/steamaudio/checks/room.bfacoustics");
var room = new List<AcousticTriangle>();
float3[] corners = Enumerable.Range(0,8).Select(i => new float3((i&1)==0?-5:5,(i&2)==0?-3:3,(i&4)==0?-5:5)).ToArray();
(int A,int B,int C,int D)[] faces = [(0,2,3,1),(4,5,7,6),(0,4,6,2),(1,3,7,5),(0,1,5,4),(2,6,7,3)];
foreach(var f in faces) { room.Add(new(corners[f.A],corners[f.B],corners[f.C],0)); room.Add(new(corners[f.A],corners[f.C],corners[f.D],0)); }
// An interior opaque wall separates the listener from a source on the right.
room.Add(new(new(1,-3,-5),new(1,3,-5),new(1,3,5),0));
room.Add(new(new(1,-3,-5),new(1,3,5),new(1,-3,5),0));
var factory = new SteamAudioAcousticsFactory();
factory.Bake(new(room.ToArray(), [new(new(.2f), .5f, new(0))], [new(0,0,0)], 10, 256, 4, .5f), bakePath);
Require(File.Exists(bakePath), "Bake did not write acoustic data");
using (var processor = new SteamAudioProcessor(new OpenAlBackendFactory().Create(true), true))

{
    using var clip = processor.CreateSample(Wave());
    using var blocked = processor.Play(clip,AudioBus.Effects,true,new float3(3,0,0),30,1,1);
    for(var i=0;i<6;i++) processor.Render(output);
    var dryEnergy = Energy(output,0)+Energy(output,1);
    processor.LoadAcoustics(bakePath);
    processor.Update(default,new(0,0,-1),new(0,1,0),1,1,1,false);
    for(var i=0;i<6;i++) processor.Render(output);
    var blockedEnergy = Energy(output,0)+Energy(output,1);
    Require(output.All(float.IsFinite), "Acoustic processing produced invalid PCM");
    Require(blockedEnergy < dryEnergy, "Opaque wall did not attenuate direct sound");
    processor.ClearAcoustics();
    for(var i=0;i<6;i++) processor.Render(output);
    Require(Energy(output,0)+Energy(output,1)>blockedEnergy,"Clearing acoustics did not restore direct sound");
    processor.LoadAcoustics(bakePath);
    ((IAudioSpatialVoice)blocked).SetPosition(new float3(-2,0,0));
    processor.Update(default,new(0,0,-1),new(0,1,0),1,1,1,false);
    for(var i=0;i<6;i++) processor.Render(output);
    Require(output.Any(x=>x!=0), "Unoccluded baked-room source was silent");
    blocked.Dispose();
    using var shortSound=processor.Play(clip,AudioBus.Effects,false,new float3(-2,0,0),30,1,1);
    processor.Update(default,new(0,0,-1),new(0,1,0),1,1,1,false);
    double lateEnergy=0;
    for(var i=0;i<30;i++) { processor.Render(output); if(i>12) lateEnergy+=Energy(output,0)+Energy(output,1); }
    Require(lateEnergy>0,"Baked reflections produced no late reverb");
    for(var i=0;i<1200 && shortSound.Playing;i++) processor.Render(output);
    Require(!shortSound.Playing,"Baked reverb tail never completed");
}
Console.WriteLine("PASS: OpenAL callback output, native room/probe bake, reload, occlusion, transmission, late reverb, and cleanup.");

// Compare direct simulation at a finite wall's center, edge, and open side.
var edgePath = Path.GetFullPath(".build/steamaudio/checks/edge.bfacoustics");
factory.Bake(new([
    new(new(1,-3,-1), new(1,3,-1), new(1,3,1), 0),
    new(new(1,-3,-1), new(1,3,1), new(1,-3,1), 0)
], [new(new(.2f), .5f, new(0))], [new(0,0,0)], 10, 256, 4, .5f), edgePath);
CheckPartialOcclusion(edgePath);
CheckDynamicDoor(edgePath);
CheckOcclusionSmoothing();
CheckBakedReverb(bakePath, default);
CheckBakedReverb("Games/WalkingSim/Assets/Audio/Main.scene.bfacoustics", new(0,1.7f,0));

static unsafe void CheckDynamicDoor(string path)
{
    Brutal.SteamAudioApi._IPLContext_t* context = null;
    var settings = new Brutal.SteamAudioApi.IPLContextSettings { version = 0x040801 };
    Require(Brutal.SteamAudioApi.SteamAudio.iplContextCreate(&settings,&context)==Brutal.SteamAudioApi.IPLerror.IPL_STATUS_SUCCESS,"dynamic test context");
    try
    {
        using var world=SteamAudioWorld.Load(context,path);
        var id=Guid.NewGuid();
        void Simulate() => world.Simulate(default,new(0,0,-1),new(0,1,0),[(id,new float3(-3,0,0))]);
        Simulate(); world.TryDirect(id,out var open);
        world.SetDynamicGeometry([
            new(new(-1,-2,-2),new(-1,2,-2),new(-1,2,2),0),
            new(new(-1,-2,-2),new(-1,2,2),new(-1,-2,2),0)
        ],[new(new(.2f),.5f,float3.Zero)]);
        Simulate(); world.TryDirect(id,out var closed);
        Require(closed.occlusion<open.occlusion,"dynamic door did not block direct sound");
        world.SetDynamicGeometry([],[]);
        Simulate(); world.TryDirect(id,out var reopened);
        Require(reopened.occlusion>closed.occlusion,"opening dynamic door did not restore direct sound");
        Console.WriteLine("PASS: live acoustic door blocks and reopens without rebaking probes.");
    }
    finally { var owned=context; if(owned!=null)Brutal.SteamAudioApi.SteamAudio.iplContextRelease(&owned); }
}

static unsafe void CheckBakedReverb(string path, float3 listener)
{
    Brutal.SteamAudioApi._IPLContext_t* context = null;
    var settings = new Brutal.SteamAudioApi.IPLContextSettings { version = 0x040801 };
    Require(Brutal.SteamAudioApi.SteamAudio.iplContextCreate(&settings, &context) ==
        Brutal.SteamAudioApi.IPLerror.IPL_STATUS_SUCCESS, "Reverb test context creation failed");
    try
    {
        using var world = SteamAudioWorld.Load(context, path);
        var id = Guid.NewGuid();
        world.Simulate(listener, new(0,0,-1), new(0,1,0), [(id, listener)]);
        Require(world.TryReflections(id, out var result), "Native reflection output missing");
        for (var band = 0; band < 3; band++)
        {
            Require(float.IsFinite(result.reverbTimes[band]) && result.reverbTimes[band] > 0,
                $"Baked reverb band {band} missing in {path}");
            Require(float.IsFinite(result.eq[band]) && result.eq[band] > 0, "Native reverb EQ muted a band");
        }
        Console.WriteLine($"PASS: native baked reverb in {path}: {result.reverbTimes[0]:F3}, {result.reverbTimes[1]:F3}, {result.reverbTimes[2]:F3} seconds.");
        world.Simulate(new(1000), new(0,0,-1), new(0,1,0), [(id, listener)]);
        Require(world.TryReflections(id, out result), "Missing uncovered reflection output");
        for (var band = 0; band < 3; band++)
            Require(result.reverbTimes[band] == 0, "Reverb persisted outside probe coverage");
    }
    finally { Brutal.SteamAudioApi.SteamAudio.iplContextRelease(&context); }
}

static unsafe void CheckOcclusionSmoothing()
{
    var smoother = new DirectSoundSmoother();
    var clear = new Brutal.SteamAudioApi.IPLDirectEffectParams { occlusion = 1 };
    for (var band = 0; band < 3; band++) clear.transmission[band] = 1;
    var blocked = new Brutal.SteamAudioApi.IPLDirectEffectParams { occlusion = 0 };
    Require(smoother.Apply(clear).occlusion == 1, "Initial occlusion faded in");
    float previous = 1;
    for (var i = 0; i < 100; i++)
    {
        var next = smoother.Apply(blocked);
        Require(next.occlusion < previous && next.occlusion > 0, "Closing occlusion jumped or overshot");
        Require(previous - next.occlusion < .09f, "Occlusion changed too sharply in one audio block");
        for (var band = 0; band < 3; band++)
            Require(MathF.Abs(next.transmission[band] - next.occlusion) < .00001f, "Transmission did not follow occlusion smoothing");
        previous = next.occlusion;
    }
    Require(previous < .001f, "Occlusion did not settle behind the wall");
    for (var i = 0; i < 100; i++)
    {
        var next = smoother.Apply(clear).occlusion;
        Require(next > previous && next < 1, "Opening occlusion jumped or overshot");
        Require(next - previous < .09f, "Opening occlusion changed too sharply");
        previous = next;
    }
    Require(previous > .999f, "Occlusion did not clear after leaving cover");
    smoother = default;
    Require(smoother.Apply(blocked).occlusion == 0, "Fresh obstruction state leaked direct sound");
    Console.WriteLine("PASS: smooth closing/opening occlusion and transmission, convergence, initial state, and reset.");
}

static unsafe void CheckPartialOcclusion(string path)
{
    Brutal.SteamAudioApi._IPLContext_t* context = null;
    var settings = new Brutal.SteamAudioApi.IPLContextSettings { version = 0x040801 };
    Require(Brutal.SteamAudioApi.SteamAudio.iplContextCreate(&settings, &context) ==
        Brutal.SteamAudioApi.IPLerror.IPL_STATUS_SUCCESS, "Occlusion test context creation failed");
    try
    {
        using var world = SteamAudioWorld.Load(context, path);
        var id = Guid.NewGuid();
        float Visibility(float z)
        {
            world.Simulate(new(0,0,z), new(0,0,-1), new(0,1,0), [(id, new(3,0,z))]);
            Require(world.TryDirect(id, out var result), "Missing direct simulation output");
            return result.occlusion;
        }
        var blocked = Visibility(0);
        var edge = Visibility(1);
        var clear = Visibility(3);
        Require(blocked < .01f, $"Full wall leaked direct sound: {blocked}");
        Require(edge > .05f && edge < .95f, $"Wall edge did not produce partial occlusion: {edge}");
        Require(clear > .99f, $"Open sightline was occluded: {clear}");
        Console.WriteLine($"PASS: native volumetric occlusion: blocked={blocked}, edge={edge}, clear={clear}.");
    }
    finally { Brutal.SteamAudioApi.SteamAudio.iplContextRelease(&context); }
}


// Create/edit/save/reload the exact components used by the editor.
var authored = new SceneDocument(new AssetNode("scene", new AssetProperty("version",1)));
var roomEntity = authored.CreateEntity("Acoustics");
roomEntity.Add(BuiltinComponents.Create(new AcousticWorld { BakedData="Audio/test.bfacoustics", Rays=256, Bounces=4, Duration=.5f }));
var box = authored.CreateEntity("Wall");
box.Child("transform")!.SetProperty("position","2 0 0");
box.Child("transform")!.SetProperty("scale",".2 6 10");
box.Add(BuiltinComponents.Create(new PrimitiveMesh()));
box.Add(BuiltinComponents.Create(new AcousticGeometry { Absorption=new(.2f),Transmission=new(0) }));
var region = authored.CreateEntity("Listening probes");
region.Add(BuiltinComponents.Create(new AcousticProbeVolume { Size=new(1,1,1),Spacing=2 }));
var authoredPath=Path.GetFullPath(".build/steamaudio/checks/authored.scene.json");
authored.Save(authoredPath);
var restored=SceneDocument.Load(authoredPath);
var exported=AcousticScene.Export(restored);
Require(exported.Triangles.Length==12 && exported.Probes.Length==1,"Authored geometry/probes were not exported");
var previewVolume = new AcousticProbeVolume { Size = new(4, 2, 6), Spacing = 2 };
var previewWorld = float4x4.CreateRotationY(.6f) * float4x4.CreateTranslation(3, 4, 5);
var previewProbes = AcousticScene.ProbePositions(previewVolume, previewWorld);
Require(previewProbes.Length == 6, "Probe preview grid count differs from spacing");
Require(float3.Distance(previewProbes[0], float3.Transform(new float3(-1, 0, -2), previewWorld)) < .0001f,
    "Probe preview lost the volume transform or cell-center placement");
previewVolume.Size = new(8, 2, 6);
Require(AcousticScene.ProbePositions(previewVolume, previewWorld).Length == 12, "Probe preview did not update after resize");

Require(exported.Triangles.All(t=>t.A.X>=1.89f&&t.A.X<=2.11f),"World-space geometry transform was lost");
Require(AcousticScene.Settings(restored)!.BakedData=="Audio/test.bfacoustics","Baked-data reference did not survive save/reload");
var catalog=new GameAssetCatalog(Path.GetFullPath("Games/YoureHereAgain/Assets/Game"));
Require(AcousticScene.Export(restored,catalog:catalog).Triangles.Length==12,"Editor snapshot geometry export failed");
var hidden=restored.Entities.Single(e=>(string?)e.Property("name")=="Wall");
hidden.SetProperty("active",false);
Require(AcousticScene.Export(restored).Triangles.Length==0,"Disabled geometry was baked");
var csg = restored.CreateEntity("CSG wall");
csg.Add(BuiltinComponents.Create(new CsgBrush { Size = new(2) }));
csg.Add(BuiltinComponents.Create(new AcousticGeometry()));
Require(AcousticScene.Export(restored).Triangles.Length == 12, "CSG wall missing from acoustic export");
var cutter = restored.CreateEntity("CSG opening");
cutter.Add(BuiltinComponents.Create(new CsgBrush { Operation = CsgOperation.Subtract, Size = new(1, 3, 1) }));
var cut = AcousticScene.Export(restored);
Require(cut.Triangles.Length > 12, "Unmarked CSG cutter did not cut acoustic geometry");
Require(cut.Triangles.All(t => new[] { t.A, t.B, t.C }.All(v => float.IsFinite(v.X + v.Y + v.Z))), "CSG export contains invalid vertices");
csg.SetProperty("active", false);
Require(AcousticScene.Export(restored).Triangles.Length == 0, "Disabled CSG geometry was baked");
try { AcousticScene.DataPath(".build/steamaudio/checks","../escape.bfacoustics"); throw new Exception("Path traversal accepted"); }
catch(InvalidDataException) { }
Console.WriteLine("PASS: create/edit/save/reload acoustic components, probe export, transformed geometry, disabled geometry, editor snapshot export, path validation.");


// Validate the shipped archive through the actual package installer and a fresh load context.
var packageRoot=Path.GetFullPath(".build/steamaudio/package-check-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(packageRoot);
var manager=new BrutalForge.Runtime.Plugins.PluginManager(packageRoot);
var entries=manager.ReadCatalogAsync(Path.GetFullPath("Engine/PackageRegistry/catalog.json")).GetAwaiter().GetResult();
var entry=entries.Single(e=>e.Id=="brutalforge.audio.steamaudio");
using(var archive=System.IO.Compression.ZipFile.OpenRead(new Uri(entry.DownloadUrl).LocalPath))
{
    Require(archive.Entries.All(e=>!e.Name.StartsWith("NAudio")),"NAudio remained in the plugin package");
    Require(archive.GetEntry("phonon.dll")!=null,"Native runtime missing from plugin archive");
}
manager.InstallAsync(entry).GetAwaiter().GetResult();
manager.SetEnabled(entry.Id,true);
var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput=true,RedirectStandardError=true };
if(Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
    start.ArgumentList.Add(typeof(CountingStream).Assembly.Location);
start.ArgumentList.Add("--package-worker");start.ArgumentList.Add(packageRoot);start.ArgumentList.Add(bakePath);
using(var worker=System.Diagnostics.Process.Start(start)!)
{
    var stdout=worker.StandardOutput.ReadToEndAsync();var stderr=worker.StandardError.ReadToEndAsync();
    worker.WaitForExit();
    Require(worker.ExitCode==0,"Installed plugin worker failed: "+stderr.GetAwaiter().GetResult());
    Console.Write(stdout.GetAwaiter().GetResult());
}

// Optional licensed FMOD runtime is provided by the caller; never bundled in tests.
if (args.Length == 2 && args[0] == "--fmod-runtime")
{
    System.Runtime.InteropServices.NativeLibrary.Load(Path.GetFullPath(args[1]));
    new BrutalForge.Audio.Fmod.FmodPlugin().Initialize(new(Path.GetDirectoryName(Path.GetFullPath(args[1]))!));
    var fmodFactory = AudioBackendRegistry.All.Single(f=>f.Id=="fmod");
    using (var fmod = fmodFactory.Create(true))
    {
        var counter = new CountingStream();
        using var sink = ((IAudioStreamBackend)fmod).OpenStream(counter);
        for(var i=0;i<4;i++) fmod.Update(default,new(0,0,-1),new(0,1,0),1,1,1,false);
        Require(counter.ReadCount>0,"FMOD did not consume effect PCM.");
    }
    new SteamAudioPlugin().Initialize(new(AppContext.BaseDirectory));
    using var engine = new AudioEngine(noSoundOutput:true,saveSettings:false,projectBackend:"fmod");
    Require(engine.Available && engine.BackendId=="fmod", "Steam Audio replaced the selected FMOD backend");
    engine.LoadAcoustics(bakePath);
    Require(engine.SelectBackend("openal") && engine.BackendId=="openal","Acoustics prevented backend switching");
    Require(engine.SelectBackend("fmod") && engine.BackendId=="fmod","Could not switch back to FMOD with baked data");
    Console.WriteLine("PASS: FMOD native PCM callback, acoustics attachment, baked-world transfer across FMOD/OpenAL switches.");
}

sealed class CountingStream : IAudioStream
{
    public int SampleRate => 48000;
    public int ReadCount;
    public void Read(Span<float> samples) { ReadCount++; samples.Fill(.1f); }
}
