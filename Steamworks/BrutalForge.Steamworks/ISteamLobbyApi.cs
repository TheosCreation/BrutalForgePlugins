namespace BrutalForge.Steamworks;

internal sealed record SteamRoom(ulong Id, ulong Owner, string Code, string Scope, bool Closed = false);

/// <summary>Steam SDK boundary, allowing lobby and datagram behavior to be verified without live accounts.</summary>
internal interface ISteamLobbyApi : IDisposable
{
    ulong UserId
    {
        get;
    }
    event Action<ulong, byte[]>? Packet;
    event Action<ulong>? SessionRequested;
    event Action<ulong, string>? SessionFailed;
    event Action<SteamRoom>? Invite;
    void Create(string scope, string code, Action<SteamRoom?, Exception?> done);
    void Find(string scope, string code, Action<SteamRoom?, Exception?> done);
    void Join(ulong lobby, Action<SteamRoom?, Exception?> done);
    SteamRoom Read(ulong lobby);
    IReadOnlyList<ulong> Members(ulong lobby);
    void Leave(ulong lobby);
    void Accept(ulong peer);
    void Close(ulong peer);
    void Send(ulong peer, byte[] data);
    void InviteFriends(ulong lobby);
    void Update();
}
