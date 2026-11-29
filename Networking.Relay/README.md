# Hosted Lobby Relay

Optional short-code lobby and UDP relay provider for BrutalForge. The same client distribution can host or join. A host launches its separate local server process and registers an outbound relay connection; guests join by eight-character code. RakNet datagrams pass through local UDP proxies unchanged. Gameplay and Opus voice use the same relay route, without converting UDP traffic into a TCP stream.

The shared service lives in `Plugins/Networking.Relay/BrutalForge.LobbyRelay`. A public service is required for friends on different networks. Lobby HTTP and relay UDP must both be reachable; players do not need inbound port forwarding. Set the game's `ProjectSettings/multiplayer.json` to the service's public base URL before distributing the game. It is intentionally blank until a service is deployed. Local development can use `http://127.0.0.1:47000` or `--lobby-service`.

Each room has a private host token, guest tokens, heartbeats, capacity limits and idle cleanup. The service assigns peer routes, limits datagram sizes/rates and rejects cross-room targets. The host's game server remains authoritative; the local host player is an ordinary client. Losing the host closes the room; host migration is not implemented.

Build/install just this plugin (not a game client):

```powershell
pwsh -File Plugins/tools/Build-RelayPackage.ps1 -Configuration AttackValidation -InstallWalkingSim
```

## BrutalForge lobby/UDP relay

Optional self-hosted infrastructure for short-code rooms. Games can use Steam lobbies and Steam P2P/relay instead, without this service. This service is independent of a game's authoritative game server: either player's identical game distribution starts its own separate local server when hosting. The public service forwards UDP datagrams; it never simulates movement or doors.

### Local development

```powershell
dotnet run --project Plugins/Networking.Relay/BrutalForge.LobbyRelay/BrutalForge.LobbyRelay.csproj -- --urls http://127.0.0.1:47000 --Relay:UdpPort 47001
```

Set the game's `ProjectSettings/multiplayer.json`:

```json
{ "provider": "relay", "lobbyUrl": "http://127.0.0.1:47000" }
```

Or pass `--lobby-service http://127.0.0.1:47000` to a developer player. Start two players, choose Host in either, copy the eight-character code, and join from the other. The tests do this without building or publishing client executables:

```powershell
dotnet run --project Games/Tests/LobbyRelay.Checks/LobbyRelay.Checks.csproj -c AttackValidation
dotnet run --project Games/WalkingSim/tools/ClientValidate/WalkingSim.ClientValidate.csproj -c AttackValidation -- --menu-render-test
```

The first check starts a local HTTP/UDP service, uses real RakNet peers, verifies authoritative movement/doors and unreliable voice, then starts real separate game-server processes and swaps which identical client scene hosts. It also checks room/token isolation, invalid codes, capacity, host closure, menu entry and pause/resume. This is local verification, not proof of an internet route.

### Public hosting

A publicly reachable machine must run this service before friends can use room codes across networks. No public instance has been deployed by this change. On that machine, run the service behind HTTPS for its HTTP control API and expose its configured UDP port directly. For example, bind HTTP internally on `http://127.0.0.1:47000`, reverse-proxy HTTPS at `https://lobbies.example.com`, and allow inbound UDP 47001. The service's domain must resolve to that same machine's IPv4 address; the plugin sends UDP to that address and the port returned by the service. A normal HTTP reverse proxy/CDN alone does not forward these datagrams.

Set the game's `lobbyUrl` to the public HTTPS base URL, then distribute the same complete publish folder to both players. Only the relay operator needs public inbound ports. Hosting players use outbound connections and keep their local game server bound to loopback. To verify the deployment, check `/health`, then host and join from two different networks. In-memory rooms close when the host leaves, after missed heartbeats, or when the service restarts. Host migration, account authentication and persistent rooms are not implemented. UDP gameplay/voice payloads are not encrypted by this relay; HTTPS protects control requests and tickets.

Eight-character random room codes are lookup identifiers, not account credentials. Per-member private tokens select routes. Rooms are limited to eight players, have idle cleanup, HTTP request limits, UDP byte/packet limits, and a datagram cap that lets RakNet negotiate a safe tunnel MTU. The service currently supports one instance; do not load-balance HTTP and UDP across separate instances without shared room/routing state.

### Building the game later

Publish the game's Player project normally for Windows x64. A `PublishLocalHostServer` target can publish the game's server project into the nested `Server` directory. Keep that folder, assets, plugins, and project settings together. Both people receive this exact same folder; either can choose Host. `Player` still has no project/assembly dependency on `Server`; it starts the separate executable. Server implementation is intentionally included in the distribution now.
