using System.Collections.Concurrent;
using System.Security.Cryptography;
using BrutalForge.Runtime.Networking;

namespace BrutalForge.Steamworks;

/// <summary>Owns one Steam lobby. SDK work is confined to Update; UDP workers only queue datagrams.</summary>
internal sealed class SteamLobbies : IDisposable
{
    private readonly ISteamLobbyApi api;
    private readonly string scope;
    private readonly ConcurrentQueue<Action> commands = [];
    private readonly ConcurrentQueue<(SteamLobbyConnection Connection, ulong Peer, byte[] Data)> outgoing = [];
    private readonly Queue<Operation> waiting = [];
    private readonly ConcurrentDictionary<Operation, byte> operations = [];
    private readonly Dictionary<ulong, long> requesting = [];
    private SteamLobbyConnection? active;
    private Operation? opening;
    private Operation? awaitingPeer;
    private long peerStarted, lastHello;
    private int queuedPackets;
    private bool disposed;
    private sealed class Operation : IDisposable
    {
        public readonly ushort? Port;
        public readonly string Code;
        public readonly TaskCompletionSource<ILobbyConnection> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration registration;
        public Operation(ushort? port, string code, CancellationToken cancellation)
        {
            Port = port;
            Code = code;
            registration = cancellation.Register(() => Completion.TrySetCanceled(cancellation));
        }
        public void Dispose() => registration.Dispose();
    }
    public SteamLobbies(ISteamLobbyApi api, string scope)
    {
        this.api = api;
        this.scope = scope;
        api.Packet += Receive;
        api.SessionRequested += RequestSession;
        api.SessionFailed += FailSession;
        api.Invite += OnInvite;
    }
    public Task<ILobbyConnection> Host(ushort port, CancellationToken cancellation)
        => Enqueue(port, CreateCode(), cancellation);
    public Task<ILobbyConnection> Join(string code, CancellationToken cancellation)
    {
        code = Normalize(code);
        if (code.Length != 8 || !code.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Enter an eight-character room code.");
        return Enqueue(null, code, cancellation);
    }
    private Task<ILobbyConnection> Enqueue(ushort? port, string code, CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var operation = new Operation(port, code, cancellation);
        operations.TryAdd(operation, 0);
        commands.Enqueue(() => waiting.Enqueue(operation));
        return operation.Completion.Task;
    }
    public static string Normalize(string code) => new(code.ToUpperInvariant().Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray());
    private static string CreateCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return new string(Enumerable.Range(0, 8).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
    }
    private bool Pending(Operation operation) => !disposed && ReferenceEquals(opening, operation) && !operation.Completion.Task.IsCompleted;
    private void Complete(Operation operation, SteamRoom? room, Exception? error)
    {
        if (!Pending(operation))
        {
            if (room != null)
                api.Leave(room.Id);
        }
        else if (error != null)
            operation.Completion.TrySetException(error);
        else if (room == null || room.Closed || room.Scope != scope || room.Code != operation.Code || room.Owner == 0)
        {
            if (room != null)
                api.Leave(room.Id);
            operation.Completion.TrySetException(new IOException("This Steam room is closed or incompatible."));
        }
        else
        {
            try
            {
                active = new(this, room, operation.Port);
                RefreshPeers();
                if (!operation.Port.HasValue)
                {
                    awaitingPeer = operation;
                    peerStarted = Environment.TickCount64;
                    lastHello = 0;
                    return;
                }
                if (!operation.Completion.TrySetResult(active))
                {
                    active.Dispose();
                    ReleaseNow(active);
                }
            }
            catch (Exception failure)
            {
                if (active is { } connection)
                {
                    connection.Dispose();
                    active = null;
                }
                api.Leave(room.Id);
                operation.Completion.TrySetException(failure);
            }
        }
        if (ReferenceEquals(opening, operation))
            opening = null;
        operation.Dispose();
        operations.TryRemove(operation, out _);
    }
    private void Begin(Operation operation)
    {
        opening = operation;
        if (operation.Port.HasValue)
            api.Create(scope, operation.Code, (room, error) => Complete(operation, room, error));
        else
            api.Find(scope, operation.Code, (found, error) =>
        {
            if (!Pending(operation))
            {
                Complete(operation, null, null);
                return;
            }
            if (error != null || found == null)
            {
                Complete(operation, null, error ?? new IOException("Room not found."));
                return;
            }
            if (found.Owner == api.UserId)
            {
                Complete(operation, null, new IOException("Use a different Steam account on another device to join your own room."));
                return;
            }
            if (found.Scope != scope || found.Code != operation.Code || found.Closed)
            {
                Complete(operation, null, new IOException("This Steam room is closed or incompatible."));
                return;
            }
            api.Join(found.Id, (room, joinError) =>
            {
                if (room != null && room.Owner != found.Owner)
                {
                    api.Leave(room.Id);
                    Complete(operation, null, new IOException("The host left this room."));
                }
                else
                    Complete(operation, room, joinError);
            });
        });
    }
    private void RefreshPeers()
    {
        if (active == null || active.Disposed)
            return;
        var room = api.Read(active.Room.Id);
        if (room.Closed || room.Owner != active.Room.Owner)
        {
            active.Failure = "The host left this room.";
            return;
        }
        var members = api.Members(room.Id).Where(peer => peer != api.UserId).ToHashSet();
        if (!active.Hosting)
            members.IntersectWith([room.Owner]);
        foreach (var departed in active.Peers.Except(members).ToArray())
        {
            active.Remove(departed);
            api.Close(departed);
        }
        active.Peers.Clear();
        active.Peers.UnionWith(members);
    }
    private bool Allowed(ulong peer) => active is { Disposed: false } && active.Error == null && active.Peers.Contains(peer);
    private void RequestSession(ulong peer)
    {
        if (peer == 0)
            return;
        if (requesting.Count >= 32)
        {
            api.Close(peer);
            return;
        }
        requesting.TryAdd(peer, Environment.TickCount64);
    }
    private void Receive(ulong peer, byte[] data)
    {
        if (!Allowed(peer) || data.Length is < 1 or > LocalDatagramTunnel<ulong>.MaxPayload)
            return;
        if (data.Length == 5 && data.AsSpan(0, 4).SequenceEqual("BFSP"u8))
        {
            if (data[4] == 1 && active!.Hosting)
                api.Send(peer, [66, 70, 83, 80, 2]);
            else if (data[4] == 2 && !active!.Hosting && awaitingPeer is { } operation)
            {
                if (!operation.Completion.TrySetResult(active))
                {
                    active.Dispose();
                    ReleaseNow(active);
                }
                awaitingPeer = null;
                if (ReferenceEquals(opening, operation))
                    opening = null;
                operation.Dispose();
                operations.TryRemove(operation, out _);
            }
            return;
        }
        try
        {
            active!.Receive(peer, data);
        }
        catch (Exception error) when (error is System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            active!.Failure = "Local game connection ended: " + error.Message;
        }
    }
    private void FailSession(ulong peer, string message)
    {
        if (!Allowed(peer))
            return;
        if (!active!.Hosting)
            active.Failure = message;
        else
        {
            active.Remove(peer);
            api.Close(peer);
        }
    }
    private void OnInvite(SteamRoom room)
    {
        if (room.Scope == scope && !room.Closed && room.Code.Length == 8)
            LobbyTransport.RequestJoin(room.Code);
    }
    internal void Send(SteamLobbyConnection connection, ulong peer, byte[] data)
    {
        if (disposed || connection.Disposed || data.Length > LocalDatagramTunnel<ulong>.MaxPayload)
            return;
        if (Interlocked.Increment(ref queuedPackets) > 2048)
        {
            Interlocked.Decrement(ref queuedPackets);
            return;
        }
        outgoing.Enqueue((connection, peer, data));
    }
    internal void InviteFriends(SteamLobbyConnection connection)
        => commands.Enqueue(() => { if (ReferenceEquals(active, connection) && !connection.Disposed) api.InviteFriends(connection.Room.Id); });
    internal void Release(SteamLobbyConnection connection)
    {
        if (disposed)
            return;
        commands.Enqueue(() => ReleaseNow(connection));
    }
    private void ReleaseNow(SteamLobbyConnection connection)
    {
        if (!ReferenceEquals(active, connection))
            return;
        foreach (var peer in connection.Peers)
            api.Close(peer);
        api.Leave(connection.Room.Id);
        active = null;
        requesting.Clear();
    }
    public void Update()
    {
        if (disposed)
            return;
        for (var count = 0; count < 128 && commands.TryDequeue(out var command); count++)
            command();
        api.Update();
        RefreshPeers();
        foreach (var (peer, started) in requesting.ToArray())
        {
            if (Allowed(peer))
            {
                api.Accept(peer);
                requesting.Remove(peer);
            }
            else if (Environment.TickCount64 - started > 5000)
            {
                api.Close(peer);
                requesting.Remove(peer);
            }
        }
        if (awaitingPeer is { } connecting && active is { } connection)
        {
            if (connecting.Completion.Task.IsCompleted || connection.Error != null || Environment.TickCount64 - peerStarted > 20000)
            {
                connecting.Completion.TrySetException(new IOException(connection.Error ?? "Steam could not establish a connection to the host."));
                connection.Dispose();
                ReleaseNow(connection);
                awaitingPeer = null;
                opening = null;
                connecting.Dispose();
                operations.TryRemove(connecting, out _);
            }
            else if (Environment.TickCount64 - lastHello >= 500)
            {
                lastHello = Environment.TickCount64;
                // Establish Steam's route before RakNet begins its own shorter connection handshake.
                api.Send(connection.Room.Owner, [66, 70, 83, 80, 1]);
            }
        }
        while (opening == null && waiting.TryDequeue(out var operation))
        {
            if (operation.Completion.Task.IsCompleted)
            {
                operation.Dispose();
                operations.TryRemove(operation, out _);
                continue;
            }
            if (active is { Disposed: false })
            {
                operation.Completion.TrySetException(new InvalidOperationException("Leave the current Steam room before joining another."));
                operation.Dispose();
                operations.TryRemove(operation, out _);
                continue;
            }
            try
            {
                Begin(operation);
            }
            catch (Exception error) { Complete(operation, null, error); }
        }
        for (var count = 0; count < 256 && outgoing.TryDequeue(out var packet); count++)
        {
            Interlocked.Decrement(ref queuedPackets);
            if (ReferenceEquals(active, packet.Connection) && Allowed(packet.Peer))
                api.Send(packet.Peer, packet.Data);
        }
    }
    public void Dispose()
    {
        if (disposed)
            return;
        if (active is { } connection)
        {
            connection.Dispose();
            ReleaseNow(connection);
        }
        disposed = true;
        foreach (var operation in operations.Keys)
        {
            operation.Completion.TrySetCanceled();
            operation.Dispose();
        }
        operations.Clear();
        waiting.Clear();
        if (opening is { } pending)
        {
            pending.Completion.TrySetCanceled();
            pending.Dispose();
        }
        api.Packet -= Receive;
        api.SessionRequested -= RequestSession;
        api.SessionFailed -= FailSession;
        api.Invite -= OnInvite;
        api.Dispose();
        while (commands.TryDequeue(out _))
        {
        }
        while (outgoing.TryDequeue(out _))
        {
        }
    }
}
