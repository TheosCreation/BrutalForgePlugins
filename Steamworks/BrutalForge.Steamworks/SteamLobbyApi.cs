using System.Diagnostics;
using System.Runtime.InteropServices;
using Steamworks;
using BrutalForge.Runtime.Networking;

namespace BrutalForge.Steamworks;

/// <summary>All SDK calls and callbacks run on the Steam player thread. Datagram callbacks never own native message memory.</summary>
internal sealed class SteamLobbyApi : ISteamLobbyApi
{
    private const int Channel = 48210;
    private const string ScopeKey = "bf.scope", CodeKey = "bf.code", OwnerKey = "bf.host", VersionKey = "bf.wire", ClosedKey = "bf.closed";
    private readonly List<IRequest> requests = [];
    private readonly IntPtr[] incoming = new IntPtr[64];
    private readonly Callback<SteamNetworkingMessagesSessionRequest_t> sessionRequest;
    private readonly Callback<SteamNetworkingMessagesSessionFailed_t> sessionFailed;
    private readonly Callback<GameLobbyJoinRequested_t> joinRequested;
    private readonly Callback<LobbyDataUpdate_t> lobbyData;
    private readonly HashSet<ulong> invitations = [];
    private bool networkingStarted;
    public ulong UserId => SteamUser.GetSteamID().m_SteamID;
    public event Action<ulong, byte[]>? Packet;
    public event Action<ulong>? SessionRequested;
    public event Action<ulong, string>? SessionFailed;
    public event Action<SteamRoom>? Invite;
    public SteamLobbyApi()
    {
        sessionRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(value => SessionRequested?.Invoke(value.m_identityRemote.GetSteamID64()));
        sessionFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(value => SessionFailed?.Invoke(value.m_info.m_identityRemote.GetSteamID64(), "Steam networking session ended."));
        joinRequested = Callback<GameLobbyJoinRequested_t>.Create(value =>
        {
            invitations.Add(value.m_steamIDLobby.m_SteamID);
            if (!SteamMatchmaking.RequestLobbyData(value.m_steamIDLobby))
                invitations.Remove(value.m_steamIDLobby.m_SteamID);
        });
        lobbyData = Callback<LobbyDataUpdate_t>.Create(value =>
        {
            if (invitations.Remove(value.m_ulSteamIDLobby) && value.m_bSuccess != 0)
                Invite?.Invoke(Read(value.m_ulSteamIDLobby));
        });
    }
    public void Create(string scope, string code, Action<SteamRoom?, Exception?> done)
        => Call<LobbyCreated_t>(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, 8), (value, error) =>
        {
            if (error != null)
            {
                done(null, error);
                return;
            }
            if (value.m_eResult != EResult.k_EResultOK)
            {
                done(null, new IOException("Steam could not create a room: " + value.m_eResult));
                return;
            }
            var id = new CSteamID(value.m_ulSteamIDLobby);
            var metadata = new Dictionary<string, string>
            {
                [ScopeKey] = scope,
                [CodeKey] = code,
                [OwnerKey] = UserId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [VersionKey] = "1",
                [ClosedKey] = "0"
            };
            if (metadata.Any(pair => !SteamMatchmaking.SetLobbyData(id, pair.Key, pair.Value)))
            {
                Leave(id.m_SteamID);
                done(null, new IOException("Steam could not publish the room code."));
                return;
            }
            SteamMatchmaking.SetLobbyJoinable(id, true);
            done(new(id.m_SteamID, UserId, code, scope), null);
        });
    public void Find(string scope, string code, Action<SteamRoom?, Exception?> done)
    {
        SteamMatchmaking.AddRequestLobbyListStringFilter(ScopeKey, scope, ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListStringFilter(CodeKey, code, ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListStringFilter(VersionKey, "1", ELobbyComparison.k_ELobbyComparisonEqual);
        SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
        SteamMatchmaking.AddRequestLobbyListResultCountFilter(2);
        Call<LobbyMatchList_t>(SteamMatchmaking.RequestLobbyList(), (value, error) =>
        {
            if (error != null)
            {
                done(null, error);
                return;
            }
            if (value.m_nLobbiesMatching != 1)
            {
                done(null, new IOException(value.m_nLobbiesMatching == 0 ? "Room not found. Check the code and try again." : "Room code is ambiguous. Ask the host to create a new room."));
                return;
            }
            done(Read(SteamMatchmaking.GetLobbyByIndex(0).m_SteamID), null);
        });
    }
    public void Join(ulong lobby, Action<SteamRoom?, Exception?> done)
        => Call<LobbyEnter_t>(SteamMatchmaking.JoinLobby(new(lobby)), (value, error) =>
        {
            if (error != null)
            {
                done(null, error);
                return;
            }
            if (value.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                done(null, new IOException("Steam could not join this room. It may be full or closed."));
                return;
            }
            done(Read(value.m_ulSteamIDLobby), null);
        });
    public SteamRoom Read(ulong lobby)
    {
        var id = new CSteamID(lobby);
        ulong.TryParse(SteamMatchmaking.GetLobbyData(id, OwnerKey), out var advertised);
        var actual = SteamMatchmaking.GetLobbyOwner(id).m_SteamID;
        return new(lobby, actual == 0 ? advertised : actual, SteamMatchmaking.GetLobbyData(id, CodeKey), SteamMatchmaking.GetLobbyData(id, ScopeKey),
            SteamMatchmaking.GetLobbyData(id, ClosedKey) == "1" || actual != 0 && actual != advertised);
    }
    public IReadOnlyList<ulong> Members(ulong lobby)
        => Enumerable.Range(0, Math.Clamp(SteamMatchmaking.GetNumLobbyMembers(new(lobby)), 0, 8))
            .Select(index => SteamMatchmaking.GetLobbyMemberByIndex(new(lobby), index).m_SteamID).ToArray();
    public void Leave(ulong lobby)
    {
        var id = new CSteamID(lobby);
        if (SteamMatchmaking.GetLobbyOwner(id).m_SteamID == UserId)
        {
            SteamMatchmaking.SetLobbyJoinable(id, false);
            SteamMatchmaking.SetLobbyData(id, ClosedKey, "1");
        }
        SteamMatchmaking.LeaveLobby(id);
    }
    private static SteamNetworkingIdentity Identity(ulong peer)
    {
        var id = new SteamNetworkingIdentity();
        id.SetSteamID64(peer);
        return id;
    }
    public void Accept(ulong peer)
    {
        var id = Identity(peer);
        SteamNetworkingMessages.AcceptSessionWithUser(ref id);
    }
    public void Close(ulong peer)
    {
        var id = Identity(peer);
        SteamNetworkingMessages.CloseSessionWithUser(ref id);
    }
    public unsafe void Send(ulong peer, byte[] data)
    {
        var id = Identity(peer);
        // RakNet provides ordered/reliable gameplay delivery itself; voice must remain loss-tolerant.
        fixed (byte* bytes = data)
        {
            var result = SteamNetworkingMessages.SendMessageToUser(ref id, (IntPtr)bytes, (uint)data.Length, Constants.k_nSteamNetworkingSend_Unreliable, Channel);
            if (result is not (EResult.k_EResultOK or EResult.k_EResultLimitExceeded))
                SessionFailed?.Invoke(peer, "Steam could not send network data: " + result);
        }
    }
    public void InviteFriends(ulong lobby) => SteamFriends.ActivateGameOverlayInviteDialog(new(lobby));
    public void Update()
    {
        foreach (var request in requests.ToArray())
            if (request.Finished || request.Expire())
            {
                requests.Remove(request);
                request.Dispose();
            }
        if (!networkingStarted)
            return;
        for (var batch = 0; batch < 4; batch++)
        {
            var count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, incoming, incoming.Length);
            for (var index = 0; index < count; index++)
            {
                var pointer = incoming[index];
                try
                {
                    var message = Marshal.PtrToStructure<SteamNetworkingMessage_t>(pointer);
                    if (message.m_cbSize is < 1 or > LocalDatagramTunnel<ulong>.MaxPayload)
                        continue;
                    var bytes = new byte[message.m_cbSize];
                    Marshal.Copy(message.m_pData, bytes, 0, bytes.Length);
                    Packet?.Invoke(message.m_identityPeer.GetSteamID64(), bytes);
                }
                finally { SteamNetworkingMessage_t.Release(pointer); }
            }
            if (count < incoming.Length)
                break;
        }
    }
    private void Call<T>(SteamAPICall_t call, Action<T, Exception?> done) where T : struct
    {
        if (!networkingStarted)
        {
            SteamNetworkingUtils.InitRelayNetworkAccess();
            networkingStarted = true;
        }
        if (call.m_SteamAPICall == 0)
        {
            done(default, new IOException("Steam rejected the lobby request."));
            return;
        }
        requests.Add(new Request<T>(call, done));
    }
    public void Dispose()
    {
        foreach (var request in requests.ToArray())
            request.Dispose();
        requests.Clear();
        sessionRequest.Dispose();
        sessionFailed.Dispose();
        joinRequested.Dispose();
        lobbyData.Dispose();
    }
    private interface IRequest : IDisposable
    {
        bool Finished
        {
            get;
        }
        bool Expire();
    }
    private sealed class Request<T> : IRequest where T : struct
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private readonly CallResult<T> callback;
        private readonly Action<T, Exception?> done;
        public bool Finished
        {
            get; private set;
        }
        public Request(SteamAPICall_t call, Action<T, Exception?> done)
        {
            this.done = done;
            callback = CallResult<T>.Create((value, failed) => Complete(value, failed ? new IOException("Steam lobby request failed.") : null));
            callback.Set(call);
        }
        private void Complete(T value, Exception? error)
        {
            if (Finished)
                return;
            Finished = true;
            done(value, error);
        }
        public bool Expire()
        {
            if (Stopwatch.GetElapsedTime(started).TotalSeconds > 25)
                Complete(default, new TimeoutException("Steam lobby request timed out."));
            return Finished;
        }
        public void Dispose()
        {
            callback.Dispose();
            Complete(default, new OperationCanceledException("Steam session ended."));
        }
    }
}
