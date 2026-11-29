using Brutal.FmodApi;
using Brutal.Numerics;
using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Audio.Fmod;

public sealed class FmodPlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => context.RegisterAudioBackend(new FmodFactory(context.Directory));
}
internal sealed class FmodFactory(string root) : IAudioBackendFactory
{
    public string Id => "fmod";
    public string Name => "FMOD";
    public bool Available => File.Exists(Path.Combine(root, "fmod.dll"));
    public IAudioBackend Create(bool noSoundOutput)
    {
        try
        {
            return new FmodBackend(noSoundOutput);
        }
        catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
    }
}
internal sealed class FmodBackend : IAudioBackend, IAudioStreamBackend, IAudioStreamingBackend, IAudioEnvironmentBackend
{
    private FmodSystem system;
    private ChannelGroup effects, music, preview;
    private Dsp lowpass, reverb;
    private AudioEnvironment environment;
    private bool created;
    private readonly List<StreamOutput> streams = [];
    public string Name => "FMOD";
    public FmodBackend(bool noSoundOutput)
    {
        try
        {
            system = Brutal.FmodApi.Fmod.SystemCreate(Brutal.FmodApi.Fmod.VERSION);
            created = true;
            if (noSoundOutput)
                system.SetOutput(OutputType.NoSoundNrt);
            system.Init(64, InitFlags._3dRightHanded | InitFlags.Vol0BecomesVirtual, 0);
            system.Set3dSettings(0, 1, 1);
            effects = system.CreateChannelGroup("Effects"u8);
            music = system.CreateChannelGroup("Music"u8);
            preview = system.CreateChannelGroup("Preview"u8);
            var master = system.GetMasterChannelGroup();
            master.AddGroup(effects, true);
            master.AddGroup(music, true);
            master.AddGroup(preview, true);
            lowpass = system.CreateDspByType(DspType.LowPass);
            reverb = system.CreateDspByType(DspType.SfxReverb);
            reverb.SetParameterFloat((int)DspSfxReverb.DecayTime, 1490);
            effects.AddDsp(0, reverb);
            effects.AddDsp(0, lowpass);
            lowpass.SetBypass(true);
            reverb.SetBypass(true);
        }
        catch { Dispose(); throw; }
    }
    public IAudioSample CreateSample(byte[] encoded)
    {
        try
        {
            var info = CreateSoundExInfo.Default;
            info.Length = (uint)encoded.Length;
            return new Sample(system.CreateSound(encoded, Mode.OpenMemory | Mode.CreateSample | Mode._3d | Mode.LoopOff | Mode._3dLinearRolloff, info));
        }
        catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
    }
    public IAudioVoice Play(IAudioSample sample, AudioBus bus, bool loop, float3? position, float range, float volume, float pitch)
    {
        try
        {
            var voice = system.PlaySound(((Sample)sample).Sound, bus switch
            {
                AudioBus.Music => music,
                AudioBus.Preview or AudioBus.UI => preview,
                _ => effects
            }, true);
            try
            {
                voice.SetVolume(volume);
                voice.SetPitch(pitch);
                voice.SetMode((position.HasValue ? Mode._3d : Mode._2d) | (loop ? Mode.LoopNormal : Mode.LoopOff));
                if (position is { } p)
                {
                    voice.Set3dAttributes(B(p), default);
                    voice.Set3dMinMaxDistance(1.5f, range);
                }
                voice.SetPaused(false);
                return new Voice(voice);
            }
            catch { voice.TryStop(); throw; }
        }
        catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
    }
    public void Update(float3 position, float3 forward, float3 up, float master, float effectsVolume, float musicVolume, bool paused)
    {
        try
        {
            system.Set3dListenerAttributes(0, B(position), default, B(forward), B(up));
            system.GetMasterChannelGroup().SetVolume(master);
            effects.SetVolume(effectsVolume);
            music.SetVolume(musicVolume);
            preview.SetVolume(effectsVolume);
            effects.SetPaused(paused);
            system.Update();
        }
        catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
    }
    public void SetEnvironment(AudioEnvironment value)
    {
        value = new(Math.Clamp(float.IsFinite(value.LowPass) ? value.LowPass : 0, 0, 1), Math.Clamp(float.IsFinite(value.Reverb) ? value.Reverb : 0, 0, 1));
        if (value == environment)
            return;
        environment = value;
        try
        {
            lowpass.SetBypass(value.LowPass <= 0);
            // 22 kHz is open; full strength leaves roughly 400 Hz.
            lowpass.SetParameterFloat((int)DspLowPass.Cutoff, 22000 * MathF.Pow(400f / 22000, value.LowPass));
            reverb.SetBypass(value.Reverb <= 0);
            reverb.SetParameterFloat((int)DspSfxReverb.WetLevel, value.Reverb > 0 ? 20 * MathF.Log10(value.Reverb) : -80);
        }
        catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
    }
    private static float3 B(float3 value) => new(value.X, value.Y, value.Z);
    public IDisposable OpenStream(IAudioStream stream)
    {
        var output = new StreamOutput(this, stream, null, default, 0, 1);
        streams.Add(output);
        return output;
    }
    public IAudioVoice PlayStream(IAudioMonoStream stream, float3 position, float range, float volume)
    {
        try
        {
            var voice = new StreamOutput(this, null, stream, position, range, volume);
            streams.Add(voice);
            return voice;
        }
        catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
    }
    private sealed unsafe class StreamOutput : Voice
    {
        private readonly FmodBackend owner;
        private Sound sound;
        private readonly SoundPcmReadCallback read;
        private bool disposed;
        public StreamOutput(FmodBackend owner, IAudioStream? stream, IAudioMonoStream? mono, float3 position, float range, float volume) : base(default)
        {
            this.owner = owner;
            read = (_, data, size) =>
            {
                var samples = new Span<float>((void*)data, checked((int)size / sizeof(float)));
                try { if (mono != null) mono.Read(samples); else stream!.Read(samples); }
                catch { samples.Clear(); } // Do not unwind into FMOD's audio thread.
                return Result.Ok;
            };
            try
            {
                var info = CreateSoundExInfo.Default;
                info.NumChannels = mono == null ? 2 : 1; info.DefaultFrequency = stream?.SampleRate ?? 48000;
                info.Format = SoundFormat.PcmFloat;
                info.Length = (uint)(info.DefaultFrequency * info.NumChannels * sizeof(float));
                info.DecodeBufferSize = 512;
                info.PcmReadCallback = read;
                sound = owner.system.CreateStream(""u8, Mode.OpenUser | Mode.LoopNormal
                    | (mono == null ? Mode._2d : Mode._3d | Mode._3dLinearRolloff), info);
                channel = owner.system.PlaySound(sound, mono == null ? default : owner.effects, true);
                channel.SetVolume(volume);
                if (mono != null)
                {
                    channel.Set3dAttributes(B(position), default);
                    channel.Set3dMinMaxDistance(1.5f, Math.Max(1.5f, range));
                }
                channel.SetPaused(false);
            }
            catch { Dispose(); throw; }
        }
        public override void Dispose()
        {
            if (disposed) return;
            disposed = true;
            channel.TryStop();
            sound.TryRelease();
            owner.streams.Remove(this);
            GC.KeepAlive(read);
        }
    }
    private sealed class Sample(Sound sound) : IAudioSample
    {
        public Sound Sound => sound; public void Dispose() => sound.TryRelease();
    }
    private class Voice(Channel initialChannel) : IAudioVoice, IAudioSpatialVoice
    {
        protected Channel channel = initialChannel;
        public bool Playing => channel.TryIsPlaying(out var playing) == Result.Ok && playing;
        public float Volume
        {
            set
            {
                try
                {
                    channel.SetVolume(value);
                }
                catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
            }
        }
        public float Pitch
        {
            set
            {
                try
                {
                    channel.SetPitch(value);
                }
                catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
            }
        }
        public void SetPosition(float3 position)
        {
            try { channel.Set3dAttributes(B(position), default); }
            catch (FmodResultException error) { throw new AudioBackendException(error.Message); }
        }
        public virtual void Dispose() => channel.TryStop();
    }
    public void Dispose()
    {
        if (created)
        {
            foreach (var stream in streams.ToArray()) stream.Dispose();
            streams.Clear();
            lowpass.TryRelease();
            reverb.TryRelease();
            system.TryRelease();
            created = false;
        }
    }
}
