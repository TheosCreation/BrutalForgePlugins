# BrutalForge Plugins

Optional plugins for the [BrutalForge](https://deviousdevs.co.nz/brutalforge/) engine by [Devious Devs](https://deviousdevs.co.nz/) ([source](https://github.com/TheosCreation/BrutalForge), [documentation](https://deviousdevs.co.nz/brutalforge/docs/)).
Clone this repository into the engine checkout's `Plugins` folder, which the engine ignores:

```powershell
git clone https://github.com/TheosCreation/BrutalForge
cd BrutalForge
.\Setup.bat   # clones this repository into Plugins/, installs the Rider plugin, writes BrutalForge.slnx
# or by hand:
git clone https://github.com/TheosCreation/BrutalForgePlugins Plugins
./tools/Update-Workspace.ps1
```

Projects reference the engine through relative paths (`../../../Engine/...`), so the folder
must be named `Plugins` and sit directly inside the engine checkout.

## Plugins

| Folder | Id | Version | Description |
| --- | --- | --- | --- |
| [Audio.Fmod](Audio.Fmod) | `brutalforge.audio.fmod` | 1.1.0 | Optional FMOD Core audio backend. Add your FMOD runtime from your SDK after installation; the package does not contain it. |
| [Audio.SteamAudio](Audio.SteamAudio) | `brutalforge.audio.steamaudio` | 1.1.0 | Steam Audio acoustics for FMOD/OpenAL: HRTF, acoustic geometry, probe baking, occlusion, transmission and baked reverb. |
| [Csg](Csg) | `brutalforge.csg` | 1.0.0 | CSG brushes with boolean operations, editor-time baking and TrenchBroom-style editing. |
| [EpicOnlineServices](EpicOnlineServices) | `brutalforge.epiconlineservices` | 1.0.0 | Epic Games Store sign-in, overlay, achievements, stats, leaderboards, cloud saves and Build Patch Tool uploads. Supply `EOSSDK-Win64-Shipping.dll` for runtime support. |
| [Networking](Networking) | `brutalforge.networking` | 1.0.0 | Multiplayer: transport and lobby contracts, typed server events, local tunnels and the editor's two-player Play modes. Needs a transport such as RakNet. |
| [Networking.RakNet](Networking.RakNet) | `brutalforge.networking.raknet` | 1.0.0 | Reliable ordered UDP transport through BRUTAL RakNet. |
| [Networking.Relay](Networking.Relay) | `brutalforge.networking.relay` | 1.0.0 | Short room codes and outbound UDP tunnels for RakNet clients, plus the self-hosted `BrutalForge.LobbyRelay` service. |
| [Physics.Box3D](Physics.Box3D) | `brutalforge.physics.box3d` | 1.0.0 | Optional Box3D 3D physics backend, with Windows x64 and Linux x64 native runtimes. |
| [Steamworks](Steamworks) | `brutalforge.steamworks` | 1.3.1 | Steam identity, overlay, achievements, leaderboards, lobbies, networking and SteamPipe publishing. Supply `steam_api64.dll` for runtime support. |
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
archive and catalog entry into the engine checkout's `.build/PackageRegistry` (the editor's "Local build" registry). Plugins with native
runtimes have a dedicated `tools/Build-<Plugin>Package.ps1`; the rest use the engine's generic
`tools/Build-PluginPackage.ps1`.

## New plugins

Use **New BrutalForge Plugin…** in Rider (from the engine's `tools/BrutalForge.Rider`) or
`dotnet run --project Engine/BrutalForge.Cli -- new-plugin BrutalForge.<Area> Plugins`
from the engine folder. Either creates `<Area>/BrutalForge.<Area>` and
`<Area>/BrutalForge.<Area>.Editor` here from the engine's plugin template.

Plugins can be pure C#, wrap NuGet packages or wrap C/C++ libraries; see
[Create a plugin](https://github.com/TheosCreation/BrutalForge#create-a-plugin) in the engine README.

## Installing plugins in the editor

Every BrutalForge editor lists the plugins from this repository and from the community list in
**Project > Package Manager**, with no setup: the engine's `Engine/PackageRegistry/registries.json`
points at the latest release here and at `community.json`.

## Publishing (maintainers)

Official packages are published as a GitHub Release whose assets are every `.bfplugin` plus
`catalog.json`. Editors read `https://github.com/TheosCreation/BrutalForgePlugins/releases/latest/download/catalog.json`
and download packages beside it, so the newest release is what everyone sees.

- **Automatically:** push to `master` or push a tag such as `v2026.12.1`. You can also run **Release plugins**
  from the Actions tab. It checks out the engine, builds the packages and publishes the catalog. Plugins that
  need a local BRUTAL source checkout (Box3D, Steam Audio, Voice) are skipped there.
- **From a maintainer machine** (all plugins): run `Plugins/tools/Build-PluginPackages.ps1 -Configuration Release`
  from the engine folder, then create a release and attach every file in the engine's
  `.build/PackageRegistry` folder (`catalog.json` and the `.bfplugin` files).

Bump a plugin's `version` in its `plugin.json` whenever its package changes.

## Community plugins

`community.json` lists plugins made by anyone, and everyone's Package Manager shows them, marked as
community plugins. To add yours:

1. Build the package: `./tools/Build-PluginPackage.ps1 -Plugin Plugins/<Area>/<Name>` from the engine
   folder writes `.build/PackageRegistry/<id>-<version>.bfplugin`.
2. Publish it as an asset of a GitHub release in your own repository.
3. Get its checksum: `(Get-FileHash <file>.bfplugin -Algorithm SHA256).Hash.ToLower()`.
4. Open a pull request that adds an entry to `community.json` (copy the fields from your `plugin.json`):

```json
{
  "id": "yourname.water",
  "version": "1.0.0",
  "name": "Water",
  "description": "Animated water surfaces with buoyancy.",
  "author": "Your Name",
  "license": "MIT",
  "category": "Rendering",
  "apiVersion": 1,
  "entryAssembly": "YourName.Water.dll",
  "entryType": "YourName.Water.WaterRuntimePlugin",
  "editorAssembly": "YourName.Water.Editor.dll",
  "platforms": ["win-x64", "linux-x64"],
  "repository": "https://github.com/yourname/brutalforge-water",
  "downloadUrl": "https://github.com/yourname/brutalforge-water/releases/download/v1.0.0/yourname.water-1.0.0.bfplugin",
  "sha256": "<64 hex characters>"
}
```

The **Validate community plugins** check downloads the package and confirms the checksum, that its
`plugin.json` matches the entry, and that the id is unique and does not use the reserved
`brutalforge.` prefix. To release a new version, update your entry's `version`, `downloadUrl` and
`sha256` in another pull request. Run the same check locally with
`pwsh tools/Test-CommunityRegistry.ps1`.

Users can also add your repository directly as a registry (Package Manager > Registries, `owner/repo`)
if its latest release has a `catalog.json` beside the package.
