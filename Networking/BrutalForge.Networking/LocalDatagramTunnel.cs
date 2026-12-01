using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace BrutalForge.Networking;

/// <summary>Bridges a datagram carrier to a loopback RakNet client or a separate loopback game server.</summary>
public sealed class LocalDatagramTunnel<TPeer> : IDisposable where TPeer : notnull
{
    public const int MaxPayload = 1200;
    private readonly Action<TPeer, byte[]> send;
    private readonly object gate = new();
    private readonly ushort? serverPort;
    private readonly UdpClient local = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly ConcurrentDictionary<TPeer, UdpClient> bridges = [];
    private readonly ConcurrentBag<Task> tasks = [];
    private readonly CancellationTokenSource stop = new();
    private IPEndPoint? localPeer;
    private int disposed;
    public ushort LocalPort => (ushort)((IPEndPoint)local.Client.LocalEndPoint!).Port;
    public string? Error
    {
        get; private set;
    }
    public LocalDatagramTunnel(ushort? serverPort, Action<TPeer, byte[]> send)
    {
        this.serverPort = serverPort;
        this.send = send;
        if (!serverPort.HasValue)
            tasks.Add(Read(local, default!, false));
    }
    private async Task Read(UdpClient socket, TPeer peer, bool bridge)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var packet = await socket.ReceiveAsync(stop.Token);
                // Dropping larger MTU probes makes RakNet negotiate a carrier-safe datagram size.
                if (packet.Buffer.Length > MaxPayload)
                    continue;
                if (!bridge)
                {
                    if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address))
                        continue;
                    localPeer ??= packet.RemoteEndPoint;
                    if (!localPeer.Equals(packet.RemoteEndPoint))
                        continue;
                }
                send(peer, packet.Buffer);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            if (!stop.IsCancellationRequested && !bridge)
                Error = "Local network connection ended: " + error.Message;
        }
    }
    public void Receive(TPeer peer, byte[] data)
    {
        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0 || data.Length is < 1 or > MaxPayload)
                return;
            if (serverPort.HasValue)
            {
                if (!bridges.TryGetValue(peer, out var bridge))
                {
                    if (bridges.Count >= 7)
                        return;
                    bridge = new(AddressFamily.InterNetwork);
                    bridge.Connect(IPAddress.Loopback, serverPort.Value);
                    bridges[peer] = bridge;
                    tasks.Add(Read(bridge, peer, true));
                }
                bridge.Send(data);
            }
            else if (localPeer != null)
                local.Send(data, localPeer);
        }
    }
    public void Remove(TPeer peer)
    {
        lock (gate)
        if (bridges.TryRemove(peer, out var bridge))
            bridge.Dispose();
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            stop.Cancel();
            local.Dispose();
            foreach (var bridge in bridges.Values)
                bridge.Dispose();
            _ = Task.WhenAll(tasks).ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
        }
    }
}
