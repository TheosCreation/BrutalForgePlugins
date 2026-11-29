using System.Diagnostics;
using Steamworks;

namespace BrutalForge.Steamworks;

internal sealed class SteamWorkshop(uint appId) : ISteamWorkshop, IDisposable
{
    internal const string LevelTag = "BrutalForge.Level", AssetPackTag = "BrutalForge.AssetPack";
    /// <summary>
    /// Every item this engine publishes carries one of these tags. Untagged items are legacy uploads from before them
    /// (the original Unity game) that this version cannot load, so queries leave them out.
    /// </summary>
    internal static readonly string[] ContentTags = [LevelTag, AssetPackTag];
    /// <summary>Whether a Workshop item's comma-separated tags mark it as current (not legacy) content.</summary>
    internal static bool IsCurrentContent(string? tags) => !string.IsNullOrEmpty(tags)
        && tags.Split(',', StringSplitOptions.TrimEntries).Any(tag => ContentTags.Contains(tag, StringComparer.Ordinal));
    private readonly List<IPending> pending = [];
    private bool disposed;
    private interface IPending : IDisposable { bool Tick(); }
    private sealed class Pending<T> : IPending where T : struct
    {
        internal readonly TaskCompletionSource<T> Completion = new();
        private readonly long started = Stopwatch.GetTimestamp();
        private readonly CallResult<T> callback;
        internal Pending(SteamAPICall_t call)
        {
            callback = CallResult<T>.Create((value, failed) =>
            {
                if (failed) Completion.TrySetException(new IOException("Steam Workshop request failed."));
                else Completion.TrySetResult(value);
            });
            callback.Set(call);
        }
        public bool Tick()
        {
            if (Stopwatch.GetElapsedTime(started).TotalMinutes > 5)
                Completion.TrySetException(new TimeoutException("Steam Workshop request timed out."));
            return Completion.Task.IsCompleted;
        }
        public void Dispose() { callback.Dispose(); Completion.TrySetCanceled(); }
    }
    /// <summary>
    /// The Steamworks.NET wrapper is built per platform: Windows callback structs are packed to 8 bytes, Linux and macOS to 4.
    /// The wrong one reads every callback at the wrong offsets (a new Workshop item's ID came back as garbage), so refuse it.
    /// </summary>
    private static readonly bool wrapperMatchesPlatform =
        (int)System.Runtime.InteropServices.Marshal.OffsetOf<CreateItemResult_t>(nameof(CreateItemResult_t.m_nPublishedFileId)) == (OperatingSystem.IsWindows() ? 8 : 4);
    private Task<T> Call<T>(SteamAPICall_t call) where T : struct
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!wrapperMatchesPlatform)
            throw new InvalidOperationException("Steam Workshop: the installed Steamworks.NET.dll was built for another platform. Reinstall the Steamworks plugin.");
        if (call == SteamAPICall_t.Invalid) throw new IOException("Steam rejected the Workshop request.");
        var request = new Pending<T>(call);
        pending.Add(request);
        return request.Completion.Task;
    }
    private static void Check(EResult result)
    {
        if (result != EResult.k_EResultOK) throw new IOException("Steam Workshop: " + result);
    }
    public Task<SteamWorkshopPage> Query(SteamWorkshopList list, uint page = 1, string search = "") => Query(new(list, page, search));
    public async Task<SteamWorkshopPage> Query(SteamWorkshopQuery request)
    {
        var (list, page, search, sort) = request;
        ObjectDisposedException.ThrowIf(disposed, this);
        if (page == 0) throw new ArgumentOutOfRangeException(nameof(page));
        var app = new AppId_t(appId);
        var query = list == SteamWorkshopList.Community
            ? SteamUGC.CreateQueryAllUGCRequest(sort == SteamWorkshopSort.Votes ? EUGCQuery.k_EUGCQuery_RankedByVote : EUGCQuery.k_EUGCQuery_RankedByLastUpdatedDate, EUGCMatchingUGCType.k_EUGCMatchingUGCType_Items, app, app, page)
            : SteamUGC.CreateQueryUserUGCRequest(SteamUser.GetSteamID().GetAccountID(),
                list == SteamWorkshopList.Published ? EUserUGCList.k_EUserUGCList_Published : EUserUGCList.k_EUserUGCList_Subscribed,
                EUGCMatchingUGCType.k_EUGCMatchingUGCType_Items, EUserUGCListSortOrder.k_EUserUGCListSortOrder_LastUpdatedDesc, app, app, page);
        try
        {
            SteamUGC.SetReturnLongDescription(query, true);
            // Fresh results: a just-published or updated item should show on the next refresh.
            SteamUGC.SetAllowCachedResponse(query, 0);
            if (list == SteamWorkshopList.Community && !string.IsNullOrWhiteSpace(search)) SteamUGC.SetSearchText(query, search);
            // Leave legacy (untagged) uploads out on Steam's side, so pages and totals count only playable content.
            if (!SteamUGC.AddRequiredTagGroup(query, ContentTags)) throw new IOException("Steam rejected the Workshop content filter.");
            var response = await Call<SteamUGCQueryCompleted_t>(SteamUGC.SendQueryUGCRequest(query));
            Check(response.m_eResult);
            var items = new List<SteamWorkshopItem>();
            for (uint i = 0; i < response.m_unNumResultsReturned; i++)
                if (SteamUGC.GetQueryUGCResult(query, i, out var item) && item.m_eResult == EResult.k_EResultOK && !item.m_bBanned
                    && IsCurrentContent(item.m_rgchTags))
                {
                    SteamUGC.GetQueryUGCPreviewURL(query, i, out var preview, 4096);
                    var owner = new CSteamID(item.m_ulSteamIDOwner);
                    SteamFriends.RequestUserInformation(owner, true);
                    items.Add(new(item.m_nPublishedFileId.m_PublishedFileId, item.m_ulSteamIDOwner, item.m_rgchTitle, item.m_rgchDescription, preview)
                        { Author = SteamFriends.GetFriendPersonaName(owner), Updated = DateTimeOffset.FromUnixTimeSeconds(item.m_rtimeUpdated),
                            SizeBytes = (ulong)Math.Max(0, item.m_nFileSize), VotesUp = item.m_unVotesUp,
                            Kind = item.m_rgchTags.Contains(AssetPackTag, StringComparison.Ordinal) ? SteamWorkshopContentKind.AssetPack : SteamWorkshopContentKind.Level });
                }
            return new(items, response.m_unTotalMatchingResults, page);
        }
        finally { if (!disposed) SteamUGC.ReleaseQueryUGCRequest(query); }
    }
    public SteamWorkshopInstall InstallState(ulong id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var file = new PublishedFileId_t(id);
        var state = (EItemState)SteamUGC.GetItemState(file);
        SteamUGC.GetItemDownloadInfo(file, out var downloaded, out var total);
        var installed = SteamUGC.GetItemInstallInfo(file, out _, out var folder, 4096, out _);
        return new(installed, (state & (EItemState.k_EItemStateNeedsUpdate | EItemState.k_EItemStateDownloading | EItemState.k_EItemStateDownloadPending)) != 0,
            installed ? folder : null, downloaded, total);
    }
    public async Task Subscribe(ulong id) => Check((await Call<RemoteStorageSubscribePublishedFileResult_t>(SteamUGC.SubscribeItem(new(id)))).m_eResult);
    public async Task Unsubscribe(ulong id) => Check((await Call<RemoteStorageUnsubscribePublishedFileResult_t>(SteamUGC.UnsubscribeItem(new(id)))).m_eResult);
    public async Task Delete(ulong id)
    {
        if (id == 0) throw new ArgumentOutOfRangeException(nameof(id));
        Check((await Call<DeleteItemResult_t>(SteamUGC.DeleteItem(new(id)))).m_eResult);
    }
    public bool Download(ulong id) { ObjectDisposedException.ThrowIf(disposed, this); return SteamUGC.DownloadItem(new(id), true); }
    public async Task<SteamWorkshopSubmit> Create()
    {
        var result = await Call<CreateItemResult_t>(SteamUGC.CreateItem(new(appId), EWorkshopFileType.k_EWorkshopFileTypeCommunity));
        Check(result.m_eResult);
        return new(result.m_nPublishedFileId.m_PublishedFileId, result.m_bUserNeedsToAcceptWorkshopLegalAgreement);
    }
    public async Task<SteamWorkshopSubmit> Publish(SteamWorkshopUpload upload)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (upload.Id == 0 || string.IsNullOrWhiteSpace(upload.Title)) throw new ArgumentException("A Workshop item and title are required.");
        var content = Path.GetFullPath(upload.ContentFolder);
        var preview = Path.GetFullPath(upload.PreviewPath);
        var entry = upload.Kind == SteamWorkshopContentKind.AssetPack ? "asset-pack.json" : "level.json";
        if (!File.Exists(Path.Combine(content, entry)) || !File.Exists(preview)) throw new FileNotFoundException("Save the content and select a preview image before publishing.");
        var handle = SteamUGC.StartItemUpdate(new(appId), new(upload.Id));
        if (!SteamUGC.SetItemTitle(handle, upload.Title) || !SteamUGC.SetItemDescription(handle, upload.Description)
            || !SteamUGC.SetItemContent(handle, content) || !SteamUGC.SetItemPreview(handle, preview)
            || !SteamUGC.SetItemVisibility(handle, ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic)
            || !SteamUGC.SetItemTags(handle, [upload.Kind == SteamWorkshopContentKind.AssetPack ? AssetPackTag : LevelTag]))
            throw new IOException("Steam rejected the Workshop item settings.");
        var result = await Call<SubmitItemUpdateResult_t>(SteamUGC.SubmitItemUpdate(handle, upload.ChangeNote));
        Check(result.m_eResult);
        return new(upload.Id, result.m_bUserNeedsToAcceptWorkshopLegalAgreement);
    }
    public void OpenItem(ulong id) { ObjectDisposedException.ThrowIf(disposed, this); SteamFriends.ActivateGameOverlayToWebPage("https://steamcommunity.com/sharedfiles/filedetails/?id=" + id); }
    internal void Update()
    {
        foreach (var request in pending.ToArray()) if (request.Tick()) { pending.Remove(request); request.Dispose(); }
    }
    public void Dispose()
    {
        disposed = true;
        foreach (var request in pending.ToArray()) request.Dispose();
        pending.Clear();
    }
}
