namespace BrutalForge.GooglePlayGames;

/// <summary>Which scores a leaderboard query returns.</summary>
public enum GooglePlayScoreScope
{
    /// <summary>The best scores of all players.</summary>
    Top,
    /// <summary>Scores around the signed-in player's.</summary>
    AroundPlayer,
    /// <summary>The player's friends (Play Games friends who share their activity).</summary>
    Friends
}

/// <summary>One leaderboard row. <paramref name="IconUri"/> is the player's profile picture for
/// <see cref="IGooglePlayGamesClient.LoadImage"/>, or empty.</summary>
public sealed record GooglePlayScore(string PlayerId, string PlayerName, long Rank, long Score, bool IsSelf, string IconUri = "");

/// <summary>An image in RGBA, 8 bits per channel, rows top to bottom.</summary>
public sealed record GooglePlayImage(int Width, int Height, byte[] Rgba);

/// <summary>A signed-in Google Play Games session. Names are the game's, mapped to Play Games IDs by
/// <see cref="GooglePlayGamesSettings"/>; a name with no ID fails its task.</summary>
public interface IGooglePlayGamesClient
{
    /// <summary>True once the player is signed in to Play Games.</summary>
    bool SignedIn { get; }
    /// <summary>The signed-in player's Play Games ID, or empty.</summary>
    string PlayerId { get; }
    /// <summary>The signed-in player's Play Games name, or empty.</summary>
    string PlayerName { get; }
    /// <summary>Shows the Play Games sign-in prompt when the automatic sign-in at launch did not sign the player in.</summary>
    Task<bool> SignIn();
    /// <summary>Unlocks an achievement. True once Play Games stored it.</summary>
    Task<bool> UnlockAchievement(string name);
    /// <summary>Submits a score (for a time leaderboard, milliseconds). Play Games keeps each player's best.</summary>
    Task<bool> SubmitScore(string leaderboard, long score);
    /// <summary>Loads up to <paramref name="count"/> (1-25) all-time scores.</summary>
    Task<IReadOnlyList<GooglePlayScore>> LoadScores(string leaderboard, GooglePlayScoreScope scope, int count = 25);
    /// <summary>Loads an image Play Games gave (such as <see cref="GooglePlayScore.IconUri"/>), scaled to at most
    /// <paramref name="size"/> pixels square. Null when it has none.</summary>
    Task<GooglePlayImage?> LoadImage(string uri, int size = 64);
}

/// <summary>Entry point for games. <see cref="Current"/> is null unless an Android player signed in to Play Games.</summary>
public static class GooglePlayGamesServices
{
    /// <summary>Platform name in the engine's platform services (and the editor's Play Platform menu on Android builds).</summary>
    public const string PlatformName = "GooglePlay";

    /// <summary>The running session, or null (not Android, disabled, or not configured).</summary>
    public static IGooglePlayGamesClient? Current { get; internal set; }

    /// <summary>Why the session did not start or sign in, or null.</summary>
    public static string? LastError { get; internal set; }
}
