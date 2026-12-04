using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Steamworks;

/// <summary>Steam Settings.</summary>
public sealed record SteamSettings
{
    public string LobbyNamespace { get; init; } = "";
    public uint AppId { get; init; }
    public bool Enabled { get; init; } = true;
    public bool RestartThroughSteam { get; init; }
    /// <summary>Optional editor publishing configuration. Runtime Steam sessions do not require it.</summary>
    public SteamPublishingSettings? Publishing { get; init; }
}

/// <summary>Steam Avatar (alias for PlatformAvatar).</summary>
public sealed record SteamAvatar(int Width, int Height, byte[] Rgba)
{
    public static implicit operator PlatformAvatar?(SteamAvatar? src) => src == null ? null : new PlatformAvatar(src.Width, src.Height, src.Rgba);
    public static implicit operator SteamAvatar?(PlatformAvatar? src) => src == null ? null : new SteamAvatar(src.Width, src.Height, src.Rgba);
}

// Games reference this contract; only the optional plugin references Steamworks.NET.
/// <summary>I Steam Client.</summary>
public interface ISteamClient : IDisposable
{
    ISteamWorkshop? Workshop => null;
    ISteamLeaderboards? Leaderboards => null;
    ulong UserId { get; }
    string DisplayName { get; }
    bool StatsReady { get; }
    bool OverlayActive { get; }
    event Action<bool>? OverlayChanged;
    void Update();
    bool UnlockAchievement(string name);
    bool SetStat(string name, int value);
    bool SetStat(string name, float value);
    bool StoreStats();
    bool SetRichPresence(string key, string? value);
    void OpenOverlay(string dialog);
    bool IsDlcInstalled(uint appId);
    bool WriteCloudFile(string name, byte[] data);
    byte[]? ReadCloudFile(string name);
}

/// <summary>I Steam Client Factory.</summary>
public interface ISteamClientFactory
{
    ISteamClient? Create(SteamSettings settings);
}

/// <summary>Steam Restart Required Exception.</summary>
public sealed class SteamRestartRequiredException() : Exception("Steam is relaunching this application.");

/// <summary>Steam Services - bootstrap for the Steamworks plugin.</summary>
public static class SteamServices
{
    private static ISteamClientFactory? factory;
    public static ISteamClient? Current { get; private set; }
    public static bool RestartRequested { get; private set; }
    public static string? LastError { get; private set; }
    public static void Register(ISteamClientFactory value) => factory = value;

    public static IDisposable StartSession(string projectRoot)
    {
        if (Current != null)
            throw new InvalidOperationException("A Steam session is already running.");
        LastError = null;
        RestartRequested = false;
        pending = null;
        PluginRuntime.Load(projectRoot);
        var lockPath = new PluginManager(projectRoot).LockPath;
        if (!File.Exists(lockPath))
            lockPath = Path.Combine(projectRoot, "Plugins", "packages.lock.json");
        if (!File.Exists(lockPath))
            return new Session();
        try
        {
            if (!PluginJson.Read<PluginLock>(lockPath).Plugins.Any(plugin => plugin.Id == "brutalforge.steamworks" && plugin.Enabled))
                return new Session();
        }
        catch (Exception error) { LastError = error.Message; return new Session(); }
        var path = Path.Combine(projectRoot, "ProjectSettings", "steamworks.json");
        if (factory == null || !File.Exists(path))
            return new Session();
        // One build can ship on several stores. When the Epic Games Launcher started it, Steam must not connect or relaunch it.
        if (LaunchedByOtherStore(Environment.GetCommandLineArgs()))
            return new Session();
        try
        {
            var settings = PluginJson.Read<SteamSettings>(path);
            if (!settings.Enabled || settings.AppId == 0)
                return new Session();
            // Steam may still be starting or signing in, so the session keeps trying. A relaunch through Steam is only asked for at launch.
            pending = settings with { RestartThroughSteam = false };
            nextAttempt = Environment.TickCount64 + RetryMilliseconds;
            Connect(settings);
        }
        catch (SteamRestartRequiredException) { RestartRequested = true; pending = null; }
        catch (Exception error) { LastError = error.GetBaseException().Message; Report(); }
        return new Session();
    }

    /// <summary>True when another storefront's launcher started this process (the Epic Games Launcher passes <c>-EpicPortal</c>).</summary>
    public static bool LaunchedByOtherStore(IEnumerable<string> arguments)
        => arguments.Any(argument => argument.Equals("-EpicPortal", StringComparison.OrdinalIgnoreCase)
            || argument.Equals("-AUTH_TYPE=exchangecode", StringComparison.OrdinalIgnoreCase));

    private const int RetryMilliseconds = 5000;
    private static SteamSettings? pending;
    private static long nextAttempt;
    private static string? reported;

    private static void Connect(SteamSettings settings)
    {
        try
        {
            Current = factory!.Create(settings);
            LastError = Current == null ? "Steam initialization failed. Check the Steam client, App ID, and account license." : null;
        }
        catch (Exception error) when (error is not SteamRestartRequiredException) { LastError = error.GetBaseException().Message; }
        Report();
    }

    private static void Report()
    {
        if (LastError != null && LastError != reported)
            Console.WriteLine($"[Steamworks] {LastError}");
        else if (LastError == null && reported != null)
            Console.WriteLine("[Steamworks] Connected.");
        reported = LastError;
    }

    /// <summary>Processes callbacks, and keeps trying to connect while a session waits for the Steam client.</summary>
    public static void Update()
    {
        if (Current != null)
            Current.Update();
        else if (pending is { } settings && Environment.TickCount64 >= nextAttempt)
        {
            nextAttempt = Environment.TickCount64 + RetryMilliseconds;
            Connect(settings);
        }
    }

    private sealed class Session : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try
            {
                Current?.Dispose();
            }
            finally { Current = null; pending = null; reported = null; }
        }
    }
}

// Platform services adapter - registers with the runtime plugin system.
internal sealed class SteamPlatformAdapter : IPlatformServices
{
    public string Name => "Steam";
    public IDisposable? StartSession(string projectRoot)
    {
        var session = SteamServices.StartSession(projectRoot);
        return session;
    }

    public bool RestartRequested => SteamServices.RestartRequested;
    public string? LastError => SteamServices.LastError;
    public bool OverlayActive => SteamServices.Current?.OverlayActive == true;
    public void Update() => SteamServices.Update();
}
