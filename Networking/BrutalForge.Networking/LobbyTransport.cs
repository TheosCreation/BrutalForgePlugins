namespace BrutalForge.Networking;

/// <summary>A hosted room and its local RakNet tunnel. Dispose leaves the room and stops forwarding.</summary>
public interface ILobbyConnection : IDisposable
{
    string Code { get; }
    ushort LocalPort { get; }
    string? Error { get; }
}

public interface ILobbyTransportFactory
{
    Task<ILobbyConnection> HostAsync(Uri service, ushort serverPort, CancellationToken cancellation);
    Task<ILobbyConnection> JoinAsync(Uri service, string code, CancellationToken cancellation);
}

public interface ILobbyInvites
{
    void InviteFriends();
}

public static class LobbyTransport
{
    private static readonly Dictionary<string,ILobbyTransportFactory> providers = new(StringComparer.OrdinalIgnoreCase);
    public static ILobbyTransportFactory? Factory { get; private set; }
    public static void Register(ILobbyTransportFactory factory) => Factory = factory;
    public static void Register(string id,ILobbyTransportFactory factory) => providers[id]=factory;
    public static ILobbyTransportFactory? Find(string id) => providers.GetValueOrDefault(id);
    public static event Action<string>? JoinRequested;
    public static void RequestJoin(string code) => JoinRequested?.Invoke(code);
}
