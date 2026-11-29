using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using Brutal.Numerics;
using Brutal.SteamAudioApi;
using BrutalForge.Runtime.Audio;
using static Brutal.SteamAudioApi.SteamAudio;

namespace BrutalForge.Audio.SteamAudio;

/// <summary>Owns native geometry, baked probe data, and direct-sound simulation. Access is serialized by the processor.</summary>
internal sealed unsafe class SteamAudioWorld : IDisposable
{
    private readonly _IPLContext_t* context;
    private _IPLScene_t* scene;
    private _IPLStaticMesh_t* dynamicMesh;
    private AcousticTriangle[] dynamicTriangles = [];
    private AcousticMaterial[] dynamicMaterials = [];
    private _IPLProbeBatch_t* probes;
    private _IPLSimulator_t* simulator;
    private readonly Dictionary<Guid, nint> sources = [];
    private readonly Dictionary<Guid, IPLDirectEffectParams> direct = [];
    private readonly Dictionary<Guid, IPLReflectionEffectParams> reflections = [];
    private float3[] positions = [];
    private float probeRadius, duration;
    public bool TryReflections(Guid id, out IPLReflectionEffectParams result) => reflections.TryGetValue(id, out result);
    private static IPLVector3 V(float3 v) => new() { x = v.X, y = v.Y, z = v.Z };
    private static IPLBakedDataIdentifier Identifier => new() { type = IPLBakedDataType.IPL_BAKEDDATATYPE_REFLECTIONS, variation = IPLBakedDataVariation.IPL_BAKEDDATAVARIATION_REVERB };
    private SteamAudioWorld(_IPLContext_t* context) => this.context = context;
    private static void Check(IPLerror result)
    {
        if (result != IPLerror.IPL_STATUS_SUCCESS) throw new AudioBackendException("Steam Audio world: " + result);
    }
    public bool TryDirect(Guid id, out IPLDirectEffectParams result) => direct.TryGetValue(id, out result);

    public static void Bake(AcousticBakeInput input, string path, CancellationToken cancellation)
    {
        if (input.Triangles.Length == 0 || input.Probes.Length == 0 || input.Materials.Length == 0)
            throw new InvalidDataException("Acoustic baking requires geometry, materials, and probes.");
        if (input.Probes.Length > 4096 || input.Rays is < 64 or > 65536 || input.Bounces is < 1 or > 128 ||
            !float.IsFinite(input.Duration) || input.Duration is < .1f or > 10 || !float.IsFinite(input.ProbeRadius) || input.ProbeRadius <= 0)
            throw new InvalidDataException("Invalid acoustic bake settings.");
        static bool Finite(float3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
        if (input.Probes.Any(p => !Finite(p)) || input.Triangles.Any(t => !Finite(t.A) || !Finite(t.B) || !Finite(t.C)))
            throw new InvalidDataException("Acoustic vertices and probes must be finite.");
        cancellation.ThrowIfCancellationRequested();
        _IPLContext_t* ctx = null;
        var settings = new IPLContextSettings { version = 0x040801 };
        Check(iplContextCreate(&settings, &ctx));
        using var world = new SteamAudioWorld(ctx);
        try
        {
            var ss = new IPLSceneSettings();
            _IPLScene_t* sc = null;
            Check(iplSceneCreate(ctx, &ss, &sc)); world.scene = sc;
            var vertices = new IPLVector3[input.Triangles.Length * 3];
            var triangles = new IPLTriangle[input.Triangles.Length];
            var indices = new int[triangles.Length];
            var materials = new IPLMaterial[input.Materials.Length];
            for (var i = 0; i < materials.Length; i++)
            {
                var m = input.Materials[i];
                for (var band = 0; band < 3; band++)
                {
                    var absorption = band == 0 ? m.Absorption.X : band == 1 ? m.Absorption.Y : m.Absorption.Z;
                    var transmission = band == 0 ? m.Transmission.X : band == 1 ? m.Transmission.Y : m.Transmission.Z;
                    if (!float.IsFinite(absorption) || !float.IsFinite(transmission) || absorption is < 0 or > 1 || transmission is < 0 or > 1)
                        throw new InvalidDataException("Acoustic material bands must be finite values between zero and one.");
                    materials[i].absorption[band] = absorption; materials[i].transmission[band] = transmission;
                }
                if (!float.IsFinite(m.Scattering) || m.Scattering is < 0 or > 1) throw new InvalidDataException("Invalid scattering.");
                materials[i].scattering = m.Scattering;
            }
            for (var i = 0; i < triangles.Length; i++)
            {
                var t = input.Triangles[i];
                if (t.Material < 0 || t.Material >= materials.Length) throw new InvalidDataException("Invalid acoustic material index.");
                vertices[i * 3] = V(t.A); vertices[i * 3 + 1] = V(t.B); vertices[i * 3 + 2] = V(t.C);
                for (var k = 0; k < 3; k++) triangles[i].indices[k] = i * 3 + k;
                indices[i] = t.Material;
            }
            fixed (IPLVector3* v = vertices)
            fixed (IPLTriangle* t = triangles)
            fixed (int* mi = indices)
            fixed (IPLMaterial* m = materials)
            {
                var meshSettings = new IPLStaticMeshSettings { numVertices = vertices.Length, numTriangles = triangles.Length,
                    numMaterials = materials.Length, vertices = v, triangles = t, materialIndices = mi, materials = m };
                _IPLStaticMesh_t* mesh = null;
                Check(iplStaticMeshCreate(sc, &meshSettings, &mesh));
                try { iplStaticMeshAdd(mesh, sc); iplSceneCommit(sc); } finally { iplStaticMeshRelease(&mesh); }
            }
            _IPLProbeBatch_t* pb = null;
            Check(iplProbeBatchCreate(ctx, &pb)); world.probes = pb;
            foreach (var p in input.Probes) iplProbeBatchAddProbe(pb, new IPLSphere { center = V(p), radius = input.ProbeRadius });
            iplProbeBatchCommit(pb);
            var bake = new IPLReflectionsBakeParams
            {
                scene = sc, probeBatch = pb, identifier = Identifier,
                bakeFlags = IPLReflectionsBakeFlags.IPL_REFLECTIONSBAKEFLAGS_BAKEPARAMETRIC,
                numRays = input.Rays, numDiffuseSamples = 32, numBounces = input.Bounces,
                simulatedDuration = input.Duration, savedDuration = input.Duration, order = 0,
                numThreads = Math.Max(1, Environment.ProcessorCount / 2), rayBatchSize = 1,
                irradianceMinDistance = 1, bakeBatchSize = 1
            };
            // Native bake cancellation is process-global. Do not cancel another world's bake.
            iplReflectionsBakerBake(ctx, &bake, 0, null);
            cancellation.ThrowIfCancellationRequested();
            var sceneBytes = world.Save(false);
            var probeBytes = world.Save(true);
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var pending = full + ".pending-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var archive = ZipFile.Open(pending, ZipArchiveMode.Create))
                {
                    Write(archive, "scene.bin", sceneBytes);
                    Write(archive, "probes.bin", probeBytes);
                    Write(archive, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, input.Duration, input.ProbeRadius,
                        input.Probes.Select(p => new[] { p.X, p.Y, p.Z }).ToArray())));
                }
                File.Move(pending, full, true);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
        }
        finally { iplContextRelease(&ctx); }
    }
    private sealed record Manifest(int Version, float Duration, float ProbeRadius, float[][] Probes);
    private static void Write(ZipArchive archive, string name, byte[] bytes)
    {
        using var stream = archive.CreateEntry(name).Open(); stream.Write(bytes);
    }
    private byte[] Save(bool batch)
    {
        var settings = new IPLSerializedObjectSettings();
        _IPLSerializedObject_t* obj = null;
        Check(iplSerializedObjectCreate(context, &settings, &obj));
        try
        {
            if (batch) iplProbeBatchSave(probes, obj); else iplSceneSave(scene, obj);
            return new ReadOnlySpan<byte>(iplSerializedObjectGetData(obj), checked((int)iplSerializedObjectGetSize(obj))).ToArray();
        }
        finally { iplSerializedObjectRelease(&obj); }
    }
    public static SteamAudioWorld Load(_IPLContext_t* context, string path)
    {
        using var archive = ZipFile.OpenRead(path);
        byte[] Read(string name)
        {
            var entry = archive.GetEntry(name) ?? throw new InvalidDataException("Missing acoustic data: " + name);
            if (entry.Length > 512 * 1024 * 1024) throw new InvalidDataException("Acoustic data exceeds size limit.");
            using var s = entry.Open(); using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
        }
        var manifest = JsonSerializer.Deserialize<Manifest>(Read("manifest.json")) ?? throw new InvalidDataException("Invalid acoustic manifest.");
        if (manifest.Version != 1 || manifest.Probes.Length == 0 || !float.IsFinite(manifest.ProbeRadius) || manifest.ProbeRadius <= 0 ||
            !float.IsFinite(manifest.Duration) || manifest.Duration is < .1f or > 10) throw new InvalidDataException("Unsupported acoustic data.");
        var world = new SteamAudioWorld(context);
        try
        {
            world.duration = manifest.Duration;
            world.probeRadius = manifest.ProbeRadius;
            world.positions = manifest.Probes.Select(p => p.Length == 3 && p.All(float.IsFinite)
                ? new float3(p[0], p[1], p[2]) : throw new InvalidDataException("Invalid probe position.")).ToArray();
            world.LoadBytes(Read("scene.bin"), false);
            world.LoadBytes(Read("probes.bin"), true);
            iplProbeBatchCommit(world.probes);
            if (iplProbeBatchGetNumProbes(world.probes) != manifest.Probes.Length) throw new InvalidDataException("Acoustic probe count mismatch.");
            var settings = new IPLSimulationSettings { flags = IPLSimulationFlags.IPL_SIMULATIONFLAGS_DIRECT | IPLSimulationFlags.IPL_SIMULATIONFLAGS_REFLECTIONS,
                reflectionType = IPLReflectionEffectType.IPL_REFLECTIONEFFECTTYPE_PARAMETRIC,
                maxNumRays = 256, numDiffuseSamples = 32, maxDuration = manifest.Duration,
                maxNumOcclusionSamples = 32, maxNumSources = 256, numThreads = 1, rayBatchSize = 1,
                samplingRate = SteamAudioProcessor.SampleRate, frameSize = SteamAudioProcessor.FrameSize };
            _IPLSimulator_t* simulator = null;
            Check(iplSimulatorCreate(context, &settings, &simulator)); world.simulator = simulator;
            iplSimulatorSetScene(simulator, world.scene);
            iplSimulatorAddProbeBatch(simulator, world.probes);
            iplSimulatorCommit(simulator);
            return world;
        }
        catch { world.Dispose(); throw; }
    }
    private void LoadBytes(byte[] data, bool batch)
    {
        fixed (byte* p = data)
        {
            var settings = new IPLSerializedObjectSettings { data = p, size = (nuint)data.Length };
            _IPLSerializedObject_t* obj = null;
            Check(iplSerializedObjectCreate(context, &settings, &obj));
            try
            {
                if (batch) { _IPLProbeBatch_t* b = null; Check(iplProbeBatchLoad(context, obj, &b)); probes = b; }
                else { var ss = new IPLSceneSettings(); _IPLScene_t* s = null; Check(iplSceneLoad(context, &ss, obj, 0, null, &s)); scene = s; }
            }
            finally { iplSerializedObjectRelease(&obj); }
        }
    }
    public void Simulate(float3 listener, float3 forward, float3 up, (Guid Id, float3 Position)[] voices)
    {
        var live = voices.Select(v => v.Id).ToHashSet();
        foreach (var id in sources.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            var s = (_IPLSource_t*)sources[id]; iplSourceRemove(s, simulator); iplSourceRelease(&s);
            sources.Remove(id); direct.Remove(id); reflections.Remove(id);
        }
        var flags = IPLSimulationFlags.IPL_SIMULATIONFLAGS_DIRECT | IPLSimulationFlags.IPL_SIMULATIONFLAGS_REFLECTIONS;
        var shared = new IPLSimulationSharedInputs
        {
            listener = new IPLCoordinateSpace3 { origin = V(listener), ahead = V(forward), up = V(up), right = V(float3.Cross(forward, up)) },
            numRays = 256, numBounces = 4, duration = duration, irradianceMinDistance = 1
        };
        iplSimulatorSetSharedInputs(simulator, flags, &shared);
        foreach (var voice in voices.Take(256))
        {
            if (!sources.TryGetValue(voice.Id, out var handle))
            {
                var settings = new IPLSourceSettings { flags = flags };
                _IPLSource_t* s = null; Check(iplSourceCreate(simulator, &settings, &s));
                iplSourceAdd(s, simulator); sources.Add(voice.Id, handle = (nint)s);
            }
            var directInputs = new IPLSimulationInputs
            {
                flags = flags,
                directFlags = IPLDirectSimulationFlags.IPL_DIRECTSIMULATIONFLAGS_OCCLUSION |
                    IPLDirectSimulationFlags.IPL_DIRECTSIMULATIONFLAGS_TRANSMISSION | IPLDirectSimulationFlags.IPL_DIRECTSIMULATIONFLAGS_AIRABSORPTION,
                source = new IPLCoordinateSpace3 { origin = V(voice.Position), ahead = new IPLVector3 { z = -1 }, up = new IPLVector3 { y = 1 }, right = new IPLVector3 { x = 1 } },
                // Samples only affect volumetric occlusion; the default raycast is binary.
                occlusionType = IPLOcclusionType.IPL_OCCLUSIONTYPE_VOLUMETRIC,
                occlusionRadius = .5f,
                numOcclusionSamples = 32, numTransmissionRays = 4,
                baked = IPLbool.IPL_TRUE, bakedDataIdentifier = Identifier,
                pathingProbes = probes
            };
            for (var band = 0; band < 3; band++) directInputs.reverbScale[band] = 1;
            iplSourceSetInputs((_IPLSource_t*)handle, flags, &directInputs);
        }
        iplSimulatorCommit(simulator);
        iplSimulatorRunDirect(simulator);
        iplSimulatorRunReflections(simulator);
        var covered = positions.Any(p => float3.DistanceSquared(listener, p) < probeRadius * probeRadius);
        foreach (var pair in sources)
        {
            var result = new IPLSimulationOutputs();
            iplSourceGetOutputs((_IPLSource_t*)pair.Value, IPLSimulationFlags.IPL_SIMULATIONFLAGS_DIRECT, &result);
            result.direct.flags = IPLDirectEffectFlags.IPL_DIRECTEFFECTFLAGS_APPLYOCCLUSION |
                IPLDirectEffectFlags.IPL_DIRECTEFFECTFLAGS_APPLYTRANSMISSION | IPLDirectEffectFlags.IPL_DIRECTEFFECTFLAGS_APPLYAIRABSORPTION;
            result.direct.transmissionType = IPLTransmissionType.IPL_TRANSMISSIONTYPE_FREQDEPENDENT;
            direct[pair.Key] = result.direct;
            iplSourceGetOutputs((_IPLSource_t*)pair.Value, IPLSimulationFlags.IPL_SIMULATIONFLAGS_REFLECTIONS, &result);
            result.reflections.type = IPLReflectionEffectType.IPL_REFLECTIONEFFECTTYPE_PARAMETRIC;
            result.reflections.numChannels = 1;
            // The SDK's EQ output belongs to hybrid reverb; parametric-only bakes store decay times.
            for (var band = 0; band < 3; band++) result.reflections.eq[band] = 1;
            // Native lookup retains its previous result when no probes influence the listener.
            if (!covered)
                for (var band = 0; band < 3; band++) result.reflections.reverbTimes[band] = 0;
            reflections[pair.Key] = result.reflections;
        }

    }
    public void SetDynamicGeometry(AcousticTriangle[] geometry, AcousticMaterial[] authoredMaterials)
    {
        if (geometry.SequenceEqual(dynamicTriangles) && authoredMaterials.SequenceEqual(dynamicMaterials)) return;
        var vertices = new IPLVector3[geometry.Length * 3]; var triangles = new IPLTriangle[geometry.Length];
        var indices = new int[geometry.Length]; var materials = new IPLMaterial[authoredMaterials.Length];
        for (var i=0;i<materials.Length;i++)
        {
            for(var band=0;band<3;band++) { materials[i].absorption[band]=authoredMaterials[i].Absorption[band]; materials[i].transmission[band]=authoredMaterials[i].Transmission[band]; }
            materials[i].scattering=authoredMaterials[i].Scattering;
        }
        for(var i=0;i<geometry.Length;i++)
        {
            vertices[i*3]=V(geometry[i].A); vertices[i*3+1]=V(geometry[i].B); vertices[i*3+2]=V(geometry[i].C);
            for(var c=0;c<3;c++) triangles[i].indices[c]=i*3+c;
            indices[i]=geometry[i].Material;
        }
        _IPLStaticMesh_t* next = null;
        if(geometry.Length > 0)
            fixed(IPLVector3* v=vertices) fixed(IPLTriangle* t=triangles) fixed(int* mi=indices) fixed(IPLMaterial* m=materials)
            {
                var settings=new IPLStaticMeshSettings { numVertices=vertices.Length,numTriangles=triangles.Length,numMaterials=materials.Length,vertices=v,triangles=t,materialIndices=mi,materials=m };
                Check(iplStaticMeshCreate(scene,&settings,&next));
            }
        if(dynamicMesh != null) { iplStaticMeshRemove(dynamicMesh,scene); var oldMesh=dynamicMesh; dynamicMesh=null; iplStaticMeshRelease(&oldMesh); }
        dynamicMesh=next;
        if(next != null) iplStaticMeshAdd(next,scene);
        iplSceneCommit(scene);
        dynamicTriangles=geometry; dynamicMaterials=authoredMaterials;
    }

    public void Dispose()
    {
        foreach (var value in sources.Values) { var s = (_IPLSource_t*)value; iplSourceRemove(s, simulator); iplSourceRelease(&s); }
        sources.Clear(); direct.Clear();
        var sim = simulator; simulator = null; if (sim != null) iplSimulatorRelease(&sim);
        var p = probes; probes = null; if (p != null) iplProbeBatchRelease(&p);
        if(dynamicMesh != null) { iplStaticMeshRemove(dynamicMesh,scene); var oldMesh=dynamicMesh; dynamicMesh=null; iplStaticMeshRelease(&oldMesh); }
        var sc = scene; scene = null; if (sc != null) iplSceneRelease(&sc);
    }
}
