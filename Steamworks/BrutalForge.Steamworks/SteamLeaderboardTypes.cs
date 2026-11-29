namespace BrutalForge.Steamworks;

/// <summary>Steam Leaderboard Entry.</summary>
public sealed record SteamLeaderboardEntry(ulong UserId, string PlayerName, int GlobalRank, int Score, int DifficultyId, bool IsSelf);
/// <summary>Steam Leaderboard Scope.</summary>
public enum SteamLeaderboardScope
{
    Global, Friends, AroundUser
}

/// <summary>Steam Leaderboard Page.</summary>
public sealed record SteamLeaderboardPage(IReadOnlyList<SteamLeaderboardEntry> Rows, int TotalEntries, int NextStart);
/// <summary>I Steam Leaderboard Paging.</summary>
public interface ISteamLeaderboardPaging
{
    Task<SteamLeaderboardPage> DownloadPage(string name, SteamLeaderboardScope scope, int start, int count = 100);
}

// Tasks complete on the player callback thread. Call these APIs on that thread.
/// <summary>I Steam Leaderboards.</summary>
public interface ISteamLeaderboards
{
    SteamAvatar? GetAvatar(ulong userId) => null;
    Task<IReadOnlyList<SteamLeaderboardEntry>> Download(string name, SteamLeaderboardScope scope, int count = 50);
    Task<bool> SubmitTime(string name, int milliseconds, int difficultyId);
}
