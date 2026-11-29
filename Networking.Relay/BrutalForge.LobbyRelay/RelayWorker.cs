using System.Net;
using System.Net.Sockets;

namespace BrutalForge.LobbyRelay;

public sealed class RelayWorker(LobbyRegistry rooms,IConfiguration configuration) : BackgroundService
{
    private UdpClient? socket;
    public int Port=>socket==null?0:((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    public override Task StartAsync(CancellationToken cancellation)
    {
        socket=new(new IPEndPoint(IPAddress.Any,configuration.GetValue("Relay:UdpPort",47001)));
        return base.StartAsync(cancellation);
    }
    protected override async Task ExecuteAsync(CancellationToken cancellation)
    {
        try { await Task.WhenAll(Receive(cancellation),Send(cancellation)); }
        catch(OperationCanceledException) when(cancellation.IsCancellationRequested) { }
    }
    private async Task Receive(CancellationToken cancellation)
    {
        while(!cancellation.IsCancellationRequested)
        {
            try
            {
                var packet=await socket!.ReceiveAsync(cancellation);
                rooms.Receive(packet.Buffer,packet.RemoteEndPoint);
            }
            catch(SocketException error) when(error.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionRefused or SocketError.NetworkReset)
            { /* ICMP from a departed UDP endpoint must not stop unrelated rooms. */ }
        }
    }
    private async Task Send(CancellationToken cancellation)
    {
        while(!cancellation.IsCancellationRequested)
        {
            rooms.Expire();
            while(rooms.Pending.TryDequeue(out var packet))
                try { await socket!.SendAsync(packet.Data,packet.Endpoint,cancellation); }
                catch(SocketException) { /* One unreachable endpoint must not stop other rooms. */ }
            await Task.Delay(2,cancellation);
        }
    }
    public override void Dispose() { base.Dispose(); socket?.Dispose(); }
}
