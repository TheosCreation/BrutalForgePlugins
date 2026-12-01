using System.Text.Json;
using BrutalForge.Runtime.Assets;
using BrutalForge.Runtime.Events;

namespace BrutalForge.Networking;

public sealed record ServerBusPacket(string Event, JsonElement Payload);
public readonly record struct ServerEvent<T>(ulong PeerId, T Value);

/// <summary>Typed network-event boundary. Only explicitly registered event IDs can cross it.</summary>
/// <remarks>The transport supplies peer identity to Receive; payloads never choose their sender or a CLR type.</remarks>
public sealed class ServerBus : IDisposable
{
    private readonly JsonSerializerOptions json = AssetReferenceSerialization.Options();
    private readonly EventBus events = new("ServerBus");
    private readonly Dictionary<Type, string> ids = [];
    private readonly Dictionary<string, Action<ulong, JsonElement>> readers = new(StringComparer.Ordinal);
    private bool disposed;
    public event Action<ServerBusPacket>? Sending;

    public void Register<T>(string id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (ids.ContainsKey(typeof(T)) || readers.ContainsKey(id)) throw new InvalidOperationException($"Server event '{id}' is already registered.");
        ids.Add(typeof(T), id);
        readers.Add(id, (peer, payload) =>
        {
            var value = payload.Deserialize<T>(json);
            if (value is null) throw new JsonException($"Empty server event '{id}'.");
            events.Publish(new ServerEvent<T>(peer, value));
        });
    }

    public void Publish<T>(T request)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ids.TryGetValue(typeof(T), out var id)) throw new InvalidOperationException($"Register server event {typeof(T).Name} before publishing it.");
        Sending?.Invoke(new(id, JsonSerializer.SerializeToElement(request, json)));
    }

    public IDisposable Subscribe<T>(Action<ServerEvent<T>> handler)
    {
        if (!ids.ContainsKey(typeof(T))) throw new InvalidOperationException($"Register server event {typeof(T).Name} before subscribing to it.");
        return events.Listen(handler);
    }

    public bool Receive(ulong peerId, ServerBusPacket packet)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (packet == null || packet.Event == null || !readers.TryGetValue(packet.Event, out var read)) return false;
        if (packet.Payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return false;
        try { read(peerId, packet.Payload); return true; }
        catch (JsonException) { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; Sending = null; events.Dispose(); ids.Clear(); readers.Clear();
    }
}
