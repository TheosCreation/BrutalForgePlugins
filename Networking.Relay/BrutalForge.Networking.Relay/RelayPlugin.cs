using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using BrutalForge.Runtime.Networking;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Networking.Relay;

public sealed class RelayPlugin : IEnginePlugin
{
    public void Initialize(PluginContext context) => LobbyTransport.Register(new RelayFactory());
}

public sealed class RelayFactory : ILobbyTransportFactory
{
    private static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    public Task<ILobbyConnection> HostAsync(Uri service, ushort serverPort, CancellationToken cancellation)
        => Open(service, "v1/rooms", serverPort, cancellation);
    public Task<ILobbyConnection> JoinAsync(Uri service, string code, CancellationToken cancellation)
    {
        code = RelayProtocol.NormalizeCode(code);
        if (code.Length != 8 || !code.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Enter an eight-character join code.");
        return Open(service, "v1/rooms/" + code + "/join", null, cancellation);
    }
    private static async Task<ILobbyConnection> Open(Uri service, string path, ushort? serverPort, CancellationToken cancellation)
    {
        var baseUri = new Uri(service.AbsoluteUri.TrimEnd('/') + "/");
        using var response = await http.PostAsync(new Uri(baseUri, path), null, cancellation);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new IOException("Room not found. Check the code or ask the host to create a new room.");
        if (response.StatusCode == HttpStatusCode.Conflict) throw new IOException("This room is full.");
        response.EnsureSuccessStatusCode();
        var ticket = await response.Content.ReadFromJsonAsync<RoomTicket>(cancellation) ?? throw new IOException("Empty lobby response.");
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(service.Host, cancellation);
            var address = addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                ?? throw new IOException("The lobby service needs an IPv4 address.");
            return await RelayConnection.Open(ticket, new(address, ticket.UdpPort), serverPort, baseUri, cancellation);
        }
        catch
        {
            await Leave(baseUri, ticket.Token);
            throw;
        }
    }
    internal static async Task Leave(Uri service, Guid token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(service, "v1/session"));
            request.Headers.Authorization = new("Bearer", token.ToString("N"));
            using var response = await http.SendAsync(request);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { }
    }
}

/// <summary>Datagram-only tunnel: RakNet retains ownership of reliability and voice packets remain loss-tolerant.</summary>
internal sealed class RelayConnection : ILobbyConnection
{
    private readonly RoomTicket ticket;
    private readonly Uri service;
    private readonly ushort? serverPort;
    private readonly UdpClient relay = new(AddressFamily.InterNetwork);
    private readonly UdpClient local = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly ConcurrentDictionary<Guid, UdpClient> bridges = [];
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<Task> tasks = [];
    private IPEndPoint? localPeer;
    private long lastAck=Environment.TickCount64;
    private int disposed;
    public string Code => ticket.Code;
    public ushort LocalPort => (ushort)((IPEndPoint)local.Client.LocalEndPoint!).Port;
    public string? Error { get; private set; }
    private RelayConnection(RoomTicket ticket, IPEndPoint endpoint, ushort? serverPort, Uri service)
    {
        this.ticket = ticket; this.serverPort = serverPort; this.service = service;
        relay.Connect(endpoint);
        tasks.Add(Guard(ReceiveRelay)); tasks.Add(Guard(Heartbeat));
        if (!serverPort.HasValue) tasks.Add(Guard(ReceiveLocal));
    }
    public static async Task<ILobbyConnection> Open(RoomTicket ticket, IPEndPoint endpoint, ushort? serverPort, Uri service, CancellationToken cancellation)
    {
        var connection = new RelayConnection(ticket, endpoint, serverPort, service);
        try { await connection.ready.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellation); return connection; }
        catch { connection.Dispose(); throw; }
    }
    private async Task Guard(Func<Task> work, bool fatal=true)
    {
        try { await work(); }
        catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            if (stop.IsCancellationRequested || !fatal) return;
            Error = "Relay connection ended: " + error.Message;
            ready.TrySetException(new IOException(Error));
        }
    }
    private async Task Heartbeat()
    {
        while (!stop.IsCancellationRequested)
        {
            if(Environment.TickCount64-lastAck>10000) { Error="Relay service timed out."; return; }
            await relay.SendAsync(RelayProtocol.Encode(ticket.Token, default, []), stop.Token);
            await Task.Delay(1000, stop.Token);
        }
    }
    private async Task ReceiveLocal()
    {
        while (!stop.IsCancellationRequested)
        {
            var packet = await local.ReceiveAsync(stop.Token);
            if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address) || packet.Buffer.Length > RelayProtocol.MaxDatagram - RelayProtocol.HeaderSize) continue;
            localPeer ??= packet.RemoteEndPoint;
            if (!localPeer.Equals(packet.RemoteEndPoint)) continue;
            await relay.SendAsync(RelayProtocol.Encode(ticket.Token, default, packet.Buffer), stop.Token);
        }
    }
    private async Task ReceiveRelay()
    {
        while (!stop.IsCancellationRequested)
        {
            var packet = await relay.ReceiveAsync(stop.Token);
            if (!RelayProtocol.TryRead(packet.Buffer, out var token, out var peer) || token != ticket.Token) continue;
            if (packet.Buffer.Length == RelayProtocol.HeaderSize)
            {
                if(peer==new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff")) { Error="The host closed this room."; return; }
                if(peer!=Guid.Empty && bridges.TryRemove(peer,out var departed)) departed.Dispose();
                if(peer==Guid.Empty) { lastAck=Environment.TickCount64; ready.TrySetResult(); }
                continue;
            }
            var payload = packet.Buffer.AsMemory(RelayProtocol.HeaderSize);
            if (serverPort.HasValue)
            {
                if (!bridges.TryGetValue(peer, out var bridge))
                {
                    if (bridges.Count >= 7) continue;
                    bridge = new UdpClient(AddressFamily.InterNetwork);
                    bridge.Connect(IPAddress.Loopback, serverPort.Value);
                    bridges[peer] = bridge;
                    _ = Guard(() => ReceiveBridge(peer, bridge), false);
                }
                await bridge.SendAsync(payload, stop.Token);
            }
            else if (localPeer != null) await local.SendAsync(payload, localPeer, stop.Token);
        }
    }
    private async Task ReceiveBridge(Guid peer, UdpClient bridge)
    {
        while (!stop.IsCancellationRequested)
        {
            var packet = await bridge.ReceiveAsync(stop.Token);
            if (packet.Buffer.Length <= RelayProtocol.MaxDatagram - RelayProtocol.HeaderSize)
                await relay.SendAsync(RelayProtocol.Encode(ticket.Token, peer, packet.Buffer), stop.Token);
        }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel(); relay.Dispose(); local.Dispose();
        foreach (var bridge in bridges.Values) bridge.Dispose();
        _ = Task.WhenAll(tasks).ContinueWith(_ => stop.Dispose(),TaskScheduler.Default);
        _ = RelayFactory.Leave(service, ticket.Token);
    }
}
