# BRUTAL RakNet

BrutalForge transport plugin backed by Ahwoo.BRUTAL.RakNet 2026.10.2.
It needs the [Multiplayer](../Networking) plugin (`brutalforge.networking`), which owns the transport contracts.
Registering the plugin supplies `NetworkTransport.Factory` without a game dependency on this assembly.

`Listen(port, capacity)` and `Connect(host, port)` create peers. Call `Poll` on the simulation thread, then `Send` once connected.
Packets use RakNet reliable ordered delivery. Dispose peers when their scene/session stops.
`PollEvents` exposes connected/disconnected peers and packets with transport-assigned peer IDs. `SendTo` targets one peer; `Send` broadcasts.
This transport does not supply authentication, replication, matchmaking, or gameplay authority.

Build/package, optionally installing into the local multiplayer sample game:

```powershell
pwsh -File Plugins/tools/Build-RakNetPackage.ps1 -InstallWalkingSim
```

A game using it can default to standalone play through a private local server.
With the Multiplayer plugin installed, the editor's Project > Play Mode menu offers Standalone, Two Players: Connected, and Two Players: Independent.
Two-player modes embed player one in the editor and launch player two in a separate game window.
Connected mode starts a separate headless server and connects both ordinary clients to it. Independent mode starts a private server per client.
Connected mode assigns a shared localhost port automatically. Stop closes editor-owned players and servers.

Press F10 in either game to host, join localhost by port, or disconnect back to standalone.
Host, join and disconnect are ordinary game calls, so a main menu can drive them.
Both players must load the same scene. The editor launches two clients; the dedicated server accepts up to eight.
The dedicated server runs collision, movement and interaction for every player on its own fixed clock, then sends snapshots.
Keep gameplay behavior in the game assembly and private connection/authority policy in a separate server project that is excluded from client publishing. Local hosting needs a separately installed server executable.
Mouse look stays local. Remote players copy authored player meshes, with a plain box fallback. Body yaw replicates with position. Snapshots update at approximately 30 Hz.
There is no client prediction, interpolation, automatic scene transfer, or internet matchmaking.

Standalone executables accept `--network-mode standalone|host|join`, `--network-host 127.0.0.1`, and `--network-port 46000`.
