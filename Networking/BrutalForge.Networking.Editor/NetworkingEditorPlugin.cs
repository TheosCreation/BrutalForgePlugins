using System.Globalization;
using BrutalForge.Editor.Contracts;

namespace BrutalForge.Networking.Editor;

/// <summary>
/// Editor entry point of the Multiplayer plugin: the Two Players Play modes, and the network options every Play start
/// passes to the player (<see cref="NetworkLaunch"/>).
/// </summary>
public sealed class NetworkingEditorPlugin : IEditorPlugin
{
    public string Name => "Multiplayer";

    public void Initialize(EditorPluginContext context) => context.RegisterPlayLaunch?.Invoke(new TwoPlayerLaunch());
}

/// <summary>
/// Two Players: Connected embeds player one in the editor and opens player two in its own window, both joined through a
/// dedicated server when the game declares one (otherwise player one hosts). Two Players: Independent opens two
/// standalone players. Standalone Play gets the same options so a game with a server opens its menu.
/// </summary>
public sealed class TwoPlayerLaunch : IPlayLaunchExtension
{
    public const string Connected = "Two Players: Connected", Independent = "Two Players: Independent";
    public IReadOnlyList<string> Modes { get; } = [Connected, Independent];

    public void Configure(PlayLaunch launch)
    {
        var connected = launch.Mode == Connected;
        var server = launch.ServerExecutable;
        var port = Random.Shared.Next(30000, 60000).ToString(CultureInfo.InvariantCulture);
        var arguments = launch.PlayerArguments;
        arguments.Add(NetworkLaunch.ModeOption);
        arguments.Add(connected ? server == null ? "host" : "join" : launch.Mode == PlayLaunch.Standalone && server != null ? "menu" : "standalone");
        var modeIndex = arguments.Count - 1;
        arguments.Add(NetworkLaunch.PortOption);
        arguments.Add(port);
        if (server != null)
        {
            arguments.AddRange([NetworkLaunch.ServerExecutableOption, server, NetworkLaunch.ServerProjectOption, launch.ProjectFile]);
            if (connected)
                launch.Processes.Add(new("Server", server, ["--project", launch.ProjectFile, "--scene", launch.ScenePath, "--port", port,
                    "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture)], NetworkLaunch.ServerReadyPrefix));
        }
        if (!connected && launch.Mode != Independent)
            return;
        var second = arguments.ToList();
        second[modeIndex] = connected ? "join" : "standalone";
        launch.Players.Add(new("Player 2", launch.PlayerExecutable, second));
    }
}
