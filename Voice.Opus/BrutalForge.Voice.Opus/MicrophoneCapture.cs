using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;
using BrutalForge.Runtime.Audio;
using NAudio.Wave;

namespace BrutalForge.Voice.Opus;

/// <summary>Opens the default microphone only while push-to-talk is held. Networking stays on the caller's thread.</summary>
public sealed class MicrophoneCapture : IVoiceCapture
{
    private readonly ConcurrentQueue<byte[]> packets = new();
    private readonly IOpusEncoder encoder = OpusCodecFactory.CreateEncoder(48000, 1, OpusApplication.OPUS_APPLICATION_VOIP);
    private readonly short[] frame = new short[960];
    private readonly byte[] encoded = new byte[VoicePacket.MaxPayload];
    private readonly object gate = new();
    private WaveInEvent? microphone;
    private int offset;
    private bool transmitting, disposed, failed;
    public string Status { get; private set; } = "Push-to-talk ready";
    public bool Transmitting { get { lock (gate) return transmitting && !failed && !disposed; } }

    public MicrophoneCapture() { encoder.Bitrate = 24000; encoder.Complexity = 5; }
    public bool TryDequeue(out byte[] packet) => packets.TryDequeue(out packet!);
    public void SetTransmitting(bool enabled)
    {
        WaveInEvent? stop = null;
        lock (gate)
        {
            if (!enabled) failed = false;
            if (disposed || enabled && failed || transmitting == enabled && (enabled || microphone == null)) return;
            transmitting = enabled; offset = 0;
            if (!enabled) { stop = microphone; microphone = null; packets.Clear(); Status = "Push-to-talk ready"; failed = false; }
            else
            {
                try
                {
                    microphone = new WaveInEvent { WaveFormat = new WaveFormat(48000, 16, 1), BufferMilliseconds = 20, NumberOfBuffers = 3 };
                    microphone.DataAvailable += OnData;
                    microphone.RecordingStopped += (sender, args) =>
                    {
                        lock (gate)
                        {
                            if (!ReferenceEquals(sender, microphone)) return;
                            transmitting = false; failed = true;
                            Status = args.Exception == null ? "Microphone stopped" : "Microphone: " + args.Exception.Message;
                        }
                    };
                    microphone.StartRecording(); Status = "Transmitting";
                }
                catch (Exception error) when (error is NAudio.MmException or InvalidOperationException)
                { stop = microphone; microphone = null; transmitting = false; failed = true; Status = "Microphone unavailable: " + error.Message; }
            }
        }
        if (stop != null) { stop.StopRecording(); stop.Dispose(); }
    }
    private void OnData(object? sender, WaveInEventArgs args)
    {
        lock (gate)
        {
            if (!transmitting || disposed || !ReferenceEquals(sender, microphone)) return;
            var pcm = MemoryMarshal.Cast<byte, short>(args.Buffer.AsSpan(0, args.BytesRecorded));
            while (!pcm.IsEmpty)
            {
                var take = Math.Min(frame.Length - offset, pcm.Length);
                pcm[..take].CopyTo(frame.AsSpan(offset)); offset += take; pcm = pcm[take..];
                if (offset != frame.Length) continue;
                int length;
                try { length = encoder.Encode(frame, frame.Length, encoded, encoded.Length); }
                catch (OpusException error) { Status = "Voice encoder: " + error.Message; offset = 0; continue; }
                while (packets.Count >= 8) packets.TryDequeue(out _);
                packets.Enqueue(encoded.AsSpan(0, length).ToArray()); offset = 0;
            }
        }
    }
    public void Dispose()
    {
        SetTransmitting(false);
        lock (gate) { if (disposed) return; disposed = true; packets.Clear(); encoder.Dispose(); }
    }
}
