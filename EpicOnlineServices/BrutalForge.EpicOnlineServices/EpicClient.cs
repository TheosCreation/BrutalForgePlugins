using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace BrutalForge.EpicOnlineServices;

/// <summary>An EOS call that failed with a result code.</summary>
public sealed class EpicException(string operation, string result) : Exception($"Epic {operation} failed: {result}.")
{
    /// <summary>The EOS result name, such as <c>EOS_NotFound</c>.</summary>
    public string Result { get; } = result;
}

// The native client. Public methods queue work; Update runs it, then ticks the platform, which runs completion callbacks.
// Everything native therefore happens on the ticking thread. Each in-flight call is pinned by a GCHandle passed as ClientData.
internal sealed partial class EpicClient : IEpicClient
{
    private static bool sdkInitialized, sdkShutDown;

    private readonly ConcurrentQueue<Action> posted = new();
    private readonly List<(Action Run, Action<Exception> Fail)> waitingForSignIn = [];
    private readonly HashSet<Call> pending = [];
    private readonly EpicSettings settings;
    private readonly EpicLaunchArguments launch;
    private readonly nint platform, auth, connect, ui, achievements, stats, leaderboards, storage;
    private GCHandle self;
    private ulong expirationNotification, overlayNotification;
    private nint epicAccount, productUser;
    private Exception? signInError;
    private bool disposed, signingIn;

    public bool SignedIn => productUser != 0;
    public string ProductUserId { get; private set; } = "";
    public string EpicAccountId { get; private set; } = "";
    public string DisplayName { get; }
    public bool OverlayActive { get; private set; }
    public event Action<bool>? OverlayChanged;
    public IEpicLeaderboards Leaderboards => leaderboardApi;
    public IEpicCloudStorage CloudStorage => storageApi;
    private readonly LeaderboardApi leaderboardApi;
    private readonly StorageApi storageApi;

    public unsafe EpicClient(EpicSettings settings, EpicLaunchArguments launch, string productName)
    {
        this.settings = settings;
        this.launch = launch;
        DisplayName = launch.UserName;
        leaderboardApi = new(this);
        storageApi = new(this);
        Initialize(productName);
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
            "BrutalForge", "EOS", Sanitize(settings.ProductId));
        Directory.CreateDirectory(cache);
        var (sandboxId, deploymentId) = settings.DeploymentFor(launch);
        using (var text = new NativeStrings())
        {
            var options = new Eos.PlatformOptions
            {
                ApiVersion = 14,
                ProductId = text.Get(settings.ProductId),
                SandboxId = text.Get(sandboxId),
                DeploymentId = text.Get(deploymentId),
                ClientCredentials = new() { ClientId = text.Get(settings.ClientId), ClientSecret = text.Get(settings.ClientSecret) },
                EncryptionKey = text.Get(EpicSettings.IsValidEncryptionKey(settings.EncryptionKey) ? settings.EncryptionKey : null),
                CacheDirectory = text.Get(cache),
                Flags = settings.Overlay ? (OperatingSystem.IsWindows() ? Eos.PlatformFlagWindowsEnableOverlayOpenGl : 0) : Eos.PlatformFlagDisableOverlay
            };
            platform = Eos.EOS_Platform_Create(&options);
        }
        if (platform == 0)
            throw new InvalidOperationException("EOS could not create its platform. Check the product, sandbox, deployment and client IDs in Player Settings > Epic Online Services.");
        auth = Eos.EOS_Platform_GetAuthInterface(platform);
        connect = Eos.EOS_Platform_GetConnectInterface(platform);
        ui = Eos.EOS_Platform_GetUIInterface(platform);
        achievements = Eos.EOS_Platform_GetAchievementsInterface(platform);
        stats = Eos.EOS_Platform_GetStatsInterface(platform);
        leaderboards = Eos.EOS_Platform_GetLeaderboardsInterface(platform);
        storage = Eos.EOS_Platform_GetPlayerDataStorageInterface(platform);
        self = GCHandle.Alloc(this);
        var expiration = new Eos.ConnectAddNotifyAuthExpirationOptions { ApiVersion = 1 };
        expirationNotification = Eos.EOS_Connect_AddNotifyAuthExpiration(connect, &expiration, GCHandle.ToIntPtr(self), &OnAuthExpiration);
        if (ui != 0)
        {
            var display = new Eos.UiAddNotifyDisplaySettingsUpdatedOptions { ApiVersion = 1 };
            overlayNotification = Eos.EOS_UI_AddNotifyDisplaySettingsUpdated(ui, &display, GCHandle.ToIntPtr(self), &OnDisplaySettingsUpdated);
        }
        posted.Enqueue(() => _ = SignIn());
    }

    private static unsafe void Initialize(string productName)
    {
        if (sdkShutDown)
            throw new InvalidOperationException("EOS was shut down in this process and cannot start again. Restart the game.");
        if (sdkInitialized) return;
        using var text = new NativeStrings();
        var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "1.0";
        var options = new Eos.InitializeOptions
        {
            ApiVersion = 4,
            ProductName = text.Get(productName.Length > 64 ? productName[..64] : productName),
            ProductVersion = text.Get(version)
        };
        var result = Eos.EOS_Initialize(&options);
        if (result is not (Eos.Result.Success or Eos.Result.AlreadyConfigured))
            throw new InvalidOperationException("EOS could not initialize: " + Eos.Describe(result));
        sdkInitialized = true;
        Eos.EOS_Logging_SetCallback(&OnLog);
        Eos.EOS_Logging_SetLogLevel(Eos.LogCategoryAll, Eos.LogLevel.Warning);
    }

    private static string Sanitize(string value) => string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));

    public void Update()
    {
        if (disposed) return;
        while (posted.TryDequeue(out var action))
        {
            try { action(); }
            catch (Exception error) { EpicPlugin.Log.Warning($"Epic call failed: {error.Message}"); }
        }
        Eos.EOS_Platform_Tick(platform);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    /// <summary>Runs <paramref name="run"/> on the ticking thread once signed in; fails the call if sign-in fails.</summary>
    private void WhenSignedIn(Action run, Action<Exception> fail)
    {
        ThrowIfDisposed();
        posted.Enqueue(() =>
        {
            if (disposed) fail(new ObjectDisposedException(nameof(EpicClient)));
            else if (SignedIn)
            {
                try { run(); }
                catch (Exception error) { fail(error); }
            }
            else if (signInError != null && !signingIn) fail(signInError);
            else waitingForSignIn.Add((run, fail));
        });
    }

    // ----- Sign-in: Epic account (Auth), then product user (Connect) -----

    private async Task SignIn()
    {
        signingIn = true;
        try
        {
            if (launch.ExchangeCode.Length > 0)
                epicAccount = await AuthLogin(Eos.LoginCredentialType.ExchangeCode, null, launch.ExchangeCode);
            else if (settings.LoginMode == EpicLoginMode.DeveloperTool)
            {
                if (settings.DeveloperToolCredential.Length == 0)
                    throw new InvalidDataException("Set the Developer Authentication Tool credential name in Player Settings > Epic Online Services.");
                epicAccount = await AuthLogin(Eos.LoginCredentialType.Developer, settings.DeveloperToolHost, settings.DeveloperToolCredential);
            }
            else
            {
                try { epicAccount = await AuthLogin(Eos.LoginCredentialType.PersistentAuth, null, null); }
                catch (EpicException) { epicAccount = await AuthLogin(Eos.LoginCredentialType.AccountPortal, null, null); }
            }
            EpicAccountId = Eos.EpicAccountIdText(epicAccount);
            await ConnectLogin();
            signInError = null;
            EpicServices.LastError = null;
            EpicPlugin.Log.Info($"Signed in to Epic Online Services.");
            var waiting = waitingForSignIn.ToArray();
            waitingForSignIn.Clear();
            foreach (var (run, fail) in waiting)
            {
                try { run(); }
                catch (Exception error) { fail(error); }
            }
        }
        catch (Exception error)
        {
            signInError = error;
            EpicServices.LastError = error.Message;
            var waiting = waitingForSignIn.ToArray();
            waitingForSignIn.Clear();
            foreach (var (_, fail) in waiting) fail(error);
        }
        finally { signingIn = false; }
    }

    private unsafe Task<nint> AuthLogin(Eos.LoginCredentialType type, string? id, string? token)
    {
        var call = Begin(new Call<nint>(this, "sign-in"));
        using var text = new NativeStrings();
        var credentials = new Eos.AuthCredentials { ApiVersion = 4, Id = text.Get(id), Token = text.Get(token), Type = type };
        var options = new Eos.AuthLoginOptions { ApiVersion = 3, Credentials = &credentials, ScopeFlags = Eos.AuthScopeBasicProfile };
        Eos.EOS_Auth_Login(auth, &options, call.ClientData, &OnAuthLogin);
        return call.Completion.Task;
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnAuthLogin(Eos.AuthLoginCallbackInfo* info)
    {
        try
        {
            if (info->ResultCode == Eos.Result.OperationWillRetry) return;
            var call = End<nint>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(info->LocalUserId);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }

    private unsafe string CopyIdToken()
    {
        var copy = new Eos.AuthCopyIdTokenOptions { ApiVersion = 1, AccountId = epicAccount };
        Eos.AuthIdToken* idToken;
        var result = Eos.EOS_Auth_CopyIdToken(auth, &copy, &idToken);
        if (result != Eos.Result.Success) throw new EpicException("ID token", Eos.Describe(result));
        try { return Eos.Text(idToken->JsonWebToken) ?? ""; }
        finally { Eos.EOS_Auth_IdToken_Release(idToken); }
    }

    private async Task ConnectLogin()
    {
        var user = await ConnectLogin(CopyIdToken());
        if (user == 0)
            throw new InvalidOperationException("Epic Connect completed without a product user ID.");
        ProductUserId = Eos.ProductUserIdText(user);
        productUser = user;
    }

    private unsafe Task<nint> ConnectLogin(string idToken)
    {
        var call = Begin(new Call<nint>(this, "product sign-in"));
        using var text = new NativeStrings();
        var credentials = new Eos.ConnectCredentials { ApiVersion = 1, Token = text.Get(idToken), Type = Eos.ExternalCredentialType.EpicIdToken };
        var options = new Eos.ConnectLoginOptions { ApiVersion = 2, Credentials = &credentials };
        Eos.EOS_Connect_Login(connect, &options, call.ClientData, &OnConnectLogin);
        return call.Completion.Task;
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnConnectLogin(Eos.ConnectLoginCallbackInfo* info)
    {
        try
        {
            if (info->ResultCode == Eos.Result.OperationWillRetry) return;
            // InvalidUser: this Epic account has no product user yet; the continuance token creates one.
            if (info->ResultCode == Eos.Result.InvalidUser && info->ContinuanceToken != 0)
            {
                var creation = Peek<Call<nint>>(info->ClientData);
                if (creation == null) return;
                // Submit the token on the EOS ticking thread before the login callback returns.
                var options = new Eos.ConnectCreateUserOptions { ApiVersion = 1, ContinuanceToken = info->ContinuanceToken };
                try { Eos.EOS_Connect_CreateUser(creation.Owner.connect, &options, creation.ClientData, &OnCreateUser); }
                catch (Exception error) { End<nint>(info->ClientData)?.Fail(error); }
                return;
            }
            var call = End<nint>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(info->LocalUserId);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnCreateUser(Eos.ConnectCreateUserCallbackInfo* info)
    {
        try
        {
            if (info->ResultCode == Eos.Result.OperationWillRetry) return;
            var call = End<nint>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(info->LocalUserId);
            else call.Fail(new EpicException("product user creation", Eos.Describe(info->ResultCode)));
        }
        catch (Exception error) { Unexpected(error); }
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnAuthExpiration(Eos.ConnectAuthExpirationCallbackInfo* info)
    {
        try
        {
            // Connect tokens expire after about an hour; renew with a fresh Epic ID token before they do.
            if (GCHandle.FromIntPtr(info->ClientData).Target is EpicClient client && !client.disposed && client.epicAccount != 0)
                client.posted.Enqueue(() => _ = client.Renew());
        }
        catch (Exception error) { Unexpected(error); }
    }

    private async Task Renew()
    {
        try { await ConnectLogin(); }
        catch (Exception error) { EpicServices.LastError = "Epic sign-in could not be renewed: " + error.Message; }
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnDisplaySettingsUpdated(Eos.UiDisplaySettingsUpdatedCallbackInfo* info)
    {
        try
        {
            if (GCHandle.FromIntPtr(info->ClientData).Target is not EpicClient client) return;
            var active = info->IsExclusiveInput != 0;
            if (active == client.OverlayActive) return;
            client.OverlayActive = active;
            try { client.OverlayChanged?.Invoke(active); }
            catch (Exception error) { EpicPlugin.Log.Warning($"Epic overlay handler failed: {error.Message}"); }
        }
        catch (Exception error) { Unexpected(error); }
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnLog(Eos.LogMessage* message)
    {
        try
        {
            var category = Eos.Text(message->Category);
            var text = Eos.Text(message->Message);
            if (message->Level <= Eos.LogLevel.Error) EpicPlugin.Log.Error($"[{category}] {text}");
            else EpicPlugin.Log.Warning($"[{category}] {text}");
        }
        catch (Exception error) { Unexpected(error); }
    }

    // ----- Achievements and stats -----

    public unsafe Task<bool> UnlockAchievements(IReadOnlyCollection<string> achievementIds)
    {
        ArgumentNullException.ThrowIfNull(achievementIds);
        if (achievementIds.Count == 0) return Task.FromResult(true);
        var ids = achievementIds.ToArray();
        var call = new Call<bool>(this, "achievement unlock");
        WhenSignedIn(() =>
        {
            Begin(call);
            using var text = new NativeStrings();
            var pointers = stackalloc byte*[ids.Length];
            for (var i = 0; i < ids.Length; i++) pointers[i] = text.Get(ids[i]);
            var options = new Eos.UnlockAchievementsOptions { ApiVersion = 1, UserId = productUser, AchievementIds = pointers, AchievementsCount = (uint)ids.Length };
            Eos.EOS_Achievements_UnlockAchievements(achievements, &options, call.ClientData, &OnUnlockAchievements);
        }, error => call.Completion.TrySetException(error));
        return call.Completion.Task;
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnUnlockAchievements(Eos.UnlockAchievementsCallbackInfo* info)
    {
        try
        {
            var call = End<bool>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(true);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }

    public unsafe Task<bool> IngestStat(string statName, int amount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(statName);
        var call = new Call<bool>(this, "stat " + statName);
        WhenSignedIn(() =>
        {
            Begin(call);
            using var text = new NativeStrings();
            var data = new Eos.IngestData { ApiVersion = 1, StatName = text.Get(statName), IngestAmount = amount };
            var options = new Eos.IngestStatOptions { ApiVersion = 3, LocalUserId = productUser, Stats = &data, StatsCount = 1, TargetUserId = productUser };
            Eos.EOS_Stats_IngestStat(stats, &options, call.ClientData, &OnIngestStat);
        }, error => call.Completion.TrySetException(error));
        return call.Completion.Task;
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnIngestStat(Eos.IngestStatCallbackInfo* info)
    {
        try
        {
            var call = End<bool>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(true);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }

    // A managed exception must never unwind into native EOS code.
    private static void Unexpected(Exception error) => EpicPlugin.Log.Error($"Epic callback failed: {error}");

    // ----- Call tracking -----

    private abstract class Call(EpicClient owner, string operation)
    {
        public readonly EpicClient Owner = owner;
        public readonly string Operation = operation;
        public GCHandle Handle;
        public nint ClientData => GCHandle.ToIntPtr(Handle);
        public abstract void Cancel();
        public abstract void Fail(Exception error);
        public void Fail(Eos.Result result) => Fail(new EpicException(Operation, Eos.Describe(result)));
    }

    private sealed class Call<T>(EpicClient owner, string operation) : Call(owner, operation)
    {
        public readonly TaskCompletionSource<T> Completion = new();
        public override void Cancel() => Completion.TrySetCanceled();
        public override void Fail(Exception error) => Completion.TrySetException(error);
    }

    private TCall Begin<TCall>(TCall call) where TCall : Call
    {
        ThrowIfDisposed();
        call.Handle = GCHandle.Alloc(call);
        pending.Add(call);
        return call;
    }

    /// <summary>Returns the call for a data callback without completing it.</summary>
    private static TCall? Peek<TCall>(nint clientData) where TCall : Call
        => clientData == 0 ? null : GCHandle.FromIntPtr(clientData).Target as TCall;

    /// <summary>Releases a finished call's handle and returns it, or null when the client already cancelled it.</summary>
    private static Call<T>? End<T>(nint clientData) => EndCall<Call<T>>(clientData);

    private static TCall? EndCall<TCall>(nint clientData) where TCall : Call
    {
        if (clientData == 0) return null;
        var handle = GCHandle.FromIntPtr(clientData);
        if (handle.Target is not TCall call) return null;
        call.Owner.pending.Remove(call);
        handle.Free();
        return call;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            // Releasing the platform drops pending callbacks, so complete their tasks (and release file transfers) first.
            foreach (var call in pending.ToArray())
            {
                call.Cancel();
                if (call.Handle.IsAllocated) call.Handle.Free();
            }
            pending.Clear();
            if (overlayNotification != 0) Eos.EOS_UI_RemoveNotifyDisplaySettingsUpdated(ui, overlayNotification);
            if (expirationNotification != 0) Eos.EOS_Connect_RemoveNotifyAuthExpiration(connect, expirationNotification);
            Eos.EOS_Platform_Release(platform);
        }
        finally
        {
            var error = new ObjectDisposedException(nameof(EpicClient));
            foreach (var (_, fail) in waitingForSignIn) fail(error);
            waitingForSignIn.Clear();
            posted.Clear();
            if (self.IsAllocated) self.Free();
            productUser = 0;
            OverlayActive = false;
            Eos.EOS_Shutdown();
            sdkShutDown = true;
        }
    }
}
