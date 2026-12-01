using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Networking;

/// <summary>
/// Runtime entry point of the Multiplayer plugin. The plugin supplies contracts only (<see cref="NetworkTransport"/>,
/// <see cref="LobbyTransport"/>, <see cref="ServerBus"/>); a transport plugin such as BRUTAL RakNet registers the
/// implementation that actually carries packets.
/// </summary>
public sealed class NetworkingPlugin : IEnginePlugin
{
    /// <summary>Nothing to register: transports and lobby providers register themselves when their plugins load.</summary>
    public void Initialize(PluginContext context)
    {
    }
}

/// <summary>Command-line options the editor's Play modes pass to players and dedicated servers.</summary>
public static class NetworkLaunch
{
    /// <summary>Player option: <c>standalone</c>, <c>menu</c>, <c>host</c> or <c>join</c>.</summary>
    public const string ModeOption = "--network-mode";
    /// <summary>Player option: the localhost port shared by host, server and clients.</summary>
    public const string PortOption = "--network-port";
    /// <summary>Player option: the dedicated server executable a player may start for private standalone play.</summary>
    public const string ServerExecutableOption = "--server-executable";
    /// <summary>Player option: the game.project.json that server loads.</summary>
    public const string ServerProjectOption = "--server-project-file";
    /// <summary>A dedicated server prints this prefix followed by its port on standard output once it accepts connections.</summary>
    public const string ServerReadyPrefix = "BRUTALFORGE_SERVER_READY ";
}
