namespace BrutalForge.Networking;

public enum NetworkEventKind { Connected, Data, Disconnected, ConnectionFailed }
public sealed record NetworkEvent(NetworkEventKind Kind, ulong PeerId, byte[] Data);

/// <summary>Packet transport supplied by a networking plugin. Poll and send on the owning simulation thread.</summary>
public interface INetworkTransport : IDisposable
{
    bool Connected { get; }
    void Poll(Action<byte[]> receive);
    void PollEvents(Action<NetworkEvent> receive);
    void Send(ReadOnlySpan<byte> packet);
    void SendTo(ulong peerId, ReadOnlySpan<byte> packet);
}

/// <summary>Optional loss-tolerant delivery for short-lived media packets, independent of reliable gameplay traffic.</summary>
public interface INetworkMediaTransport
{
    void SendMedia(ReadOnlySpan<byte> packet);
    void SendMediaTo(ulong peerId, ReadOnlySpan<byte> packet);
}

public interface INetworkTransportFactory
{
    INetworkTransport Listen(ushort port, ushort capacity = 8, string bindAddress = "127.0.0.1");
    INetworkTransport Connect(string host, ushort port);
}

public static class NetworkTransport
{
    public static INetworkTransportFactory? Factory { get; private set; }
    public static void Register(INetworkTransportFactory factory) => Factory = factory;
}
