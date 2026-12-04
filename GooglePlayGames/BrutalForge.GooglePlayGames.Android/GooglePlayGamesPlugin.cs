using Android.App;
using Android.Gms.Extensions;
using Android.Gms.Games;
using Android.Gms.Games.Leaderboard;
using Android.Runtime;
using Brutal.Logging;
using BrutalForge.Android;
using BrutalForge.Runtime.Plugins;

// The Play Games SDK reads the application ID from the manifest. Android builds generate this string resource from
// ProjectSettings/googleplaygames.json (android/Resources/values/games.xml).
[assembly: MetaData("com.google.android.gms.games.APP_ID", Value = "@string/google_play_games_app_id")]

namespace BrutalForge.GooglePlayGames.Android;

/// <summary>Registers Google Play Games with the player's platform services on Android.</summary>
public sealed class GooglePlayGamesPlugin : IEnginePlugin
{
    internal static readonly LogCategory Log = LogCategory.Make("PlayGames");

    /// <inheritdoc />
    public void Initialize(PluginContext context) => context.RegisterPlatformServices(new PlayGamesPlatform());
}

internal sealed class PlayGamesPlatform : IPlatformServices
{
    private string? reported;
    public string Name => GooglePlayGamesServices.PlatformName;
    public bool RestartRequested => false;
    public string? LastError => GooglePlayGamesServices.LastError;
    public bool OverlayActive => false;

    public IDisposable? StartSession(string projectRoot)
    {
        if (GooglePlayGamesServices.Current != null)
            throw new InvalidOperationException("A Google Play Games session is already running.");
        GooglePlayGamesServices.LastError = null;
        try
        {
            var settings = GooglePlayGamesSettings.Load(projectRoot);
            if (!settings.Enabled) return null;
            if (settings.ApplicationId.Length == 0)
                throw new InvalidDataException("Set the Play Games application ID in Player Settings > Google Play Games.");
            var client = new PlayGamesClient(settings);
            GooglePlayGamesServices.Current = client;
            client.Start();
            return new Session();
        }
        catch (Exception error) { GooglePlayGamesServices.LastError = error.GetBaseException().Message; Report(); return null; }
    }

    public void Update() => Report();

    private void Report()
    {
        var error = GooglePlayGamesServices.LastError;
        if (error == reported) return;
        if (error != null) GooglePlayGamesPlugin.Log.Warning($"{error}");
        reported = error;
    }

    private sealed class Session : IDisposable
    {
        public void Dispose() => GooglePlayGamesServices.Current = null;
    }
}

/// <summary>Play Games SDK v2 calls. The SDK signs the player in when the game starts; its tasks complete on the UI thread.</summary>
internal sealed class PlayGamesClient(GooglePlayGamesSettings settings) : IGooglePlayGamesClient
{
    private Task? signIn;

    public bool SignedIn { get; private set; }
    public string PlayerId { get; private set; } = "";
    public string PlayerName { get; private set; } = "";

    private static Activity Activity => BrutalForgeActivity.Current ?? throw new InvalidOperationException("The game has no Android activity.");

    public void Start() => signIn = Authenticate(prompt: false);

    public async Task<bool> SignIn()
    {
        if (SignedIn) return true;
        if (signIn is { IsCompleted: false }) await signIn;
        if (!SignedIn) await (signIn = Authenticate(prompt: true));
        return SignedIn;
    }

    private async Task Authenticate(bool prompt)
    {
        try
        {
            var activity = Activity;
            await OnUiThread(activity, () => PlayGamesSdk.Initialize(activity));
            var client = PlayGames.GetGamesSignInClient(activity);
            var result = await (prompt ? client.SignIn() : client.IsAuthenticated()).AsAsync<AuthenticationResult>();
            if (result?.IsAuthenticated != true)
            {
                GooglePlayGamesServices.LastError = "The player is not signed in to Google Play Games.";
                return;
            }
            var player = (await PlayGames.GetPlayersClient(activity).GetCurrentPlayer().AsAsync<Java.Lang.Object>()).JavaCast<IPlayer>();
            PlayerId = player?.PlayerId ?? "";
            PlayerName = player?.DisplayName ?? "";
            SignedIn = true;
            GooglePlayGamesServices.LastError = null;
            GooglePlayGamesPlugin.Log.Info($"Signed in to Google Play Games.");
        }
        catch (Exception error) { GooglePlayGamesServices.LastError = "Google Play Games sign-in failed: " + error.GetBaseException().Message; }
    }

    private async Task Ready()
    {
        if (signIn != null) await signIn;
        if (!SignedIn) throw new InvalidOperationException(GooglePlayGamesServices.LastError ?? "The player is not signed in to Google Play Games.");
    }

    public async Task<bool> UnlockAchievement(string name)
    {
        var id = Id(settings.Achievements, name, "achievement");
        await Ready();
        await PlayGames.GetAchievementsClient(Activity).UnlockImmediate(id).AsAsync();
        return true;
    }

    public async Task<bool> SubmitScore(string leaderboard, long score)
    {
        var id = Id(settings.Leaderboards, leaderboard, "leaderboard");
        await Ready();
        await PlayGames.GetLeaderboardsClient(Activity).SubmitScoreImmediate(id, score).AsAsync<Java.Lang.Object>();
        return true;
    }

    public async Task<IReadOnlyList<GooglePlayScore>> LoadScores(string leaderboard, GooglePlayScoreScope scope, int count = 25)
    {
        var id = Id(settings.Leaderboards, leaderboard, "leaderboard");
        count = Math.Clamp(count, 1, 25);
        await Ready();
        var client = PlayGames.GetLeaderboardsClient(Activity);
        var collection = scope == GooglePlayScoreScope.Friends ? LeaderboardVariant.CollectionFriends : LeaderboardVariant.CollectionPublic;
        var task = scope == GooglePlayScoreScope.AroundPlayer
            ? client.LoadPlayerCenteredScores(id, LeaderboardVariant.TimeSpanAllTime, collection, count, true)
            : client.LoadTopScores(id, LeaderboardVariant.TimeSpanAllTime, collection, count, true);
        var data = (await task.AsAsync<Java.Lang.Object>()).JavaCast<AnnotatedData>();
        var scores = data?.Get()?.JavaCast<LeaderboardsClientLeaderboardScores>();
        if (scores == null) return [];
        try
        {
            var buffer = scores.Scores;
            var rows = new List<GooglePlayScore>(buffer?.Count ?? 0);
            for (var i = 0; i < (buffer?.Count ?? 0); i++)
                if (buffer!.Get(i)?.JavaCast<ILeaderboardScore>() is { } row)
                {
                    var holder = row.ScoreHolder?.PlayerId ?? "";
                    rows.Add(new(holder, row.ScoreHolderDisplayName ?? "Player", row.Rank, row.RawScore, holder.Length > 0 && holder == PlayerId,
                        row.ScoreHolderIconImageUri?.ToString() ?? ""));
                }
            return rows;
        }
        finally { scores.Release(); }
    }

    public Task<GooglePlayImage?> LoadImage(string uri, int size = 64)
    {
        if (uri.Length == 0) return Task.FromResult<GooglePlayImage?>(null);
        var activity = Activity;
        var done = new TaskCompletionSource<GooglePlayImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Play Games pictures are content:// URIs that only Google's ImageManager can open; it calls back on the UI thread.
        activity.RunOnUiThread(() =>
        {
            try
            {
                global::Android.Gms.Common.Images.ImageManager.Create(activity)!
                    .LoadImage(new ImageLoaded(done, size), global::Android.Net.Uri.Parse(uri));
            }
            catch (Exception error) { done.TrySetException(error); }
        });
        return done.Task;
    }

    private sealed class ImageLoaded(TaskCompletionSource<GooglePlayImage?> done, int size)
        : Java.Lang.Object, global::Android.Gms.Common.Images.ImageManager.IOnImageLoadedListener
    {
        public void OnImageLoaded(global::Android.Net.Uri uri, global::Android.Graphics.Drawables.Drawable? drawable, bool isRequestedDrawable)
        {
            try
            {
                if (drawable == null || !isRequestedDrawable) { done.TrySetResult(null); return; }
                using var bitmap = global::Android.Graphics.Bitmap.CreateBitmap(size, size, global::Android.Graphics.Bitmap.Config.Argb8888!)!;
                using (var canvas = new global::Android.Graphics.Canvas(bitmap))
                {
                    drawable.SetBounds(0, 0, size, size);
                    drawable.Draw(canvas);
                }
                var pixels = new int[size * size];
                bitmap.GetPixels(pixels, 0, size, 0, 0, size, size);
                var rgba = new byte[pixels.Length * 4];
                for (var i = 0; i < pixels.Length; i++)
                {
                    var argb = pixels[i];
                    rgba[i * 4] = (byte)(argb >> 16);
                    rgba[i * 4 + 1] = (byte)(argb >> 8);
                    rgba[i * 4 + 2] = (byte)argb;
                    rgba[i * 4 + 3] = (byte)(argb >>> 24);
                }
                done.TrySetResult(new(size, size, rgba));
            }
            catch (Exception error) { done.TrySetException(error); }
        }
    }

    private static string Id(Dictionary<string, GooglePlayGamesEntry> table, string name, string kind)
        => table.TryGetValue(name, out var entry) && entry.Id.Length > 0 ? entry.Id
            : throw new InvalidOperationException($"No Play Games ID for {kind} '{name}'. Set it in Player Settings > Google Play Games.");

    private static Task OnUiThread(Activity activity, Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        activity.RunOnUiThread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
        });
        return done.Task;
    }
}
