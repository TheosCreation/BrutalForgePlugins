namespace BrutalForge.Steamworks;

public enum SteamWorkshopList { Community, Subscribed, Published }
public enum SteamWorkshopSort { Updated, Votes, Name, Author, Plays }
public enum SteamWorkshopContentKind { Level, AssetPack }
public sealed record SteamWorkshopQuery(SteamWorkshopList List, uint Page = 1, string Search = "", SteamWorkshopSort Sort = SteamWorkshopSort.Updated);
public sealed record SteamWorkshopItem(ulong Id, ulong Owner, string Title, string Description, string PreviewUrl)
{
    public string Author { get; init; } = "";
    public DateTimeOffset Updated { get; init; }
    public ulong SizeBytes { get; init; }
    public uint VotesUp { get; init; }
    /// <summary>Play sessions Steam has recorded for the item (each <see cref="ISteamWorkshop.StartPlaytimeTracking"/> call).</summary>
    public ulong Plays { get; init; }
    /// <summary>
    /// The item's leaderboard generation (its "board" key-value tag): only <see cref="ISteamWorkshop.ResetLeaderboard"/>
    /// changes it (content updates keep it), so games can name a fresh leaderboard. Empty for items never reset.
    /// </summary>
    public string Board { get; init; } = "";
    public SteamWorkshopContentKind Kind { get; init; }
}
public sealed record SteamWorkshopPage(IReadOnlyList<SteamWorkshopItem> Items, uint Total, uint Page);
public sealed record SteamWorkshopInstall(bool Installed, bool NeedsUpdate, string? Folder, ulong Downloaded, ulong Total);
public sealed record SteamWorkshopSubmit(ulong Id, bool LegalAgreementRequired);
public sealed record SteamWorkshopUpload(ulong Id, string Title, string Description, string ContentFolder, string PreviewPath, string ChangeNote)
{
    public SteamWorkshopContentKind Kind { get; init; }
}

/// <summary>Workshop operations run on the Steam callback thread, like leaderboard operations.</summary>
public interface ISteamWorkshop
{
    Task<SteamWorkshopPage> Query(SteamWorkshopList list, uint page = 1, string search = "");
    Task<SteamWorkshopPage> Query(SteamWorkshopQuery query) => Query(query.List, query.Page, query.Search);
    SteamWorkshopInstall InstallState(ulong id);
    Task Subscribe(ulong id);
    Task Unsubscribe(ulong id);
    Task Delete(ulong id) => Task.FromException(new NotSupportedException("Workshop deletion is unavailable."));
    bool Download(ulong id);
    Task<SteamWorkshopSubmit> Create();
    Task<SteamWorkshopSubmit> Publish(SteamWorkshopUpload upload);
    void OpenItem(ulong id);
    /// <summary>Starts a Steam play session for the item: Steam counts it in <see cref="SteamWorkshopItem.Plays"/>.</summary>
    void StartPlaytimeTracking(ulong id) { }
    /// <summary>Ends every play session started with <see cref="StartPlaytimeTracking"/> (Steam also ends them when the game exits).</summary>
    void StopPlaytimeTracking() { }
    /// <summary>Gives an item the creator owns a new <see cref="SteamWorkshopItem.Board"/> without changing its content.</summary>
    Task ResetLeaderboard(ulong id) => Task.FromException(new NotSupportedException("Leaderboard reset is unavailable."));
}
