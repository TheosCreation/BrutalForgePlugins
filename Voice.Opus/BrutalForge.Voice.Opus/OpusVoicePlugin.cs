using BrutalForge.Runtime.Audio;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Voice.Opus;

public sealed class OpusVoicePlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => VoiceChat.Register(new OpusVoiceFactory());
}

public sealed class OpusVoiceFactory : IVoiceChatFactory
{
    public IVoiceCapture CreateCapture() => new MicrophoneCapture();
    public IVoicePlayback CreatePlayback() => new OpusPlayback();
}
