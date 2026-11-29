using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Networking;
using Steamworks;
using System.Runtime.InteropServices;

namespace BrutalForge.Steamworks;

public sealed class SteamPlugin : IEnginePlugin
{
    public void Initialize(PluginContext context)
    {
        // Games share this assembly and Steamworks.NET from the default load context.
        // Resolve the SDK beside the installed plugin, not beside the player executable.
        var nativeRuntime = Path.Combine(context.Directory, OperatingSystem.IsLinux() ? "libsteam_api.so" : "steam_api64.dll");
        NativeLibrary.SetDllImportResolver(typeof(SteamAPI).Assembly, (name, _, _) =>
            (name is "steam_api64" or "libsteam_api" or "steam_api") && File.Exists(nativeRuntime) ? NativeLibrary.Load(nativeRuntime) : 0);
        SteamServices.Register(new SteamFactory());
        context.RegisterPlatformServices(new SteamPlatformAdapter());
        LobbyTransport.Register("steam",new SteamLobbyFactory());
    }
}

internal sealed class SteamFactory : ISteamClientFactory
{
    public ISteamClient? Create(SteamSettings settings)
    {
        if (settings.RestartThroughSteam && SteamAPI.RestartAppIfNecessary(new AppId_t(settings.AppId)))
            throw new SteamRestartRequiredException();
        // Explicit App ID for development launches; never create a shipping steam_appid.txt.
        var previous = Environment.GetEnvironmentVariable("SteamAppId");
        try
        {
            Environment.SetEnvironmentVariable("SteamAppId", settings.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!SteamAPI.IsSteamRunning())
                throw new InvalidOperationException("The Steam client is not running.");
            var result = SteamAPI.InitEx(out var message);
            if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(message)
                    ? "Steam did not connect. Check that it is signed in and the account owns the app." : "Steam did not connect: " + message);
            try
            {
                if (SteamUtils.GetAppID().m_AppId != settings.AppId)
                    throw new InvalidOperationException("The Steam launch App ID does not match ProjectSettings/steamworks.json.");
                return new SteamClient(settings.AppId,settings.LobbyNamespace);
            }
            catch { SteamAPI.Shutdown(); throw; }
        }
        finally { Environment.SetEnvironmentVariable("SteamAppId", previous); }
    }
}

internal sealed class SteamClient : ISteamClient
{
    internal SteamLobbies Lobbies { get; }
    private readonly Callback<GameOverlayActivated_t> overlay;
    private readonly Callback<UserStatsReceived_t> stats;
    private bool disposed;
    private readonly SteamLeaderboards leaderboards = new();
    public ISteamLeaderboards Leaderboards => leaderboards;
    private readonly SteamWorkshop workshop;
    public ISteamWorkshop Workshop => workshop;
    public ulong UserId
    {
        get
        {
            EnsureActive();
            return SteamUser.GetSteamID().m_SteamID;
        }
    }
    public string DisplayName
    {
        get
        {
            EnsureActive();
            return SteamFriends.GetPersonaName();
        }
    }
    public bool StatsReady
    {
        get; private set;
    }
    public bool OverlayActive
    {
        get; private set;
    }
    public event Action<bool>? OverlayChanged;

    public SteamClient(uint appId,string lobbyNamespace)
    {
        workshop = new(appId);
        Lobbies=new(new SteamLobbyApi(),string.IsNullOrWhiteSpace(lobbyNamespace)?"appid:"+appId:lobbyNamespace);
        overlay = Callback<GameOverlayActivated_t>.Create(value => { OverlayActive = value.m_bActive != 0; OverlayChanged?.Invoke(OverlayActive); });
        stats = Callback<UserStatsReceived_t>.Create(value => { if (value.m_nGameID == appId && value.m_steamIDUser == SteamUser.GetSteamID()) StatsReady = value.m_eResult == EResult.k_EResultOK; });
        // SDK 1.61 synchronizes the local user's stats before the process starts.
        StatsReady = true;
    }
    private void EnsureActive() => ObjectDisposedException.ThrowIf(disposed, this);
    public void Update()
    {
        EnsureActive();
        SteamAPI.RunCallbacks();
        Lobbies.Update();
        leaderboards.Update();
        workshop.Update();
    }
    public bool UnlockAchievement(string name)
    {
        EnsureActive();
        return StatsReady && SteamUserStats.SetAchievement(name);
    }
    public bool SetStat(string name, int value)
    {
        EnsureActive();
        return StatsReady && SteamUserStats.SetStat(name, value);
    }
    public bool SetStat(string name, float value)
    {
        EnsureActive();
        return StatsReady && SteamUserStats.SetStat(name, value);
    }
    public bool StoreStats()
    {
        EnsureActive();
        return StatsReady && SteamUserStats.StoreStats();
    }
    public bool SetRichPresence(string key, string? value)
    {
        EnsureActive();
        return SteamFriends.SetRichPresence(key, value ?? "");
    }
    public void OpenOverlay(string dialog)
    {
        EnsureActive();
        SteamFriends.ActivateGameOverlay(dialog);
    }
    public bool IsDlcInstalled(uint appId)
    {
        EnsureActive();
        return SteamApps.BIsDlcInstalled(new AppId_t(appId));
    }
    public bool WriteCloudFile(string name, byte[] data)
    {
        EnsureActive();
        return SteamRemoteStorage.FileWrite(name, data, data.Length);
    }
    public byte[]? ReadCloudFile(string name)
    {
        EnsureActive();
        if (!SteamRemoteStorage.FileExists(name))
            return null;
        var size = SteamRemoteStorage.GetFileSize(name);
        if (size < 0)
            return null;
        var data = new byte[size];
        return SteamRemoteStorage.FileRead(name, data, size) == size ? data : null;
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        try
        {
            Lobbies.Dispose();
            workshop.Dispose();
            leaderboards.Dispose();
            overlay.Dispose();
            stats.Dispose();
        }
        finally { StatsReady = false; SteamAPI.Shutdown(); }
    }
}
