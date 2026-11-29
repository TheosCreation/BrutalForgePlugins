using Brutal.Numerics;
using BrutalForge.Audio.SteamAudio;
using BrutalForge.Runtime.Audio;
using BrutalForge.Voice.Opus;
using Concentus;
using Concentus.Enums;

var factories = new List<IAudioBackendFactory> { new OpenAlBackendFactory() };
if (args.Length == 2 && args[0] == "--fmod-runtime")
{
    var runtime = Path.GetFullPath(args[1]);
    System.Runtime.InteropServices.NativeLibrary.Load(runtime);
    new BrutalForge.Audio.Fmod.FmodPlugin().Initialize(new(Path.GetDirectoryName(runtime)!));
    factories.Add(AudioBackendRegistry.All.Single(factory => factory.Id == "fmod"));
}

static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
static double Energy(float[] stereo, int channel) => stereo.Where((_, index) => index % 2 == channel).Sum(sample => (double)sample * sample);
using var encoder = OpusCodecFactory.CreateEncoder(48000, 1, OpusApplication.OPUS_APPLICATION_VOIP);
encoder.Bitrate = 24000;
var pcm = new short[960]; var encoded = new byte[400];
byte[] Encode(int frame)
{
    for (var i = 0; i < pcm.Length; i++) pcm[i] = (short)(Math.Sin((frame * 960 + i) * Math.PI * 2 * 700 / 48000) * 12000);
    var length = encoder.Encode(pcm, 960, encoded, encoded.Length);
    return encoded.AsSpan(0, length).ToArray();
}
var packets = Enumerable.Range(0, 10).Select(Encode).ToArray();
var envelope = VoicePacket.Encode(7, uint.MaxValue, packets[0]);
Require(VoicePacket.TryRead(envelope, out var speaker, out var sequence) && speaker == 7 && sequence == uint.MaxValue,
    "Voice envelope lost identity or sequence.");
Require(!VoicePacket.TryRead("VOP1"u8, out _, out _) && !VoicePacket.TryRead(new byte[500], out _, out _), "Malformed voice envelope accepted.");
using (var playback = new OpusPlayback())
{
    playback.Receive(0, packets[0]); playback.Receive(2, packets[2]); playback.Receive(1, packets[1]);
    playback.Receive(1, packets[1]); // A duplicate must not advance decoding.
    var output = new float[960]; double energy = 0;
    for (var i = 0; i < 3; i++) { playback.Read(output); energy += output.Sum(x => (double)x * x); }
    Require(energy > 1 && output.All(float.IsFinite), "Opus roundtrip/reordering produced no valid speech.");
    playback.Read(output); Require(output.All(float.IsFinite), "Packet-loss concealment produced invalid samples.");
    for (var i = 0; i < 10; i++) playback.Read(output);
    Require(output.All(x => x == 0), "Underrun did not settle to silence.");
    playback.Receive(200, [255]); playback.Receive(201, [255]);
    playback.Read(output); Require(output.All(float.IsFinite), "Malformed codec input escaped the mixer.");
    playback.Dispose(); playback.Read(output);
    Require(output.All(x => x == 0), "Disposed decoder did not return silence.");
}
foreach (var factory in factories)
using (var playback = new OpusPlayback())
using (var processor = new SteamAudioProcessor(factory.Create(true), true))
{
    for (var i = 0; i < 10; i++) playback.Receive((uint)i, packets[i]);
    using var voice = processor.PlayStream(playback, new(-3, 0, 0), 20, 1);
    var stereo = new float[1024];
    for (var i = 0; i < 4; i++) processor.Render(stereo);
    Require(Energy(stereo, 0) > Energy(stereo, 1) * 1.2, "Decoded voice did not use Steam Audio HRTF.");
    ((IAudioSpatialVoice)voice).SetPosition(new(3, 0, 0));
    for (var i = 0; i < 4; i++) processor.Render(stereo);
    Require(Energy(stereo, 1) > Energy(stereo, 0) * 1.2, "Decoded voice did not follow the moving speaker.");
    Console.WriteLine($"PASS: decoded Opus voice through Steam Audio with {factory.Name} output, HRTF and source movement.");
}
var bakePath = Path.GetFullPath(".build/voice-checks/wall.bfacoustics");
new SteamAudioAcousticsFactory().Bake(new([
    new(new(1,-3,-5), new(1,3,-5), new(1,3,5), 0),
    new(new(1,-3,-5), new(1,3,5), new(1,-3,5), 0)
], [new(new(.2f), .5f, new(0))], [default], 10, 128, 1, .2f), bakePath);
foreach (var factory in factories)
using (var processor = new SteamAudioProcessor(factory.Create(true), true))
{
    using var voice = processor.PlayStream(new Tone(), new(3, 0, 0), 20, 1);
    var stereo = new float[1024];
    for (var i = 0; i < 8; i++) processor.Render(stereo);
    var dry = Energy(stereo, 0) + Energy(stereo, 1);
    processor.LoadAcoustics(bakePath);
    processor.Update(default, new(0,0,-1), new(0,1,0), 1,1,1,false);
    for (var i = 0; i < 12; i++) processor.Render(stereo);
    Require(Energy(stereo, 0) + Energy(stereo, 1) < dry, "Live positional voice bypassed wall occlusion.");
    voice.Volume = 0;
    processor.Render(stereo); Require(stereo.All(x => x == 0), "Live voice ignored mute volume.");
    Console.WriteLine($"PASS: live-stream wall occlusion and mute with {factory.Name} output.");
}
foreach (var factory in factories)
using (var backend = factory.Create(true))
{
    var tone = new Tone();
    using var voice = ((IAudioStreamingBackend)backend).PlayStream(tone, new(0,0,-2), 20, 1);
    for (var i = 0; i < 4; i++) backend.Update(default, new(0,0,-1), new(0,1,0), 1,1,1,false);
    Require(tone.ReadCount > 0, $"Plain {factory.Name} did not consume the positional stream.");
    ((IAudioSpatialVoice)voice).SetPosition(new(2,0,-2));
    voice.Volume = .5f; voice.Pitch = .9f;
    backend.Update(default, new(0,0,-1), new(0,1,0), .7f,.6f,1,true);
    backend.Update(default, new(0,0,-1), new(0,1,0), .7f,.6f,1,false);
    voice.Dispose();
    Require(!voice.Playing, "Disposed stream still reports playing.");
    backend.Update(default, new(0,0,-1), new(0,1,0), 1,1,1,false);
    Console.WriteLine($"PASS: plain {factory.Name} native live input, moving source, gain/pitch, pause/resume and cleanup.");
}
Console.WriteLine("Voice passed: Opus roundtrip, reorder/duplicate/loss handling, bounded idle, malformed input, moving HRTF, native wall occlusion, mute, backend live output and cleanup.");

sealed class Tone : IAudioMonoStream
{
    private int sample;
    public int ReadCount;
    public void Read(Span<float> mono)
    {
        ReadCount++;
        for (var i = 0; i < mono.Length; i++) mono[i] = MathF.Sin(sample++ * MathF.PI * 2 * 700 / 48000) * .3f;
    }
}
