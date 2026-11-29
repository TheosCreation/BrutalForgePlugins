using Concentus;
using BrutalForge.Runtime.Audio;

namespace BrutalForge.Voice.Opus;

/// <summary>Bounded reorder buffer with 40 ms prefill and Opus packet-loss concealment. One instance per speaker.</summary>
public sealed class OpusPlayback : IVoicePlayback
{
    private readonly object gate = new();
    private readonly IOpusDecoder decoder = OpusCodecFactory.CreateDecoder(48000, 1);
    private readonly Dictionary<uint, byte[]> packets = [];
    private readonly short[] frame = new short[960];
    private int offset = 960, waitingSamples, missing;
    private uint next;
    private bool started, haveSequence, disposed;
    public void Receive(uint sequence, ReadOnlySpan<byte> opus)
    {
        if (opus.Length is < 1 or > VoicePacket.MaxPayload) return;
        lock (gate)
        {
            if (disposed) return;
            if (!haveSequence) { next = sequence; haveSequence = true; }
            var delta = unchecked((int)(sequence - next));
            if (delta < 0) return;
            if (delta > 10) { packets.Clear(); started = false; next = sequence; waitingSamples = 0; }
            if (packets.Count < 10) packets.TryAdd(sequence, opus.ToArray());
        }
    }
    public void Read(Span<float> mono)
    {
        lock (gate)
        {
            if (disposed) { mono.Clear(); return; }
            if (!started)
            {
                if (packets.Count == 0) { mono.Clear(); return; }
                waitingSamples += mono.Length;
                if (packets.Count < 2 && waitingSamples < 2880) { mono.Clear(); return; }
                started = true;
            }
            while (!mono.IsEmpty)
            {
                if (offset == 960)
                {
                    var received = packets.Remove(next++, out var packet);
                    if (received) missing = 0; else missing++;
                    if (missing > 3)
                    {
                        started = haveSequence = false; waitingSamples = missing = 0; packets.Clear();
                        mono.Clear(); return;
                    }
                    try
                    {
                        var count = decoder.Decode(packet ?? [], frame, 960, false);
                        if (count != 960) frame.AsSpan().Clear();
                    }
                    catch (Exception error) when (error is ArgumentException or OpusException) { frame.AsSpan().Clear(); }
                    offset = 0;
                }
                var take = Math.Min(mono.Length, 960 - offset);
                for (var i = 0; i < take; i++) mono[i] = frame[offset + i] / 32768f;
                offset += take; mono = mono[take..];
            }
        }
    }
    public void Dispose() { lock (gate) { if (disposed) return; disposed = true; packets.Clear(); decoder.Dispose(); } }
}
