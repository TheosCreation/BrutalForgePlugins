# Epic Online Services

`brutalforge.epiconlineservices`: Epic Games Store support for BrutalForge games.

- **Runtime:** Epic account sign-in, the Epic overlay, achievements, stats, leaderboards and cloud saves (Player Data Storage), through hand-written bindings to the EOS C SDK (written against SDK 1.16.3; newer runtimes accept them).
- **Editor:** a Player Settings section, a **Download BuildPatchTool** button, and **Epic Games Store** as an upload destination in **File > Build Player**.

One build can ship on Steam and Epic. When the Epic Games Launcher starts the game (`-EpicPortal`, `-AUTH_TYPE=exchangecode`), Epic signs in and the Steamworks plugin stays off. Other launches skip Epic unless **Sign-in outside the launcher** is set.

## Setup

1. Install the plugin in **Project > Package Manager**.
2. Copy `EOSSDK-Win64-Shipping.dll` from the EOS SDK (`SDK/Bin`, downloaded from the Developer Portal) into the installed plugin folder, `<game>/Packages/Installed/brutalforge.epiconlineservices/<version>/`. The Package Manager's runtime button does the same.
3. Open **Player Settings > Epic Online Services** and fill in the values from the [Developer Portal](https://dev.portal.epicgames.com):

| Setting | Where it comes from |
| --- | --- |
| Product ID, Sandbox ID, Deployment ID | Product Settings > SDK Download & Credentials |
| Client ID, Client secret | Product Settings > Clients: a client with the **GameClient** policy. It ships in the game. |
| Encryption key | **Generate** once. It encrypts cloud saves, so never change it after release. |

Settings live in `ProjectSettings/epic.json`. Player builds ship that file without its `publishing` section.

### Testing outside the launcher

- **Editor Play:** choose **Project > Play Platform > Epic**. Play then runs Epic only (Steam stays off) and signs in through the account portal, even with **LauncherOnly**. **Auto** restores the normal rules; **None** runs offline.
- **Test sandbox:** fill **Test sandbox ID** and **Test deployment ID** (normally Dev). Launches outside the Epic Games Launcher use them; launcher launches use the IDs the launcher passes.
- **DeveloperTool**: run the Developer Authentication Tool from the EOS SDK (`SDK/Tools`), sign in, then enter its address and credential name.
- **AccountPortal**: uses the player's saved Epic login, or opens the Epic sign-in page.

## Game API

```csharp
using BrutalForge.EpicOnlineServices;

if (EpicServices.Current is { } epic)            // null when this launch does not use Epic
{
    await epic.UnlockAchievements(["Beat_The_Game"]);
    await epic.Leaderboards.SubmitScore("Level1_BestTime", milliseconds); // ingests a stat
    var top = await epic.Leaderboards.QueryRanks("Level1_BestTime");
    await epic.CloudStorage.WriteFile("slot-1.json", bytes);
    var saved = await epic.CloudStorage.ReadFile("slot-1.json");    // null when missing
}
```

- Calls made before sign-in finishes wait for it, and fail if it fails.
- Tasks complete on the player's main thread, during `PlatformServices.Update`.
- `EpicServices.LastError` explains why a session did not start or sign in.
- Achievement, stat and leaderboard IDs use letters, digits and underscores.
- An Epic leaderboard ranks a stat. For a best time, create a stat with aggregation **MIN** and a leaderboard on it.

## Uploading to the Epic Games Store

1. In Player Settings, tick **Configure Epic Games Store publishing**. Enter the Organization ID and the Artifact ID (Product Settings > Artifacts and Namespaces).
2. Click **Download BuildPatchTool**. Epic's public package installs to `%LOCALAPPDATA%/BrutalForge/Tools/BuildPatchTool`. Leave the path blank to use the newest download.
3. Enter the **BPT credentials** (Product Settings > BPT Credentials), then click **Save credentials for this Windows user**.
   - They are stored in `%APPDATA%/BrutalForge/Epic/bpt-credentials.json`, never in the project.
   - On build machines, the `BPT_CLIENT_ID` and `BPT_CLIENT_SECRET` environment variables override the file.
4. Open **File > Build Player**, tick Windows and **Epic Games Store**, then click **Build and Upload**. Other stores ticked in the same window upload from the same build.
   - The editor builds Windows, then runs `BuildPatchTool -mode=UploadBinary` with a unique build version. `.pdb` files are excluded.
   - The secret reaches the tool through an environment variable, never on the command line.
   - If you set **Label after upload**, the tool also runs `-mode=LabelBinary`. Otherwise, label the build in the Developer Portal to release it.

## Checks

```powershell
dotnet build Plugins/EpicOnlineServices/Tests/EpicOnlineServices.Checks/EpicOnlineServices.Checks.csproj -c AttackValidation -v quiet
.build/bin/EpicOnlineServices.Checks/AttackValidation/net10.0/EpicOnlineServices.Checks.exe [--native <path to EOSSDK-Win64-Shipping.dll>]
```

`--native` also drives the real SDK: it creates a platform and runs a sign-in that fails on purpose. This proves the bindings and callbacks work.
