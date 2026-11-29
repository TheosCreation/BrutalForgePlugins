using System.Text;
using Brutal.RakNetApi;
using BrutalForge.Runtime.Networking;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Networking.RakNet;

public sealed class RakNetPlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => NetworkTransport.Register(new RakNetTransportFactory());
}

public sealed class RakNetTransportFactory : INetworkTransportFactory
{
    public INetworkTransport Listen(ushort port, ushort capacity = 8, string bindAddress = "127.0.0.1") => new Peer(port, capacity, null, bindAddress);
    public INetworkTransport Connect(string host, ushort port) => new Peer(port, 1, host);

    private sealed unsafe class Peer : INetworkTransport, INetworkMediaTransport
    {
        private RakPeerInstance peer;
        private readonly Dictionary<ulong, AddressOrGUID> connections = [];
        private bool disposed;
        public bool Connected => connections.Count > 0;

        public Peer(ushort port, ushort capacity, string? host, string bindAddress = "127.0.0.1")
        {
            peer = RakNetLibrary.CreateInstance();
            var socket = new SocketDescriptor(host == null ? port : (ushort)0);
            if (host == null) socket.SetHostAddress(bindAddress);
            var startup = peer.Startup(capacity, new Span<SocketDescriptor>(ref socket));
            if (startup != StartupResult.RaknetStarted)
            {
                peer.Dispose();
                throw new IOException($"RakNet startup failed on port {port}: {startup}");
            }
            if (host == null) peer.SetMaximumIncomingConnections(capacity);
            else peer.Connect(Encoding.UTF8.GetBytes(host), port, default, null);
        }

        public void Poll(Action<byte[]> receive)
            => PollEvents(message =>
            {
                if (message.Kind == NetworkEventKind.Data) receive(message.Data);
                else if (message.Kind is NetworkEventKind.ConnectionFailed or NetworkEventKind.Disconnected)
                    throw new IOException($"RakNet connection ended: {message.Kind}");
            });

        public void PollEvents(Action<NetworkEvent> receive)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            for (var packet = peer.Receive(); packet != null; packet = peer.Receive())
            {
                try
                {
                    if (packet->Length == 0) continue;
                    var id = (DefaultMessageIDTypes)packet->Data[0];
                    if (id is DefaultMessageIDTypes.ConnectionRequestAccepted or DefaultMessageIDTypes.NewIncomingConnection)
                    {
                        connections[packet->Guid.G] = new AddressOrGUID(packet->SystemAddress);
                        receive(new(NetworkEventKind.Connected, packet->Guid.G, []));
                    }
                    else if (id == DefaultMessageIDTypes.UserPacketEnum)
                        receive(new(NetworkEventKind.Data, packet->Guid.G, new ReadOnlySpan<byte>(packet->Data + 1, checked((int)packet->Length - 1)).ToArray()));
                    else if (id is DefaultMessageIDTypes.ConnectionAttemptFailed or DefaultMessageIDTypes.NoFreeIncomingConnections)
                        receive(new(NetworkEventKind.ConnectionFailed, packet->Guid.G, []));
                    else if (id is DefaultMessageIDTypes.ConnectionLost or DefaultMessageIDTypes.DisconnectionNotification)
                    {
                        connections.Remove(packet->Guid.G);
                        receive(new(NetworkEventKind.Disconnected, packet->Guid.G, []));
                    }
                }
                finally { peer.DeallocatePacket(packet); }
            }
        }

        public void Send(ReadOnlySpan<byte> packet)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (packet.Length > 65535) throw new ArgumentOutOfRangeException(nameof(packet));
            byte[] data = new byte[packet.Length + 1];
            data[0] = (byte)DefaultMessageIDTypes.UserPacketEnum;
            packet.CopyTo(data.AsSpan(1));
            foreach (var address in connections.Values)
                peer.Send(data, PacketPriority.HighPriority, PacketReliability.ReliableOrdered, 0, address, false);
        }

        public void SendTo(ulong peerId, ReadOnlySpan<byte> packet)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (packet.Length > 65535) throw new ArgumentOutOfRangeException(nameof(packet));
            if (!connections.TryGetValue(peerId, out var address)) return;
            byte[] data = new byte[packet.Length + 1];
            data[0] = (byte)DefaultMessageIDTypes.UserPacketEnum;
            packet.CopyTo(data.AsSpan(1));
            peer.Send(data, PacketPriority.HighPriority, PacketReliability.ReliableOrdered, 0, address, false);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            peer.Shutdown(100);
            peer.Dispose();
            connections.Clear();
        }
        public void SendMedia(ReadOnlySpan<byte> packet)
        {
            foreach (var id in connections.Keys) SendMediaTo(id, packet);
        }
        public void SendMediaTo(ulong peerId, ReadOnlySpan<byte> packet)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (packet.Length > 1200) throw new ArgumentOutOfRangeException(nameof(packet));
            if (!connections.TryGetValue(peerId, out var address)) return;
            var data = new byte[packet.Length + 1];
            data[0] = (byte)DefaultMessageIDTypes.UserPacketEnum;
            packet.CopyTo(data.AsSpan(1));
            peer.Send(data, PacketPriority.HighPriority, PacketReliability.Unreliable, 1, address, false);
        }
    }
}
