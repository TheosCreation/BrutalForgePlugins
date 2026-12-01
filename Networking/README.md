# Multiplayer

Generic multiplayer layer for BrutalForge (`brutalforge.networking`). It defines what a networked game talks to and
leaves carrying packets to a transport plugin, such as [BRUTAL RakNet](../Networking.RakNet), the
[Hosted Lobby Relay](../Networking.Relay) or [Steamworks](../Steamworks) lobbies.

- `NetworkTransport` / `INetworkTransport`: packet transport a transport plugin registers (`NetworkTransport.Register`).
- `LobbyTransport` / `ILobbyTransportFactory`: room hosting and joining providers.
- `ServerBus`: typed network events; only registered event ids cross it.
- `LocalDatagramTunnel`: bridges a datagram carrier to a loopback client or local server.
- `NetworkLaunch`: the command-line options Play passes to players and servers.

Games reference `BrutalForge.Networking` and install this plugin plus a transport. Transport plugins list
`"dependencies": ["brutalforge.networking"]` in their `plugin.json`, so this plugin loads first and they share its types.

## Editor

`BrutalForge.Networking.Editor` adds **Two Players: Connected** and **Two Players: Independent** to Project > Play Mode.
Player one is embedded in the editor; player two opens in its own window. Connected mode starts the game's dedicated
server (the `server` project in `game.project.json`) and waits for it to print `NetworkLaunch.ServerReadyPrefix`
and its port; without a server, player one hosts. Every Play also passes `--network-mode`, `--network-port`,
`--server-executable` and `--server-project-file` to the player. Stop closes every player and server Play started.
