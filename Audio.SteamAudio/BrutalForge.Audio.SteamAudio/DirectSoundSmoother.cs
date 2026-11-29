using Brutal.SteamAudioApi;

namespace BrutalForge.Audio.SteamAudio;

/// <summary>Follows obstruction changes on the audio clock, independent of game frame rate.</summary>
internal unsafe struct DirectSoundSmoother
{
    private bool initialized;
    private IPLDirectEffectParams current;
    private static readonly float Blend = 1 - MathF.Exp(
        -(float)SteamAudioProcessor.FrameSize / SteamAudioProcessor.SampleRate / .12f);

    public IPLDirectEffectParams Apply(IPLDirectEffectParams target)
    {
        if (!initialized)
        {
            initialized = true;
            current = target;
            return target;
        }
        current.occlusion += (target.occlusion - current.occlusion) * Blend;
        target.occlusion = current.occlusion;
        for (var band = 0; band < 3; band++)
        {
            current.transmission[band] += (target.transmission[band] - current.transmission[band]) * Blend;
            target.transmission[band] = current.transmission[band];
        }
        return target;
    }
}
