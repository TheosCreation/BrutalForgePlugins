using BrutalForge.Runtime.Networking;

namespace BrutalForge.Steamworks;

internal sealed class SteamLobbyFactory : ILobbyTransportFactory
{
    private static SteamLobbies Current => SteamServices.Current is SteamClient client ? client.Lobbies
        : throw new InvalidOperationException("Steam is unavailable. Start Steam and sign in before hosting or joining.");
    public Task<ILobbyConnection> HostAsync(Uri service, ushort serverPort, CancellationToken cancellation) => Current.Host(serverPort, cancellation);
    public Task<ILobbyConnection> JoinAsync(Uri service, string code, CancellationToken cancellation) => Current.Join(code, cancellation);
}
