// Shared wire contract compiled by the plugin and standalone relay service.
#if LOBBY_SERVICE
namespace BrutalForge.LobbyRelay.Wire;
#else
namespace BrutalForge.Networking.Relay;
#endif

public sealed record RoomTicket(string Code, Guid Token, int UdpPort);

public static class RelayProtocol
{
    public const int HeaderSize = 36;
    // Drop larger RakNet MTU probes so it negotiates a tunnel-safe size, including this envelope.
    public const int MaxDatagram = 1236;
    public static byte[] Encode(Guid token, Guid peer, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxDatagram - HeaderSize) throw new ArgumentOutOfRangeException(nameof(payload));
        var data = new byte[HeaderSize + payload.Length];
        "BFR1"u8.CopyTo(data); token.TryWriteBytes(data.AsSpan(4)); peer.TryWriteBytes(data.AsSpan(20));
        payload.CopyTo(data.AsSpan(HeaderSize)); return data;
    }
    public static bool TryRead(ReadOnlySpan<byte> data, out Guid token, out Guid peer)
    {
        token = peer = default;
        if (data.Length is < HeaderSize or > MaxDatagram || !data.StartsWith("BFR1"u8)) return false;
        token = new(data.Slice(4,16)); peer = new(data.Slice(20,16)); return true;
    }
    public static string NormalizeCode(string code) => new(code.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
}
