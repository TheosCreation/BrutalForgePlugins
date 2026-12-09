# Optional Steamworks package

Install Steamworks in the editor's Package Manager. Use **Add runtime** to select
`steam_api64.dll` from your Steamworks SDK; the package stays disabled until then.
Currently supports Windows x64 clients.

Open **Player Settings > Steamworks** to edit the shared App ID, runtime enabled flag,
restart-through-Steam flag and lobby namespace. Use **Save Player Settings** or **Revert**.
Settings are stored in `ProjectSettings/steamworks.json`:

```json
{ "appId": 480, "enabled": true, "restartThroughSteam": false, "lobbyNamespace": "MyStudio.MyGame" }
```

480 is Valve's development test application. Use your own App ID for your game.
Enable `restartThroughSteam` for Steam distribution if Steam should relaunch the
game when launched directly. The player exits when a relaunch is requested.
Launch with Steam running and an account licensed for the configured application.
The engine does not generate or ship `steam_appid.txt`.

The generic scene player and game players start a Steam session, pump
callbacks once per rendered frame (also while paused), and dispose on exit.
Editor previews and headless scene checks do not start Steam. Custom players use
`using var steam = SteamServices.StartSession(projectRoot)`, exit if
`SteamServices.RestartRequested`, and call `SteamServices.Update()` each frame.
Use these APIs on the player thread. An unavailable Steam client leaves the game
playable; inspect `SteamServices.LastError` and the runtime log for failures.

Games only reference `BrutalForge.Runtime.Platform`:

```csharp
var steam = SteamServices.Current;
if (steam?.StatsReady == true && steam.UnlockAchievement("FIRST_WIN"))
    steam.StoreStats();
steam?.SetRichPresence("status", "Exploring");
```

Achievements and stats must exist in your Steamworks application configuration.
Wait for `StatsReady` before writing; `StoreStats` submits changes asynchronously.
The boolean result indicates submission, not confirmed server persistence.
The API also exposes identity, overlay events, DLC ownership and binary cloud
file reads/writes. Steam Cloud must be enabled for your application. Inventory
and Steam dedicated-server registration are outside this integration.

## Workshop

`ISteamClient.Workshop` exposes community/subscription/published queries, previews,
installation progress, subscriptions, downloads, item creation and public updates.
The optional plugin owns Steam UGC callbacks, timeout handling and query handles;
game code depends only on the runtime `ISteamWorkshop` contract. Invoke operations
on the Steam callback thread and continue calling `SteamServices.Update()` while
tasks are pending. Upload results report whether the user must accept Steam's
Workshop legal agreement. The game chooses when to create or submit content.

Each game decides how its own UI presents Workshop items.

## Multiplayer (1.1.0)

The plugin registers the `steam` provider with the runtime's `LobbyTransport`.
Steam lobbies store eight-character room codes, scoped by `lobbyNamespace` and
wire version. Joining also accepts lowercase codes, spaces and hyphens. Overlay
friend invites use the same join flow through `LobbyTransport.JoinRequested`.
An active connection implements `ILobbyInvites` to open Steam's invite dialog.

Steam Networking Messages carries raw RakNet datagrams over Steam's P2P/Steam
Datagram Relay network. No public lobby service URL or router forwarding is
needed for this provider. The adapter uses unreliable messages: RakNet retains
gameplay reliability and its separate lossy voice channel. A loopback UDP tunnel
connects each Steam peer to the existing, separate authoritative server process.
The hosting game client remains an ordinary client; the server does not use the
Steam client API or require another Steam account.

SDK work and callbacks run on the player thread. UDP workers enqueue bounded
packets, and guests wait for a Steam route handshake before starting RakNet's
shorter connection handshake. Membership checks restrict host traffic to lobby
members and guest traffic to the original host. Host departure closes the room;
host migration is not supported. Room codes identify rooms, not private passwords.

Both PCs need Steam running, separate signed-in accounts, and access to the same
configured App ID. App ID 480 is for development; use your game's App ID before
release. Direct local multiplayer remains independent of Steam and is the path
for two development clients on one Steam account.

`Games/Tests/SteamMultiplayer.Checks` exercises real RakNet, game-server movement,
doors and voice with a simulated Steam API boundary. It also checks either host,
membership, invites, cancellation and shutdown. It does not verify Valve's live
relay. `ClientValidate --steam-plugin-test` checks installed-plugin loading and
unavailable-Steam handling; `--steam-live-smoke` additionally creates a live lobby
when Steam is available. Test actual relay traffic using two Steam accounts on
two PCs, preferably on different networks.

`ISteamClient.Leaderboards` provides asynchronous global, friends and around-user
downloads and serialized keep-best time submissions. Results carry the actual
global rank, Steam ID, persona name, millisecond score, difficulty detail and self
flag. Continue pumping player callbacks while requests are pending. Requests time
out and cancel on session shutdown. Boards are found by exact API name; the plugin
does not create or rename boards in your Steam backend.
Uploads queue under [Valve's limits](https://partner.steamgames.com/doc/api/ISteamUserStats#UploadLeaderboardScore)
of one outstanding call and ten submissions per ten minutes. Keep the game open
to finish queued submissions; session shutdown cancels pending work.

Board names are chosen by the game; for example `<clean scene name>_Normal_Any%`
and `<clean scene name>_Normal_PRank`, with difficulty stored as the entry detail.
Offline best times can be saved locally and labeled as local; they are not uploaded
automatically on reconnection.

Plugin 1.0.2 adds `ISteamLeaderboardPaging.DownloadPage` with the full entry count
and next rank, plus cached RGBA Steam avatars through `GetAvatar`. Global pages
are fetched in ranges of 100; friends downloads retain all friends before paging.
Both the results list and each unlocked level card have a mouse-wheel scroll view
and draggable scrollbar. Approaching the bottom loads the next page until the
entire board is available. Only visible rows render avatars; absent/loading avatars
use a placeholder. Each board/category/filter retains its own scroll position.

Publishing enabled plugins copies the adapter, managed wrapper, supplied native
runtime and Steam settings. Disabling/removing the package keeps Steam out of the
published game's plugin dependencies. Restart the player after package changes.
Rebuild package archives with `Plugins/tools/Build-PluginPackages.ps1`.
To rebuild only Steam and install it into the local multiplayer sample game, run
`Plugins/tools/Build-SteamworksPackage.ps1 -InstallWalkingSim`. The registry archive does
not include Valve's native runtime; installation uses the developer-supplied SDK
1.61 runtime, or an explicit `-NativeRuntime` path.

The Heathen Unity implementation was inspected for lifecycle patterns; no Heathen
source or Unity dependencies are included.

The Windows adapter pins Steamworks.NET 2025.161.0 to Steamworks SDK 1.61.
Stats are ready after initialization because Steam synchronizes them before game
startup; the removed `RequestCurrentStats` entry point is never invoked.
The original game's SDK 1.61 `steam_api64.dll` matches this release.

## Optional editor publishing (1.2.0)

Steamworks includes the editor publishing extension. No separate publishing plugin is needed.
In **Player Settings > Steamworks**, enable **Configure optional Steam publishing** to edit
Windows/Linux depot IDs, SteamCMD path, build account, beta branch and build description.
Use **Auto-find SteamCMD** to check PATH, project tools, SDK folders and common install locations.
If it is not found, use **Browse...** to select `steamcmd.exe`, or enter the path directly.
Both buttons fill the path field; use **Save Player Settings** to persist it.
The shared Steamworks App ID is used for uploads; publishing never stores another App ID.
Leave publishing unconfigured when using only runtime Steam features. Partial publishing
settings can be saved; validation runs when an upload is requested.

Use **Sign in to SteamCMD...** in Player Settings to open an interactive window for the configured
account and SteamCMD installation. The separate sign-in window explicitly asks for your password
with masked input, then starts SteamCMD with fresh credentials so it can request Steam Guard.
This bypasses the cached-token attempt that can fail with Access Denied without prompting.
Type `quit` after login
succeeds, then retry publishing. The editor never receives your password or Steam Guard code.
Preserve SteamCMD's cached login.
Passwords are never stored in project settings. Open **File > Build Player**, tick Windows and/or Linux and **Steam**, then click **Build and Upload**. The window remembers this setup; **File > Build Again** repeats it.
A successful Windows build is required before upload. A blank branch uploads only; a named beta
branch sets the build live there. Release the default branch through Steamworks.
Linux and combined Windows/Linux publishing remain visible but disabled.
SteamPipe logs/manifests live beside build output under `.steampipe`. PDBs,
`DoNotIncludeWhenShipping` and `steam_appid.txt` are excluded from the depot.

Legacy `ProjectSettings/steam-publishing.json` settings migrate into the optional `publishing`
object in `steamworks.json`. An existing nonzero Steamworks App ID takes precedence.
The legacy file is retained as `.migrated` and is not imported again.
Install/update Steamworks and restart the editor to load its settings section and build commands.

Build package: `pwsh -NoProfile -File Plugins/tools/Build-SteamworksPackage.ps1`.
Publishing checks: `dotnet run --project Plugins/Steamworks/Tests/SteamPublishing.Checks -c AttackValidation`.
SteamPipe documentation: https://partner.steamgames.com/doc/sdk/uploading?l=english

SteamCMD stdout and stderr stream live into the editor Console during uploads. Background uploads
first try cached credentials. If SteamCMD rejects login, Build + Publish automatically opens
the same masked-password sign-in window. Complete Steam Guard, then type `quit` in SteamCMD;
the window closes and the upload retries once using the existing Windows build. Cancelling
sign-in stops publishing. Valid cached credentials skip the prompt. Other upload failures do
not open sign-in. Passwords and Steam Guard input
are handled only in the separate sign-in window; neither is sent to the editor Console.
