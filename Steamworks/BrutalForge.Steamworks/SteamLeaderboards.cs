using System.Diagnostics;
using Steamworks;

namespace BrutalForge.Steamworks;

internal sealed class SteamLeaderboards : ISteamLeaderboards, ISteamLeaderboardPaging, IDisposable
{
    private readonly Dictionary<string, SteamLeaderboard_t> handles = new(StringComparer.Ordinal);
    private readonly List<IPending> pending = [];
    private readonly Queue<Upload> uploads = [];
    private readonly Queue<long> uploadTimes = [];
    private readonly Dictionary<ulong, PersonaWait> personas = [];
    private readonly Callback<PersonaStateChange_t> personaChanged;
    private bool uploading, disposed;
    private readonly Dictionary<string, IReadOnlyList<SteamLeaderboardEntry>> friends = [];
    private readonly Dictionary<ulong, SteamAvatar> avatars = [];
    private readonly Dictionary<ulong, long> avatarAttempts = [];
    private readonly Callback<AvatarImageLoaded_t> avatarLoaded;
    private sealed record Upload(string Name, int Score, int Difficulty, TaskCompletionSource<bool> Completion);
    public SteamLeaderboards()
    {
        avatarLoaded = Callback<AvatarImageLoaded_t>.Create(value => { avatars.Remove(value.m_steamID.m_SteamID); avatarAttempts.Remove(value.m_steamID.m_SteamID); });
        personaChanged = Callback<PersonaStateChange_t>.Create(value => { if (personas.TryGetValue(value.m_ulSteamID, out var wait)) wait.Completion.TrySetResult(true); });
    }

    private async Task<SteamLeaderboard_t> Find(string name)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (string.IsNullOrWhiteSpace(name) || System.Text.Encoding.UTF8.GetByteCount(name) >= 128)
            throw new ArgumentException("Invalid Steam leaderboard name.", nameof(name));
        if (handles.TryGetValue(name, out var handle))
            return handle;
        var result = await Call<LeaderboardFindResult_t>(SteamUserStats.FindLeaderboard(name));
        if (result.m_bLeaderboardFound == 0)
            throw new InvalidOperationException("Steam leaderboard not found: " + name);
        return handles[name] = result.m_hSteamLeaderboard;
    }
    public async Task<IReadOnlyList<SteamLeaderboardEntry>> Download(string name, SteamLeaderboardScope scope, int count = 50)
    {
        return (await DownloadPage(name, scope, 1, count)).Rows;
    }
    public async Task<SteamLeaderboardPage> DownloadPage(string name, SteamLeaderboardScope scope, int start, int count = 100)
    {
        if (count is < 1 or > 100 || start < 1 || start > int.MaxValue - count)
            throw new ArgumentOutOfRangeException(nameof(count));
        var board = await Find(name);
        var mode = scope switch
        {
            SteamLeaderboardScope.Friends => ELeaderboardDataRequest.k_ELeaderboardDataRequestFriends,
            SteamLeaderboardScope.AroundUser => ELeaderboardDataRequest.k_ELeaderboardDataRequestGlobalAroundUser,
            _ => ELeaderboardDataRequest.k_ELeaderboardDataRequestGlobal
        };
        var rows = new List<SteamLeaderboardEntry>();
        var total = 0;
        var next = start;
        var self = SteamUser.GetSteamID();
        if (scope == SteamLeaderboardScope.Friends && start > 1 && friends.TryGetValue(name, out var cached))
        {
            total = cached.Count;
            rows = cached.Skip(start - 1).Take(count).ToList();
            next = start + rows.Count;
        }
        else
        {
            var result = await Call<LeaderboardScoresDownloaded_t>(SteamUserStats.DownloadLeaderboardEntries(board, mode, scope == SteamLeaderboardScope.AroundUser ? -1 : start, scope == SteamLeaderboardScope.AroundUser ? 1 : start + count - 1));
            for (var i = 0; i < result.m_cEntryCount; i++)
            {
                var details = new int[1];
                if (!SteamUserStats.GetDownloadedLeaderboardEntry(result.m_hSteamLeaderboardEntries, i, out var row, details, 1))
                    continue;
                rows.Add(new(row.m_steamIDUser.m_SteamID, SteamFriends.GetFriendPersonaName(row.m_steamIDUser), row.m_nGlobalRank, row.m_nScore, row.m_cDetails > 0 ? details[0] : 0, row.m_steamIDUser == self));
            }
            if (scope == SteamLeaderboardScope.Friends)
            {
                friends[name] = rows.OrderBy(row => row.GlobalRank).ToArray();
                total = rows.Count;
                rows = friends[name].Skip(start - 1).Take(count).ToList();
                next = start + rows.Count;
            }
            else
            {
                total = SteamUserStats.GetLeaderboardEntryCount(board);
                next = result.m_cEntryCount == 0 ? total + 1 : start + result.m_cEntryCount;
                if (scope == SteamLeaderboardScope.AroundUser)
                    next = total + 1;
            }
        }
        var waits = new List<Task>();
        foreach (var row in rows)
        {
            if (!SteamFriends.RequestUserInformation(new CSteamID(row.UserId), true))
                continue;
            if (!personas.TryGetValue(row.UserId, out var wait) || wait.Completion.Task.IsCompleted)
            {
                personas[row.UserId] = wait = new();
                pending.Add(wait);
            }
            waits.Add(wait.Completion.Task);
        }
        await Task.WhenAll(waits);
        ObjectDisposedException.ThrowIf(disposed, this);
        return new(rows.Select(row => row with { PlayerName = SteamFriends.GetFriendPersonaName(new CSteamID(row.UserId)) }).ToArray(), total, next);
    }
    public SteamAvatar? GetAvatar(ulong userId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (userId == 0)
            return null;
        if (avatars.TryGetValue(userId, out var cached))
            return cached;
        var now = Environment.TickCount64;
        if (avatarAttempts.TryGetValue(userId, out var last) && now - last < 1000)
            return null;
        avatarAttempts[userId] = now;
        var user = new CSteamID(userId);
        SteamFriends.RequestUserInformation(user, false);
        var handle = SteamFriends.GetSmallFriendAvatar(user);
        if (handle <= 0 || !SteamUtils.GetImageSize(handle, out var width, out var height) || width is 0 or > 256 || height is 0 or > 256)
            return null;
        var pixels = new byte[checked((int)(width * height * 4))];
        if (!SteamUtils.GetImageRGBA(handle, pixels, pixels.Length))
            return null;
        return avatars[userId] = new((int)width, (int)height, pixels);
    }
    public Task<bool> SubmitTime(string name, int milliseconds, int difficultyId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (milliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(milliseconds));
        var completion = new TaskCompletionSource<bool>();
        uploads.Enqueue(new(name, milliseconds, difficultyId, completion));
        return completion.Task;
    }
    private async void UploadNext(Upload upload)
    {
        uploading = true;
        try
        {
            var board = await Find(upload.Name);
            uploadTimes.Enqueue(Stopwatch.GetTimestamp());
            var result = await Call<LeaderboardScoreUploaded_t>(SteamUserStats.UploadLeaderboardScore(board, ELeaderboardUploadScoreMethod.k_ELeaderboardUploadScoreMethodKeepBest, upload.Score, [upload.Difficulty], 1));
            upload.Completion.TrySetResult(result.m_bSuccess != 0);
        }
        catch (Exception error) { upload.Completion.TrySetException(error); }
        finally { uploading = false; }
    }
    private Task<T> Call<T>(SteamAPICall_t call) where T : struct
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (call.m_SteamAPICall == 0)
            return Task.FromException<T>(new IOException("Steam rejected the leaderboard request."));
        var request = new Pending<T>(call);
        pending.Add(request);
        return request.Completion.Task;
    }
    public void Update()
    {
        foreach (var request in pending.ToArray())
        if (request.Tick())
        {
            pending.Remove(request);
            request.Dispose();
        }
        foreach (var user in personas.Where(pair => pair.Value.Completion.Task.IsCompleted).Select(pair => pair.Key).ToArray())
            personas.Remove(user);
        while (uploadTimes.TryPeek(out var sent) && Stopwatch.GetElapsedTime(sent).TotalMinutes >= 10)
            uploadTimes.Dequeue();
        if (!disposed && !uploading && uploadTimes.Count < 10 && uploads.TryDequeue(out var upload))
            UploadNext(upload);
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        personaChanged.Dispose();
        avatarLoaded.Dispose();
        avatars.Clear();
        avatarAttempts.Clear();
        friends.Clear();
        foreach (var request in pending.ToArray())
            request.Dispose();
        pending.Clear();
        while (uploads.TryDequeue(out var upload))
            upload.Completion.TrySetCanceled();
    }
    private interface IPending : IDisposable
    {
        bool Tick();
    }
    private sealed class PersonaWait : IPending
    {
        public readonly TaskCompletionSource<bool> Completion = new();
        private readonly long started = Stopwatch.GetTimestamp();
        public bool Tick()
        {
            if (Stopwatch.GetElapsedTime(started).TotalSeconds > 3)
                Completion.TrySetResult(false);
            return Completion.Task.IsCompleted;
        }
        public void Dispose() => Completion.TrySetResult(false);
    }
    private sealed class Pending<T> : IPending where T : struct
    {
        public readonly TaskCompletionSource<T> Completion = new();
        private readonly long started = Stopwatch.GetTimestamp();
        private readonly CallResult<T> callback;
        public Pending(SteamAPICall_t call)
        {
            callback = CallResult<T>.Create((value, failed) => { if (failed) Completion.TrySetException(new IOException("Steam leaderboard request failed.")); else Completion.TrySetResult(value); });
            callback.Set(call);
        }
        public bool Tick()
        {
            if (Stopwatch.GetElapsedTime(started).TotalSeconds > 20)
                Completion.TrySetException(new TimeoutException("Steam leaderboard request timed out."));
            return Completion.Task.IsCompleted;
        }
        public void Dispose()
        {
            callback.Dispose();
            Completion.TrySetCanceled();
        }
    }
}
