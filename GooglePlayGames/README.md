# Google Play Games

`brutalforge.googleplaygames`: Google Play Games Services (Play Games SDK v2) for Android players: automatic sign-in, achievements and leaderboards.

| Project | Builds for | Role |
| --- | --- | --- |
| `BrutalForge.GooglePlayGames` | every platform | Settings and the API games call (`GooglePlayGamesServices.Current`, null off Android) |
| `BrutalForge.GooglePlayGames.Android` | Android (needs Android build support) | Plugin entry point and Play Games SDK calls |
| `BrutalForge.GooglePlayGames.Editor` | editor | Player Settings section |

Android builds (`tools/Build-Android.ps1`) import `android/GooglePlayGames.targets` from the installed plugin. It adds the Android assembly and the `Xamarin.GooglePlayServices.Games.V2` package to the APK, and `android/Resources/values/games.xml` puts the application ID into the app's resources. Desktop players and editors never load the Android assembly.

## Setup

1. In the Play Console, open **Play Games Services > Setup and management > Configuration**.
   - Copy the **Application ID** into **Player Settings > Google Play Games**.
   - Add an Android credential (OAuth client) for each signing key that installs the game. Play installs are signed with Google's app signing key (Play Console > Test and release > App integrity). Builds you install yourself are signed with your upload key or the Android debug key. Sign-in fails on a build whose key SHA-1 has no credential.
2. Add your achievements and leaderboards to `ProjectSettings/googleplaygames.json` with the game's names as keys:

   ```json
   {
     "applicationId": "714134161039",
     "achievements": { "Play_A_Level": { "id": "", "title": "Play A Level" } },
     "leaderboards": { "Level1_AnyPct": { "id": "", "title": "Level 1 Any%" } }
   }
   ```

3. Create each one in the Play Console with its `title` as the name. For a best-time leaderboard, use **Time (milliseconds)** formatting with **Smaller is better** ordering.
4. Fill in the IDs. On the Achievements or Leaderboards page, click **Get resources** and save the Android XML. Then click **Import Play Console resources...** in Player Settings. Entries match by key or title; type any that do not match.
5. Publish the Play Games Services changes, and add testers while the game is unpublished.

## Game API

```csharp
using BrutalForge.GooglePlayGames;

if (GooglePlayGamesServices.Current is { SignedIn: true } play)
{
    await play.UnlockAchievement("Play_A_Level");
    await play.SubmitScore("Level1_AnyPct", milliseconds);
    var top = await play.LoadScores("Level1_AnyPct", GooglePlayScoreScope.Top);   // up to 25 rows
}
```

- The SDK signs the player in when the game starts. `SignIn()` shows the Play Games prompt when that did not work.
- `GooglePlayGamesServices.LastError` explains why sign-in failed.
- A name without a Play Games ID fails its task and names the missing entry.
