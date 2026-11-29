# BrutalForge Plugins

Optional plugins for the [BrutalForge](https://github.com/TheosCreation/BrutalForge) engine.
Clone this repository into the engine checkout's `Plugins` folder, which the engine ignores:

```powershell
git clone https://github.com/TheosCreation/BrutalForge
cd BrutalForge
git clone https://github.com/TheosCreation/BrutalForgePlugins Plugins
./tools/Update-Workspace.ps1   # writes BrutalForge.Workspace.slnx with the engine and every plugin
```

Projects reference the engine through relative paths (`../../../Engine/...`), so the folder
must be named `Plugins` and sit directly inside the engine checkout.

## Plugins

| Folder | Id | Version | Description |
| --- | --- | --- | --- |
| [Audio.Fmod](Audio.Fmod) | `brutalforge.audio.fmod` | 1.1.0 | Optional FMOD Core audio backend. Add your FMOD runtime from your SDK after installation; the package does not contain it. |
| [Audio.SteamAudio](Audio.SteamAudio) | `brutalforge.audio.steamaudio` | 1.1.0 | Steam Audio acoustics for FMOD/OpenAL: HRTF, acoustic geometry, probe baking, occlusion, transmission and baked reverb. |
| [Csg](Csg) | `brutalforge.csg` | 1.0.0 | CSG brushes with boolean operations, editor-time baking and TrenchBroom-style editing. |
| [Networking.RakNet](Networking.RakNet) | `brutalforge.networking.raknet` | 1.0.0 | Reliable ordered UDP transport through BRUTAL RakNet. |
| [Networking.Relay](Networking.Relay) | `brutalforge.networking.relay` | 1.0.0 | Short room codes and outbound UDP tunnels for RakNet clients, plus the self-hosted `BrutalForge.LobbyRelay` service. |
| [Physics.Box3D](Physics.Box3D) | `brutalforge.physics.box3d` | 1.0.0 | Optional Box3D 3D physics backend, with Windows x64 and Linux x64 native runtimes. |
| [Steamworks](Steamworks) | `brutalforge.steamworks` | 1.3.0 | Steam identity, overlay, achievements, leaderboards, lobbies, networking and SteamPipe publishing. Supply `steam_api64.dll` for runtime support. |
| [Terrain](Terrain) | `brutalforge.terrain` | 1.0.0 | Low-poly sculptable heightfield terrain with vertex colour painting and static collision. |
| [Voice.Opus](Voice.Opus) | `brutalforge.voice.opus` | 1.0.0 | Push-to-talk microphone capture and positional Opus voice playback. |

## Layout

Each plugin folder holds everything for that plugin:

- `BrutalForge.<Area>`: the runtime assembly, its `plugin.json` manifest and any `ThirdParty` files.
- `BrutalForge.<Area>.Editor`: the optional editor assembly (menus, tools, inspectors).
- `Tests/`: the plugin's executable checks.
- `README.md`: the plugin's documentation.

`tools/` holds the packaging scripts. `tools/Build-PluginPackages.ps1` (run automatically by
engine editor builds when this repository is present) writes every plugin's `.bfplugin`
archive and catalog entry into the engine's `Engine/PackageRegistry`. Plugins with native
runtimes have a dedicated `tools/Build-<Plugin>Package.ps1`; the rest use the engine's generic
`tools/Build-PluginPackage.ps1`.

## New plugins

Use **New BrutalForge Plugin…** in Rider (from the engine's `tools/BrutalForge.Rider`) or
`dotnet run --project Engine/BrutalForge.Cli -- new-plugin BrutalForge.<Area> Plugins`
from the engine folder. Either creates `<Area>/BrutalForge.<Area>` and
`<Area>/BrutalForge.<Area>.Editor` here from the engine's plugin template.