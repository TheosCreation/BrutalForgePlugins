# Steam Audio acoustics plugin

Steam Audio 4.8.1 augments the engine's existing OpenAL or FMOD backend.
It does not register another audio backend or open an output device.
The selected backend consumes processed stereo PCM through IAudioStreamBackend.
NAudio is not used or packaged.

## Authoring

1. Install and enable Steam Audio 1.1.0 in the project package manager. Restart the editor/player after changing enabled plugins.
2. Keep OpenAL selected, or install FMOD Audio 1.1.0 and attach your licensed fmod.dll before selecting FMOD. Older FMOD plugin versions lack the PCM stream hook.
3. Add one AcousticWorld component to the scene.
4. Add AcousticGeometry to static mesh entities or their parents. Configure three absorption bands, scattering, and transmission.
5. Add AcousticProbeVolume entities in empty playable space. Size and Spacing define a regular local-space probe grid; entity transforms position the grid.
6. Select AcousticWorld and press Bake Acoustics. Baking runs in the background against a scene snapshot.
7. Save the scene after baking. BakedData references the .bfacoustics file relative to the project's asset root.
8. Run with headphones. Positional audio automatically receives HRTF and acoustic processing. Existing AudioSource authoring and AudioEvents playback remain the source workflow.

Primitive boxes and imported static render meshes are exported with world transforms.
Unmarked or disabled geometry is excluded. Probe placement is explicit: keep probes out of walls.
The bake stores native scene geometry and native parametric reflection probe data atomically.
It does not alter source scene geometry. Rebake after changing geometry, materials, or probes.

## Runtime

The enabled plugin attaches to AudioEngine without changing BackendId.
OpenAL Soft and FMOD own their devices and pull the PCM stream on their audio clocks.
Steam Audio handles HRTF interpolation, distance attenuation, air absorption, volumetric occlusion,
frequency-dependent transmission, and baked three-band parametric reverb.
Occlusion samples 32 points within a 0.5 m source radius, so partial cover attenuates only the blocked portion.
Occlusion and three-band transmission follow changes with a 120 ms exponential time constant on the audio clock.
New voices and replaced acoustic worlds initialize immediately to their first simulated obstruction.
Nonpositional audio remains stereo. Existing buses, pause, pitch, loop, volume, and moving-source behavior are retained.
Processing uses 48 kHz / 512-frame blocks and linear PCM resampling.

SceneWorld loads AcousticWorld automatically when AudioEngine and GameAssetCatalog are registered in scene services.
The generic ScenePlayer also configures it from the project asset root.
Custom hosts can call audio.ConfigureAcoustics(scene, assetRoot), LoadAcoustics(path), and ClearAcoustics().
Backend switching reloads the acoustic world. Scene teardown releases its acoustic configuration without clearing a newer scene's world.

## Scope

Windows x64. Static world geometry; moving sound sources are supported.
Baked reflections currently use parametric reverb from the nearest listening probe, with a fixed 25% wet mix.
Directional convolution reflections, dynamic geometry, pathing/diffraction, custom SOFA selection, and automatic walkable-probe generation are not wired into the editor.
The complete BRUTAL C API bindings expose those SDK facilities for future extensions.
Direct simulation supports up to 256 simultaneous sources; further voices retain HRTF and distance attenuation.
Bakes accept up to 4096 probes. Baking is asynchronous but native bake cancellation is not exposed.

## Build and validation

pwsh -File Plugins/tools/Build-SteamAudioPackage.ps1 -Configuration AttackValidation

dotnet run --project Plugins/Audio.SteamAudio/Tests/SteamAudio.Checks -c AttackValidation

Optional native FMOD validation, using your own runtime:

dotnet run --project Plugins/Audio.SteamAudio/Tests/SteamAudio.Checks -c AttackValidation -- --fmod-runtime <path-to-fmod.dll>

The checks exercise native HRTF direction/movement, output callbacks, buses, pause, loops, pitch,
tails, real geometry/probe baking, reload, occlusion, late reverb, component save/reload, and backend switching.
They do not verify subjective headphone quality or manually click editor UI.

Binding source defaults to C:/Users/Theo/Repos/BRUTAL/Brutal.SteamAudio.
Override BrutalSteamAudioSourceDir for another checkout. Local NuGet output goes to .build/packages.
The plugin bundles phonon.dll; FMOD's licensed runtime is never bundled.


### Doors and boolean openings

Static acoustic export uses all enabled CSG cutters, independent of hierarchy order. A cutter does not remove its own descendant brushes. Keep a doorway/window cutter on the fixed wall opening, separate from the animated leaf.

Add `AcousticGeometry` to the moving door leaf and enable `Dynamic`. Fit one or more box colliders to the leaf. These boxes update Steam Audio direct occlusion and transmission as the door moves; they are excluded from the static bake. Bake acoustics again after adding the opening or changing static geometry. Reflections/reverberation remain baked; moving doors do not trigger probe rebakes.
