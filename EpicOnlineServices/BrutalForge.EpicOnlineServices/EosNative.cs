using System.Runtime.InteropServices;

namespace BrutalForge.EpicOnlineServices;

// Minimal bindings for the EOS C SDK, written against the 1.16.3 headers (eos_*.h). Only the calls this plugin uses.
// Struct layouts follow the headers field by field; ApiVersion values are the headers' *_API_LATEST at that version.
// Newer SDK runtimes accept older ApiVersion values, so a newer EOSSDK-Win64-Shipping.dll keeps working.
// Every callback runs inside EOS_Platform_Tick, on the thread that ticks the platform (the player's main thread).
internal static unsafe class Eos
{
    internal const string Library = "EOSSDK-Win64-Shipping";

    internal enum Result
    {
        Success = 0,
        NoConnection = 1,
        InvalidCredentials = 2,
        InvalidUser = 3,
        InvalidAuth = 4,
        AccessDenied = 5,
        TooManyRequests = 8,
        AlreadyPending = 9,
        InvalidParameters = 10,
        NotFound = 18,
        OperationWillRetry = 19,
        Canceled = 17,
        AlreadyConfigured = 15,
        PlayerDataStorageEncryptionKeyNotSet = 6011,
    }

    internal enum LoginCredentialType
    {
        Password = 0, ExchangeCode = 1, PersistentAuth = 2, DeviceCode = 3, Developer = 4, RefreshToken = 5, AccountPortal = 6, ExternalAuth = 7
    }

    internal enum ExternalCredentialType { Epic = 0, EpicIdToken = 16 }

    internal enum LeaderboardAggregation { Min = 0, Max = 1, Sum = 2, Latest = 3 }

    internal enum ReadResult { ContinueReading = 1, FailRequest = 2, CancelRequest = 3 }

    internal enum WriteResult { ContinueWriting = 1, CompleteRequest = 2, FailRequest = 3, CancelRequest = 4 }

    internal enum LogLevel { Off = 0, Fatal = 100, Error = 200, Warning = 300, Info = 400, Verbose = 500, VeryVerbose = 600 }

    internal const int LogCategoryAll = 0x7fffffff;

    internal const ulong PlatformFlagLoadingInEditor = 0x00001;
    internal const ulong PlatformFlagDisableOverlay = 0x00002;
    internal const ulong PlatformFlagWindowsEnableOverlayOpenGl = 0x00040;

    internal const uint AuthScopeBasicProfile = 0x1;
    internal const uint AuthScopeFriendsList = 0x2;
    internal const uint AuthScopePresence = 0x4;

    internal const long TimeUndefined = -1;

    // eos_init.h / eos_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct InitializeOptions
    {
        public int ApiVersion; // EOS_INITIALIZE_API_LATEST 4
        public nint AllocateMemoryFunction;
        public nint ReallocateMemoryFunction;
        public nint ReleaseMemoryFunction;
        public byte* ProductName;
        public byte* ProductVersion;
        public nint Reserved;
        public nint SystemInitializeOptions;
        public nint OverrideThreadAffinity;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClientCredentials
    {
        public byte* ClientId;
        public byte* ClientSecret;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PlatformOptions
    {
        public int ApiVersion; // EOS_PLATFORM_OPTIONS_API_LATEST 14
        public nint Reserved;
        public byte* ProductId;
        public byte* SandboxId;
        public ClientCredentials ClientCredentials;
        public int IsServer;
        public byte* EncryptionKey;
        public byte* OverrideCountryCode;
        public byte* OverrideLocaleCode;
        public byte* DeploymentId;
        public ulong Flags;
        public byte* CacheDirectory;
        public uint TickBudgetInMilliseconds;
        public nint RtcOptions;
        public nint IntegratedPlatformOptionsContainerHandle;
        public nint SystemSpecificOptions;
        public nint TaskNetworkTimeoutSeconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LogMessage
    {
        public byte* Category;
        public byte* Message;
        public LogLevel Level;
    }

    // eos_auth_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthCredentials
    {
        public int ApiVersion; // EOS_AUTH_CREDENTIALS_API_LATEST 4
        public byte* Id;
        public byte* Token;
        public LoginCredentialType Type;
        public nint SystemAuthCredentialsOptions;
        public ExternalCredentialType ExternalType;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthLoginOptions
    {
        public int ApiVersion; // EOS_AUTH_LOGIN_API_LATEST 3
        public AuthCredentials* Credentials;
        public uint ScopeFlags;
        public ulong LoginFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthLoginCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
        public nint PinGrantInfo;
        public nint ContinuanceToken;
        public nint AccountFeatureRestrictedInfoDeprecated;
        public nint SelectedAccountId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthCopyIdTokenOptions
    {
        public int ApiVersion; // EOS_AUTH_COPYIDTOKEN_API_LATEST 1
        public nint AccountId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AuthIdToken
    {
        public int ApiVersion;
        public nint AccountId;
        public byte* JsonWebToken;
    }

    // eos_connect_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectCredentials
    {
        public int ApiVersion; // EOS_CONNECT_CREDENTIALS_API_LATEST 1
        public byte* Token;
        public ExternalCredentialType Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectLoginOptions
    {
        public int ApiVersion; // EOS_CONNECT_LOGIN_API_LATEST 2
        public ConnectCredentials* Credentials;
        public nint UserLoginInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectLoginCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
        public nint ContinuanceToken;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectCreateUserOptions
    {
        public int ApiVersion; // EOS_CONNECT_CREATEUSER_API_LATEST 1
        public nint ContinuanceToken;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectCreateUserCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectAddNotifyAuthExpirationOptions
    {
        public int ApiVersion; // EOS_CONNECT_ADDNOTIFYAUTHEXPIRATION_API_LATEST 1
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ConnectAuthExpirationCallbackInfo
    {
        public nint ClientData;
        public nint LocalUserId;
    }

    // eos_ui_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct UiAddNotifyDisplaySettingsUpdatedOptions
    {
        public int ApiVersion; // EOS_UI_ADDNOTIFYDISPLAYSETTINGSUPDATED_API_LATEST 1
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UiDisplaySettingsUpdatedCallbackInfo
    {
        public nint ClientData;
        public int IsVisible;
        public int IsExclusiveInput;
    }

    // eos_achievements_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct UnlockAchievementsOptions
    {
        public int ApiVersion; // EOS_ACHIEVEMENTS_UNLOCKACHIEVEMENTS_API_LATEST 1
        public nint UserId;
        public byte** AchievementIds;
        public uint AchievementsCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UnlockAchievementsCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint UserId;
        public uint AchievementsCount;
    }

    // eos_stats_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct IngestData
    {
        public int ApiVersion; // EOS_STATS_INGESTDATA_API_LATEST 1
        public byte* StatName;
        public int IngestAmount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IngestStatOptions
    {
        public int ApiVersion; // EOS_STATS_INGESTSTAT_API_LATEST 3
        public nint LocalUserId;
        public IngestData* Stats;
        public uint StatsCount;
        public nint TargetUserId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IngestStatCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
        public nint TargetUserId;
    }

    // eos_leaderboards_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryLeaderboardRanksOptions
    {
        public int ApiVersion; // EOS_LEADERBOARDS_QUERYLEADERBOARDRANKS_API_LATEST 2
        public byte* LeaderboardId;
        public nint LocalUserId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryLeaderboardRanksCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public byte* LeaderboardId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GetLeaderboardRecordCountOptions
    {
        public int ApiVersion; // EOS_LEADERBOARDS_GETLEADERBOARDRECORDCOUNT_API_LATEST 1
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CopyLeaderboardRecordByIndexOptions
    {
        public int ApiVersion; // EOS_LEADERBOARDS_COPYLEADERBOARDRECORDBYINDEX_API_LATEST 2
        public uint LeaderboardRecordIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LeaderboardRecord
    {
        public int ApiVersion;
        public nint UserId;
        public uint Rank;
        public int Score;
        public byte* UserDisplayName;
    }

    // eos_playerdatastorage_types.h
    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryFileListOptions
    {
        public int ApiVersion; // EOS_PLAYERDATASTORAGE_QUERYFILELIST_API_LATEST 2
        public nint LocalUserId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct QueryFileListCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
        public uint FileCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CopyFileMetadataAtIndexOptions
    {
        public int ApiVersion; // EOS_PLAYERDATASTORAGE_COPYFILEMETADATAATINDEX_API_LATEST 1
        public nint LocalUserId;
        public uint Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileMetadata
    {
        public int ApiVersion;
        public uint FileSizeBytes;
        public byte* Md5Hash;
        public byte* Filename;
        public long LastModifiedTime;
        public uint UnencryptedDataSizeBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReadFileOptions
    {
        public int ApiVersion; // EOS_PLAYERDATASTORAGE_READFILE_API_LATEST 1
        public nint LocalUserId;
        public byte* Filename;
        public uint ReadChunkLengthBytes;
        public delegate* unmanaged<ReadFileDataCallbackInfo*, ReadResult> ReadFileDataCallback;
        public nint FileTransferProgressCallback;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReadFileDataCallbackInfo
    {
        public nint ClientData;
        public nint LocalUserId;
        public byte* Filename;
        public uint TotalFileSizeBytes;
        public int IsLastChunk;
        public uint DataChunkLengthBytes;
        public byte* DataChunk;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ReadFileCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
        public byte* Filename;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WriteFileOptions
    {
        public int ApiVersion; // EOS_PLAYERDATASTORAGE_WRITEFILE_API_LATEST 1
        public nint LocalUserId;
        public byte* Filename;
        public uint ChunkLengthBytes;
        public delegate* unmanaged<WriteFileDataCallbackInfo*, byte*, uint*, WriteResult> WriteFileDataCallback;
        public nint FileTransferProgressCallback;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WriteFileDataCallbackInfo
    {
        public nint ClientData;
        public nint LocalUserId;
        public byte* Filename;
        public uint DataBufferLengthBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WriteFileCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
        public byte* Filename;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeleteFileOptions
    {
        public int ApiVersion; // EOS_PLAYERDATASTORAGE_DELETEFILE_API_LATEST 1
        public nint LocalUserId;
        public byte* Filename;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DeleteFileCallbackInfo
    {
        public Result ResultCode;
        public nint ClientData;
        public nint LocalUserId;
    }

    // Functions
    [DllImport(Library)] internal static extern Result EOS_Initialize(InitializeOptions* options);
    [DllImport(Library)] internal static extern Result EOS_Shutdown();
    [DllImport(Library)] internal static extern byte* EOS_EResult_ToString(Result result);
    [DllImport(Library)] internal static extern Result EOS_Logging_SetCallback(delegate* unmanaged<LogMessage*, void> callback);
    [DllImport(Library)] internal static extern Result EOS_Logging_SetLogLevel(int category, LogLevel level);

    [DllImport(Library)] internal static extern nint EOS_Platform_Create(PlatformOptions* options);
    [DllImport(Library)] internal static extern void EOS_Platform_Release(nint platform);
    [DllImport(Library)] internal static extern void EOS_Platform_Tick(nint platform);
    [DllImport(Library)] internal static extern Result EOS_Platform_CheckForLauncherAndRestart(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetAuthInterface(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetConnectInterface(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetUIInterface(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetAchievementsInterface(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetStatsInterface(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetLeaderboardsInterface(nint platform);
    [DllImport(Library)] internal static extern nint EOS_Platform_GetPlayerDataStorageInterface(nint platform);

    [DllImport(Library)] internal static extern Result EOS_EpicAccountId_ToString(nint accountId, byte* buffer, int* length);
    [DllImport(Library)] internal static extern Result EOS_ProductUserId_ToString(nint userId, byte* buffer, int* length);
    [DllImport(Library)] internal static extern int EOS_ProductUserId_IsValid(nint userId);

    [DllImport(Library)] internal static extern void EOS_Auth_Login(nint auth, AuthLoginOptions* options, nint clientData, delegate* unmanaged<AuthLoginCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern Result EOS_Auth_CopyIdToken(nint auth, AuthCopyIdTokenOptions* options, AuthIdToken** token);
    [DllImport(Library)] internal static extern void EOS_Auth_IdToken_Release(AuthIdToken* token);

    [DllImport(Library)] internal static extern void EOS_Connect_Login(nint connect, ConnectLoginOptions* options, nint clientData, delegate* unmanaged<ConnectLoginCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern void EOS_Connect_CreateUser(nint connect, ConnectCreateUserOptions* options, nint clientData, delegate* unmanaged<ConnectCreateUserCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern ulong EOS_Connect_AddNotifyAuthExpiration(nint connect, ConnectAddNotifyAuthExpirationOptions* options, nint clientData, delegate* unmanaged<ConnectAuthExpirationCallbackInfo*, void> notification);
    [DllImport(Library)] internal static extern void EOS_Connect_RemoveNotifyAuthExpiration(nint connect, ulong id);

    [DllImport(Library)] internal static extern ulong EOS_UI_AddNotifyDisplaySettingsUpdated(nint ui, UiAddNotifyDisplaySettingsUpdatedOptions* options, nint clientData, delegate* unmanaged<UiDisplaySettingsUpdatedCallbackInfo*, void> notification);
    [DllImport(Library)] internal static extern void EOS_UI_RemoveNotifyDisplaySettingsUpdated(nint ui, ulong id);

    [DllImport(Library)] internal static extern void EOS_Achievements_UnlockAchievements(nint achievements, UnlockAchievementsOptions* options, nint clientData, delegate* unmanaged<UnlockAchievementsCallbackInfo*, void> completion);

    [DllImport(Library)] internal static extern void EOS_Stats_IngestStat(nint stats, IngestStatOptions* options, nint clientData, delegate* unmanaged<IngestStatCallbackInfo*, void> completion);

    [DllImport(Library)] internal static extern void EOS_Leaderboards_QueryLeaderboardRanks(nint leaderboards, QueryLeaderboardRanksOptions* options, nint clientData, delegate* unmanaged<QueryLeaderboardRanksCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern uint EOS_Leaderboards_GetLeaderboardRecordCount(nint leaderboards, GetLeaderboardRecordCountOptions* options);
    [DllImport(Library)] internal static extern Result EOS_Leaderboards_CopyLeaderboardRecordByIndex(nint leaderboards, CopyLeaderboardRecordByIndexOptions* options, LeaderboardRecord** record);
    [DllImport(Library)] internal static extern void EOS_Leaderboards_LeaderboardRecord_Release(LeaderboardRecord* record);

    [DllImport(Library)] internal static extern void EOS_PlayerDataStorage_QueryFileList(nint storage, QueryFileListOptions* options, nint clientData, delegate* unmanaged<QueryFileListCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern Result EOS_PlayerDataStorage_CopyFileMetadataAtIndex(nint storage, CopyFileMetadataAtIndexOptions* options, FileMetadata** metadata);
    [DllImport(Library)] internal static extern void EOS_PlayerDataStorage_FileMetadata_Release(FileMetadata* metadata);
    [DllImport(Library)] internal static extern nint EOS_PlayerDataStorage_ReadFile(nint storage, ReadFileOptions* options, nint clientData, delegate* unmanaged<ReadFileCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern nint EOS_PlayerDataStorage_WriteFile(nint storage, WriteFileOptions* options, nint clientData, delegate* unmanaged<WriteFileCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern void EOS_PlayerDataStorage_DeleteFile(nint storage, DeleteFileOptions* options, nint clientData, delegate* unmanaged<DeleteFileCallbackInfo*, void> completion);
    [DllImport(Library)] internal static extern void EOS_PlayerDataStorageFileTransferRequest_Release(nint request);

    internal static string Describe(Result result)
    {
        try
        {
            var text = EOS_EResult_ToString(result);
            return text == null ? result.ToString() : Marshal.PtrToStringUTF8((nint)text) ?? result.ToString();
        }
        catch (EntryPointNotFoundException) { return result.ToString(); }
    }

    internal static string? Text(byte* value) => value == null ? null : Marshal.PtrToStringUTF8((nint)value);

    internal static string ProductUserIdText(nint id)
    {
        if (id == 0) return "";
        var buffer = stackalloc byte[64];
        var length = 64;
        return EOS_ProductUserId_ToString(id, buffer, &length) == Result.Success ? Marshal.PtrToStringUTF8((nint)buffer) ?? "" : "";
    }

    internal static string EpicAccountIdText(nint id)
    {
        if (id == 0) return "";
        var buffer = stackalloc byte[64];
        var length = 64;
        return EOS_EpicAccountId_ToString(id, buffer, &length) == Result.Success ? Marshal.PtrToStringUTF8((nint)buffer) ?? "" : "";
    }
}

/// <summary>Owns NUL-terminated UTF-8 copies of managed strings for the duration of one native call.</summary>
internal sealed unsafe class NativeStrings : IDisposable
{
    private readonly List<nint> allocations = [];

    public byte* Get(string? value)
    {
        if (value == null) return null;
        var pointer = Marshal.StringToCoTaskMemUTF8(value);
        allocations.Add(pointer);
        return (byte*)pointer;
    }

    public void Dispose()
    {
        foreach (var pointer in allocations) Marshal.FreeCoTaskMem(pointer);
        allocations.Clear();
    }
}
