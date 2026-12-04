using BrutalForge.Runtime.Plugins;

namespace BrutalForge.EpicOnlineServices;

/// <summary>One row of an Epic leaderboard.</summary>
/// <param name="UserId">The player's product user ID.</param>
/// <param name="PlayerName">Display name Epic returned with the record.</param>
/// <param name="Rank">1-based rank.</param>
/// <param name="Score">Aggregated stat value.</param>
/// <param name="IsSelf">True for the signed-in player.</param>
public sealed record EpicLeaderboardEntry(string UserId, string PlayerName, int Rank, int Score, bool IsSelf);

/// <summary>Leaderboards and the stats that feed them.</summary>
/// <remarks>
/// Epic ranks leaderboards from stats: define a stat (for a best time, aggregation MIN) and a leaderboard on that stat in the
/// Developer Portal, then submit by ingesting the stat. Tasks complete on the thread that ticks the platform.
/// </remarks>
public interface IEpicLeaderboards
{
    /// <summary>Downloads the top records of a leaderboard (Epic returns up to its service limit, normally 1000).</summary>
    Task<IReadOnlyList<EpicLeaderboardEntry>> QueryRanks(string leaderboardId);
    /// <summary>Ingests <paramref name="value"/> into a stat; leaderboards on that stat update from its aggregation.</summary>
    Task<bool> SubmitScore(string statName, int value);
}

/// <summary>A file in the player's cloud storage.</summary>
/// <param name="Name">File name (at most 64 bytes).</param>
/// <param name="Size">Stored size in bytes.</param>
/// <param name="LastModified">Server modification time, or null when Epic did not report one.</param>
public sealed record EpicCloudFile(string Name, long Size, DateTimeOffset? LastModified);

/// <summary>Per-player cloud files (Epic Player Data Storage). Needs <see cref="EpicSettings.EncryptionKey"/>.</summary>
public interface IEpicCloudStorage
{
    /// <summary>Lists the signed-in player's files.</summary>
    Task<IReadOnlyList<EpicCloudFile>> ListFiles();
    /// <summary>Downloads a file, or returns null when it does not exist.</summary>
    Task<byte[]?> ReadFile(string name);
    /// <summary>Uploads a file, replacing any previous version. Files are limited to 200 MB.</summary>
    Task WriteFile(string name, byte[] data);
    /// <summary>Deletes a file. Returns false when it did not exist.</summary>
    Task<bool> DeleteFile(string name);
}

/// <summary>A signed-in Epic Online Services session.</summary>
/// <remarks>
/// Methods may be called from any thread: native calls are queued and run in <see cref="Update"/> on the thread that ticks the
/// platform, and their tasks complete there. Calls made before sign-in finishes wait for it.
/// </remarks>
public interface IEpicClient : IDisposable
{
    /// <summary>True once the player has an Epic account and a product user ID.</summary>
    bool SignedIn { get; }
    /// <summary>Product user ID (EOS Connect), the ID leaderboards, stats, achievements and cloud files use. Empty until signed in.</summary>
    string ProductUserId { get; }
    /// <summary>Epic account ID. Empty until signed in.</summary>
    string EpicAccountId { get; }
    /// <summary>The player's Epic display name, when the launcher passed it.</summary>
    string DisplayName { get; }
    /// <summary>True while the Epic overlay takes input.</summary>
    bool OverlayActive { get; }
    /// <summary>Raised when <see cref="OverlayActive"/> changes.</summary>
    event Action<bool>? OverlayChanged;
    /// <summary>Leaderboards and stat submission.</summary>
    IEpicLeaderboards Leaderboards { get; }
    /// <summary>The player's cloud files.</summary>
    IEpicCloudStorage CloudStorage { get; }
    /// <summary>Unlocks achievements by their Developer Portal IDs. Already unlocked achievements succeed.</summary>
    Task<bool> UnlockAchievements(IReadOnlyCollection<string> achievementIds);
    /// <summary>Ingests a stat value (stats drive achievements and leaderboards).</summary>
    Task<bool> IngestStat(string statName, int amount);
    /// <summary>Ticks the platform and runs queued calls. The player calls it every frame through <see cref="PlatformServices"/>.</summary>
    void Update();
}

/// <summary>Values the Epic Games Launcher passes on the command line.</summary>
public sealed record EpicLaunchArguments
{
    /// <summary>One-time exchange code from <c>-AUTH_PASSWORD</c> (with <c>-AUTH_TYPE=exchangecode</c>).</summary>
    public string ExchangeCode { get; init; } = "";
    /// <summary>Display name from <c>-epicusername</c>.</summary>
    public string UserName { get; init; } = "";
    /// <summary>Sandbox the launcher installed from (<c>-epicsandboxid</c>).</summary>
    public string SandboxId { get; init; } = "";
    /// <summary>Deployment the launcher selected (<c>-epicdeploymentid</c>).</summary>
    public string DeploymentId { get; init; } = "";
    /// <summary>True when the launcher started this process.</summary>
    public bool FromLauncher { get; init; }

    /// <summary>Reads launcher arguments; unknown arguments are ignored.</summary>
    public static EpicLaunchArguments Parse(IEnumerable<string> arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var portal = false;
        foreach (var argument in arguments)
        {
            if (argument.Equals("-EpicPortal", StringComparison.OrdinalIgnoreCase)) { portal = true; continue; }
            if (!argument.StartsWith('-')) continue;
            var equals = argument.IndexOf('=');
            if (equals < 2) continue;
            values[argument[1..equals]] = argument[(equals + 1)..].Trim('"');
        }
        var exchange = values.GetValueOrDefault("AUTH_TYPE", "").Equals("exchangecode", StringComparison.OrdinalIgnoreCase)
            ? values.GetValueOrDefault("AUTH_PASSWORD", "") : "";
        return new()
        {
            ExchangeCode = exchange,
            UserName = values.GetValueOrDefault("epicusername", ""),
            SandboxId = values.GetValueOrDefault("epicsandboxid", ""),
            DeploymentId = values.GetValueOrDefault("epicdeploymentid", ""),
            FromLauncher = portal || exchange.Length > 0
        };
    }
}

/// <summary>Creates an <see cref="IEpicClient"/>; the plugin registers the native implementation.</summary>
public interface IEpicClientFactory
{
    /// <summary>Creates the platform and starts signing in.</summary>
    IEpicClient Create(EpicSettings settings, EpicLaunchArguments launch, string productName);
}

/// <summary>Epic Online Services bootstrap. Games read <see cref="Current"/>; the player starts and ticks the session.</summary>
public static class EpicServices
{
    private static IEpicClientFactory? factory;
    private static string? reported;

    /// <summary>The running session, or null when Epic is disabled, unconfigured or this launch does not use it.</summary>
    public static IEpicClient? Current { get; private set; }
    /// <summary>Why the last session could not start or sign in, if it failed.</summary>
    public static string? LastError { get; internal set; }

    /// <summary>Registers the native client factory (done by the plugin).</summary>
    public static void Register(IEpicClientFactory value) => factory = value;

    /// <summary>Starts a session when the plugin is enabled, <c>ProjectSettings/epic.json</c> is complete and this launch should sign in.</summary>
    public static IDisposable StartSession(string projectRoot)
    {
        if (Current != null)
            throw new InvalidOperationException("An Epic session is already running.");
        LastError = null;
        reported = null;
        PluginRuntime.Load(projectRoot);
        if (factory == null || !PluginEnabled(projectRoot))
            return new Session();
        var path = Path.Combine(projectRoot, "ProjectSettings", "epic.json");
        if (!File.Exists(path))
            return new Session();
        try
        {
            var settings = PluginJson.Read<EpicSettings>(path);
            var launch = EpicLaunchArguments.Parse(Environment.GetCommandLineArgs());
            var selected = PlatformServices.IsSelected(PlatformName);
            if (!ShouldStart(settings, launch, selected))
                return new Session();
            // Chosen in the editor's Play Platform menu: sign in even though the launcher did not start the game.
            if (selected && !launch.FromLauncher && settings.LoginMode == EpicLoginMode.LauncherOnly)
                settings = settings with { LoginMode = EpicLoginMode.AccountPortal };
            if (settings.MissingRuntimeSetting() is { } missing)
                throw new InvalidDataException($"Set the {missing} in Player Settings > Epic Online Services.");
            var productName = new DirectoryInfo(projectRoot).Name;
            Current = factory.Create(settings, launch, productName);
        }
        catch (Exception error) { LastError = error.GetBaseException().Message; }
        Report();
        return new Session();
    }

    /// <summary>Platform name in <see cref="PlatformServices"/> and the editor's Play Platform menu.</summary>
    public const string PlatformName = "Epic";

    /// <summary>True when this launch should sign in to Epic with these settings. <paramref name="selected"/> is true when
    /// Epic was chosen explicitly (<see cref="PlatformServices.IsSelected"/>), which starts it outside the launcher too.</summary>
    public static bool ShouldStart(EpicSettings settings, EpicLaunchArguments launch, bool selected = false)
        => settings.Enabled && (launch.FromLauncher || selected || settings.LoginMode != EpicLoginMode.LauncherOnly);

    /// <summary>Ticks the session. Called every frame through <see cref="PlatformServices.Update"/>.</summary>
    public static void Update()
    {
        Current?.Update();
        Report();
    }

    private static bool PluginEnabled(string projectRoot)
    {
        var lockPath = new PluginManager(projectRoot).LockPath;
        if (!File.Exists(lockPath))
            lockPath = Path.Combine(projectRoot, "Plugins", "packages.lock.json");
        if (!File.Exists(lockPath))
            return false;
        try
        {
            return PluginJson.Read<PluginLock>(lockPath).Plugins.Any(plugin => plugin.Id == EpicPlugin.Id && plugin.Enabled);
        }
        catch (Exception error) { LastError = error.Message; return false; }
    }

    private static void Report()
    {
        if (LastError == reported) return;
        if (LastError != null) EpicPlugin.Log.Warning($"{LastError}");
        reported = LastError;
    }

    private sealed class Session : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { Current?.Dispose(); }
            finally { Current = null; }
        }
    }
}

internal sealed class EpicPlatformAdapter : IPlatformServices
{
    public string Name => EpicServices.PlatformName;
    public IDisposable? StartSession(string projectRoot) => EpicServices.StartSession(projectRoot);
    public bool RestartRequested => false;
    public string? LastError => EpicServices.LastError;
    public bool OverlayActive => EpicServices.Current?.OverlayActive == true;
    public void Update() => EpicServices.Update();
}
