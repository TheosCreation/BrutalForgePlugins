# Opus Voice

Windows microphone capture and 48 kHz mono Opus voice for BrutalForge. This is an optional engine plugin; gameplay and server assemblies do not reference its implementation.

- Concentus 2.2.2 encodes 20 ms frames at 24 kbit/s.
- NAudio.WinMM 2.2.1 captures the default Windows recording device. The microphone opens only while push-to-talk is held and closes on release, focus loss, menu entry or disconnect.
- Each speaker has a bounded reorder buffer, short prefill, duplicate rejection, packet-loss concealment and silence on prolonged underrun.
- Runtime `AudioEngine.PlayStream` feeds the normal positional mixer. OpenAL supports spatial streams directly. With Steam Audio installed, the same stream receives HRTF, wall occlusion, transmission and reflections from the scene's configured acoustics.
- FMOD supports live positional mono streams directly too, including source movement, effects-bus gain and pause. When Steam Audio is enabled, FMOD clocks its processed stereo output instead, so acoustics follow the same path as OpenAL. The installed FMOD native runtime is preserved when updating plugin packages.
- RakNet's optional `INetworkMediaTransport` sends binary `VoicePacket` envelopes using unreliable delivery on channel 1, separate from reliable gameplay packets. Speaker identity is assigned by the server, which enforces proximity, packet size, sequence and rate limits.

A game binds push-to-talk (for example V or controller right bumper, `PushToTalk` in the Input Actions asset) and chooses a voice radius such as 20 metres. A green microphone and TRANSMITTING badge appears at the bottom-left while microphone capture is active. It uses `IVoiceCapture.Transmitting`, so failed capture does not show a false active indicator. The indicator is an ordinary native UI prefab in the game; the game exposes voice/microphone status to it. The standalone scene host registers its live `AudioEngine` in scene services; proximity voice uses that same engine for capture readiness and playback. Plain offline GameModule scenes do not capture voice. Use headphones when testing two local clients; this version does not include echo cancellation, noise suppression, a device picker or a voice-activation mode.

Build and install all required plugin updates:

```powershell
pwsh -File Plugins/tools/Build-VoicePackage.ps1 -Configuration AttackValidation -InstallWalkingSim
dotnet run --project Plugins/Voice.Opus/Tests/Voice.Checks/Voice.Checks.csproj -c AttackValidation
dotnet run --project Plugins/Voice.Opus/Tests/Voice.Checks/Voice.Checks.csproj -c AttackValidation -- --fmod-runtime Games/WalkingSim/Packages/Installed/brutalforge.audio.fmod/1.1.0/fmod.dll

dotnet run --project Games/WalkingSim/tools/ClientValidate/WalkingSim.ClientValidate.csproj -c AttackValidation -- --player-audio-test
```

The package carries the Concentus and NAudio license notices. Codec and audio tests use generated PCM; microphone hardware/permission checks require holding push-to-talk in a running player. The standalone audio check runs the actual `ScenePlayer` host and verifies service registration and live-stream consumption without opening a microphone or building the Player project.
