using Brutal.Numerics;
using Brutal.SteamAudioApi;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Curves;
using BrutalForge.Runtime.Plugins;

using static Brutal.SteamAudioApi.SteamAudio;

namespace BrutalForge.Audio.SteamAudio;

public sealed class SteamAudioPlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => AudioAcoustics.Register(new SteamAudioAcousticsFactory());
}
public sealed class SteamAudioAcousticsFactory : IAudioAcousticsFactory
{
    public string Id => "steamaudio";
    public IAudioBackend Attach(IAudioBackend output, bool noSoundOutput) => new SteamAudioProcessor(output, noSoundOutput);
    public void Bake(AcousticBakeInput input, string destination, CancellationToken cancellation = default)
        => SteamAudioWorld.Bake(input, destination, cancellation);
}
/// <summary>Fixed-block HRTF mixer. All native state is serialized against the device callback.</summary>
public sealed unsafe class SteamAudioProcessor : IAudioBackend, IAudioPcmBackend, IAudioStream, IAudioAcousticsBackend, IAudioStreamingBackend, IAudioEnvironmentBackend
{
    public const int SampleRate = 48000, FrameSize = 512;
    private readonly object gate = new();
    private readonly List<Voice> voices = [];
    private readonly float[] block = new float[FrameSize * 2];

    private int sampleOffset = FrameSize * 2;
    private _IPLContext_t* context;
    private _IPLHRTF_t* hrtf;
    private readonly IAudioBackend output;
    private IDisposable? stream;
    private SteamAudioWorld? world;
    private readonly bool silent;
    private bool disposed, paused;
    private float master = 1, effects = 1, music = 1;
    private float3 listener, forward = new(0, 0, -1), up = new(0, 1, 0);
    public string Name => output.Name + " + Steam Audio";
    int IAudioStream.SampleRate => SampleRate;

    public SteamAudioProcessor(IAudioBackend output, bool noSoundOutput)
    {
        this.output = output;
        silent = noSoundOutput;
        try
        {
            var settings = new IPLContextSettings { version = 0x040801 };
            _IPLContext_t* createdContext = null;
            Check(iplContextCreate(&settings, &createdContext));
            context = createdContext;
            var audio = new IPLAudioSettings { samplingRate = SampleRate, frameSize = FrameSize };
            var hs = new IPLHRTFSettings { volume = 1 };
            _IPLHRTF_t* createdHrtf = null;
            Check(iplHRTFCreate(context, &audio, &hs, &createdHrtf));
            hrtf = createdHrtf;
            if (output is not IAudioStreamBackend streaming)
                throw new AudioBackendException("The selected backend does not support processed PCM streams.");
            stream = streaming.OpenStream(this);
        }
        catch { Dispose(); throw; }
    }

    private static void Check(IPLerror result)
    {
        if (result != IPLerror.IPL_STATUS_SUCCESS)
            throw new AudioBackendException("Steam Audio: " + result);
    }
    private void Alive() => ObjectDisposedException.ThrowIf(disposed, this);
    public IAudioSample CreateSample(byte[] encoded) => CreateSample(AudioDecoder.Decode(encoded));
    public IAudioSample CreateSample(AudioPcm pcm)
    {
        if (pcm.Channels is < 1 or > 2 || pcm.SampleRate <= 0 || pcm.Samples.Length % pcm.Channels != 0)
            throw new AudioBackendException("Steam Audio requires valid mono or stereo PCM.");
        lock (gate) { Alive(); return new Sample(this, pcm); }
    }
    public IAudioVoice Play(IAudioSample sample, AudioBus bus, bool loop, float3? position, float range, float volume, float pitch)
    {
        lock (gate)
        {
            Alive();
            if (sample is not Sample s || s.Owner != this || s.Disposed)
                throw new AudioBackendException("Sample does not belong to this live Steam Audio backend.");
            var voice = new Voice(this, s, bus, loop, position, range, volume, pitch);
            voices.Add(voice);
            return voice;
        }
    }
    public void Update(float3 position, float3 ahead, float3 upwards, float masterVolume, float effectsVolume, float musicVolume, bool effectsPaused)
    {
        lock (gate)
        {
            Alive();
            listener = position; forward = ahead; up = upwards;
            master = Math.Clamp(masterVolume, 0, 1); effects = Math.Clamp(effectsVolume, 0, 1);
            music = Math.Clamp(musicVolume, 0, 1); paused = effectsPaused;
            world?.Simulate(listener, forward, up, voices.Where(v => v.Active && v.Position.HasValue).Select(v => (v.Id, v.Position!.Value)).ToArray());

        }
        UpdateOutput();
    }
    /// <summary>Applied by the output backend to the whole processed mix, so music is affected too.</summary>
    public void SetEnvironment(AudioEnvironment environment) => (output as IAudioEnvironmentBackend)?.SetEnvironment(environment);
    public IAudioVoice PlayStream(IAudioMonoStream stream, float3 position, float range, float volume)
    {
        lock (gate)
        {
            Alive();
            var sample = new Sample(this, new AudioPcm(new short[1], 1, SampleRate));
            var voice = new Voice(this, sample, AudioBus.Effects, true, position, range, volume, 1) { Input = stream };
            voices.Add(voice);
            return voice;
        }
    }
    // Backend callbacks request arbitrary sample counts; preserve unused SDK block samples.
    public void Read(Span<float> samples)
    {
        lock (gate)
        {
            if (disposed) { samples.Clear(); return; }
            while (!samples.IsEmpty)
            {
                if (sampleOffset == block.Length) { Mix(block); sampleOffset = 0; }
                var take = Math.Min(samples.Length, block.Length - sampleOffset);
                block.AsSpan(sampleOffset, take).CopyTo(samples);
                sampleOffset += take;
                samples = samples[take..];
            }
        }
    }
    public void LoadAcoustics(string path)
    {
        lock (gate) { Alive(); var next = SteamAudioWorld.Load(context, path); world?.Dispose(); world = next; }
    }
    public void UpdateDynamicGeometry(AcousticTriangle[] triangles, AcousticMaterial[] materials)
    {
        lock (gate) { Alive(); world?.SetDynamicGeometry(triangles,materials); }
    }
    public void ClearAcoustics()
    {
        lock (gate) { world?.Dispose(); world = null; }
    }
    /// <summary>Renders one deterministic stereo block in no-output mode, for offline tools and validation.</summary>
    public void Render(Span<float> stereo)
    {
        if (stereo.Length != FrameSize * 2) throw new ArgumentException("Expected 512 stereo frames.");
        lock (gate) { Alive(); if (!silent) throw new InvalidOperationException("Offline rendering requires noSoundOutput."); Mix(stereo); }
    }
    public void UpdateOutput() => output.Update(default, new(0, 0, -1), new(0, 1, 0), 1, 1, 1, false);
    private void Mix(Span<float> stereo)
    {
        stereo.Clear();
        foreach (var voice in voices)
            if (!paused || voice.Bus != AudioBus.Effects) voice.Mix(stereo);
        for (var i = voices.Count - 1; i >= 0; i--)
            if (!voices[i].Active) { voices[i].Release(); voices.RemoveAt(i); }
        for (var i = 0; i < stereo.Length; i++) stereo[i] = Math.Clamp(stereo[i] * master, -1, 1);
    }
    private static IPLVector3 V(float3 v) => new() { x = v.X, y = v.Y, z = v.Z };
    private sealed class Sample(SteamAudioProcessor owner, AudioPcm pcm) : IAudioSample
    {
        public readonly SteamAudioProcessor Owner = owner;
        public readonly AudioPcm Pcm = pcm;
        public bool Disposed;
        public void Dispose() { lock (Owner.gate) { Disposed = true; foreach (var v in Owner.voices) if (v.Sample == this) v.Active = false; } }
    }
    private sealed class Voice : IAudioVoice, IAudioSpatialVoice, IAudioFalloffVoice
    {
        private readonly SteamAudioProcessor owner;
        internal readonly Sample Sample;
        internal readonly AudioBus Bus;
        private readonly bool loop;
        private readonly float range;
        private float volume, pitch;
        private float3? position;
        private Curve? falloff;
        internal float3? Position => position;
        internal readonly Guid Id = Guid.NewGuid();
        private double cursor;
        internal IAudioMonoStream? Input;
        private int frameCount;
        private _IPLBinauralEffect_t* effect;
        private _IPLDirectEffect_t* directEffect;
        private _IPLReflectionEffect_t* reflectionEffect;
        private readonly float[] filtered = new float[FrameSize], wet = new float[FrameSize];
        private bool draining;
        private SteamAudioWorld? smoothedWorld;
        private DirectSoundSmoother directSmoother;
        internal bool Active = true;
        private readonly float[] mono = new float[FrameSize], left = new float[FrameSize], right = new float[FrameSize];
        public bool Playing { get { lock (owner.gate) return Active && !owner.disposed; } }
        public float Volume { set { lock (owner.gate) volume = float.IsFinite(value) ? Math.Max(0, value) : 0; } }
        public float Pitch { set { lock (owner.gate) pitch = float.IsFinite(value) ? Math.Clamp(value, .01f, 4) : 1; } }
        public void SetPosition(float3 value) { lock (owner.gate) position = value; }
        public void SetFalloff(Curve? curve) { lock (owner.gate) falloff = curve; }
        public Voice(SteamAudioProcessor owner, Sample sample, AudioBus bus, bool loop, float3? position, float range, float volume, float pitch)
        {
            this.owner = owner; Sample = sample; Bus = bus; this.loop = loop;
            this.position = position; this.range = Math.Max(1.5f, range); Volume = volume; Pitch = pitch;
            if (position.HasValue)
            {
                var audio = new IPLAudioSettings { samplingRate = SampleRate, frameSize = FrameSize };
                var settings = new IPLBinauralEffectSettings { hrtf = owner.hrtf };
                _IPLBinauralEffect_t* created = null;
                Check(iplBinauralEffectCreate(owner.context, &audio, &settings, &created));
                effect = created;
                try
                {
                    var ds = new IPLDirectEffectSettings { numChannels = 1 };
                    _IPLDirectEffect_t* de = null; Check(iplDirectEffectCreate(owner.context, &audio, &ds, &de)); directEffect = de;
                    var rs = new IPLReflectionEffectSettings { type = IPLReflectionEffectType.IPL_REFLECTIONEFFECTTYPE_PARAMETRIC, numChannels = 1, irSize = SampleRate };
                    _IPLReflectionEffect_t* re = null; Check(iplReflectionEffectCreate(owner.context, &audio, &rs, &re)); reflectionEffect = re;
                }
                catch { Release(); throw; }
            }
        }
        internal void Mix(Span<float> output)
        {
            if (!Active) return;
            var pcm = Sample.Pcm;
            var frames = pcm.Samples.Length / pcm.Channels;
            if (frames == 0) { Active = false; return; }
            Array.Clear(mono); Array.Clear(left); Array.Clear(right);
            var gain = volume * (Bus == AudioBus.Music ? owner.music : owner.effects);
            var spatial = effect != null;
            if (spatial && position is { } p)
            {
                var distance = MathF.Sqrt(float3.DistanceSquared(p, owner.listener));
                if (falloff != null)
                    gain *= falloff.Evaluate(distance / range);
                else if (distance > range)
                    gain = 0;
                else
                    gain *= 1 / (1 + .5f * Math.Max(0, distance / 6 - 1));
            }
            var tailOnly = draining;
            if (Input != null)
            {
                Input.Read(mono);
                mono.CopyTo(left, 0); mono.CopyTo(right, 0);
            }
            else if (!draining)
            {
                for (var i = 0; i < FrameSize; i++)
                {
                    if (cursor >= frames)
                    {
                        if (loop) cursor %= frames;
                        else { draining = true; break; }
                    }
                    var index = (int)cursor;
                    var next = index + 1 < frames ? index + 1 : loop ? 0 : index;
                    var fraction = (float)(cursor - index);
                    float At(int channel)
                    {
                        var a = pcm.Samples[index * pcm.Channels + channel] / 32768f;
                        var b = pcm.Samples[next * pcm.Channels + channel] / 32768f;
                        return a + (b - a) * fraction;
                    }
                    left[i] = At(0);
                    right[i] = pcm.Channels == 2 ? At(1) : left[i];
                    mono[i] = (left[i] + right[i]) * .5f;
                    cursor += (double)pcm.SampleRate / SampleRate * pitch;
                }
            }
            else if (!spatial) { Active = false; return; }
            if (spatial)
            {
                fixed (float* m = mono, l = left, r = right, f = filtered, w = wet)
                {
                    float** inputs = stackalloc float*[1] { m };
                    float** outputs = stackalloc float*[2] { l, r };
                    var input = new IPLAudioBuffer { numChannels = 1, numSamples = FrameSize, data = inputs };
                    var outputBuffer = new IPLAudioBuffer { numChannels = 2, numSamples = FrameSize, data = outputs };
                    var wetState = IPLAudioEffectState.IPL_AUDIOEFFECTSTATE_TAILCOMPLETE;
                    Array.Clear(wet);
                    if (!ReferenceEquals(smoothedWorld, owner.world))
                    {
                        smoothedWorld = owner.world;
                        directSmoother = default;
                    }
                    if (owner.world is { } world)
                    {
                        float** filteredChannels = stackalloc float*[1] { f };
                        var filteredBuffer = new IPLAudioBuffer { numChannels = 1, numSamples = FrameSize, data = filteredChannels };
                        if (world.TryDirect(Id, out var directParameters))
                        {
                            directParameters = directSmoother.Apply(directParameters);
                            iplDirectEffectApply(directEffect, &directParameters, &input, &filteredBuffer);
                            inputs[0] = f;
                        }
                        var rp = new IPLReflectionEffectParams { type = IPLReflectionEffectType.IPL_REFLECTIONEFFECTTYPE_PARAMETRIC, numChannels = 1 };
                        bool hasReflections = false;
                        if (world.TryReflections(Id, out var reflectionParams))
                        {
                            for (var band = 0; band < 3; band++)
                            {
                                rp.reverbTimes[band] = Math.Clamp(reflectionParams.reverbTimes[band], 0, 10);
                                rp.eq[band] = Math.Clamp(reflectionParams.eq[band], 0, 1);
                            }
                            hasReflections = rp.reverbTimes[0] > 0 || rp.reverbTimes[1] > 0 || rp.reverbTimes[2] > 0;
                        }
                        {
                            float** wetChannels = stackalloc float*[1] { w };
                            float** dryChannels = stackalloc float*[1] { m };
                            var wetBuffer = new IPLAudioBuffer { numChannels = 1, numSamples = FrameSize, data = wetChannels };
                            var dryBuffer = new IPLAudioBuffer { numChannels = 1, numSamples = FrameSize, data = dryChannels };
                            wetState = tailOnly || !hasReflections ? iplReflectionEffectGetTail(reflectionEffect, &wetBuffer, null)
                                : iplReflectionEffectApply(reflectionEffect, &rp, &dryBuffer, &wetBuffer, null);
                        }
                    }
                    var parameters = new IPLBinauralEffectParams
                    {
                        direction = iplCalculateRelativeDirection(owner.context, V(position!.Value), V(owner.listener), V(owner.forward), V(owner.up)),
                        interpolation = IPLHRTFInterpolation.IPL_HRTFINTERPOLATION_BILINEAR,
                        spatialBlend = 1, hrtf = owner.hrtf
                    };
                    var state = tailOnly ? iplBinauralEffectGetTail(effect, &outputBuffer) : iplBinauralEffectApply(effect, &parameters, &input, &outputBuffer);
                    if (draining && state == IPLAudioEffectState.IPL_AUDIOEFFECTSTATE_TAILCOMPLETE && wetState == IPLAudioEffectState.IPL_AUDIOEFFECTSTATE_TAILCOMPLETE) Active = false;
                }
            }
            else if (draining) Active = false;
            for (var i = 0; i < FrameSize; i++) { output[i * 2] += (left[i] + wet[i] * .25f) * gain; output[i * 2 + 1] += (right[i] + wet[i] * .25f) * gain; }
        }
        internal void Release()
        {
            var de = directEffect; directEffect = null; if (de != null) iplDirectEffectRelease(&de);
            var re = reflectionEffect; reflectionEffect = null; if (re != null) iplReflectionEffectRelease(&re);
            var handle = effect; effect = null;
            if (handle != null) iplBinauralEffectRelease(&handle);
        }
        public void Dispose() { lock (owner.gate) { Active = false; Release(); } }
    }
    public void Dispose()
    {
        // Stop the backend callback before releasing any processing state.
        stream?.Dispose(); stream = null;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            foreach (var voice in voices) { voice.Active = false; voice.Release(); }
            voices.Clear();
            world?.Dispose(); world = null;
            var h = hrtf; hrtf = null; if (h != null) iplHRTFRelease(&h);
            var c = context; context = null; if (c != null) iplContextRelease(&c);
        }
        output.Dispose();
    }
}


