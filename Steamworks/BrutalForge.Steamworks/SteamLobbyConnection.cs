using BrutalForge.Runtime.Networking;

namespace BrutalForge.Steamworks;

internal sealed class SteamLobbyConnection : ILobbyConnection, ILobbyInvites
{
    private readonly SteamLobbies owner;
    private readonly LocalDatagramTunnel<ulong> tunnel;
    private int disposed;
    internal SteamRoom Room
    {
        get;
    }
    internal bool Hosting
    {
        get;
    }
    internal HashSet<ulong> Peers { get; } = [];
    internal string? Failure;
    internal bool Disposed => Volatile.Read(ref disposed) != 0;
    public string Code => Room.Code;
    public ushort LocalPort => tunnel.LocalPort;
    public string? Error => Failure ?? tunnel.Error;
    internal SteamLobbyConnection(SteamLobbies owner, SteamRoom room, ushort? serverPort)
    {
        this.owner = owner;
        Room = room;
        Hosting = serverPort.HasValue;
        tunnel = new(serverPort, (peer, data) => owner.Send(this, Hosting ? peer : Room.Owner, data));
    }
    internal void Receive(ulong peer, byte[] data) => tunnel.Receive(peer, data);
    internal void Remove(ulong peer) => tunnel.Remove(peer);
    public void InviteFriends() => owner.InviteFriends(this);
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        tunnel.Dispose();
        owner.Release(this);
    }
}
