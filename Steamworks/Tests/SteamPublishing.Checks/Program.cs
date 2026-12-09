using BrutalForge.Steamworks;
using BrutalForge.Steamworks.Editor;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Plugins;
using System.IO.Compression;
using System.Text.Json;

// The test executable doubles as a fake SteamCMD, so no account or network is needed.
if (args.Length > 0)
{
    var account = args[Array.IndexOf(args, "+login") + 1];
    if (account == "stream")
    {
        Console.WriteLine("Upload in progress");
        Console.Out.Flush();
        Console.Error.WriteLine("SteamCMD diagnostic");
        Console.Error.Flush();
        await Task.Delay(1000);
    }
    if (account == "wait") await Task.Delay(TimeSpan.FromMinutes(1));
    if (account == "fail") { Console.WriteLine("ERROR: upload rejected"); return 1; }
    if (account == "reauth")
    {
        var manifestPath = args[Array.IndexOf(args, "+run_app_build") + 1];
        var authenticated = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(manifestPath))!, "authenticated");
        if (!File.Exists(authenticated)) { Console.WriteLine("Logging in user test...ERROR (Access Denied)"); return 1; }
    }
    if (account == "denied") { Console.WriteLine("Logging in user test to Steam Public...ERROR (Access Denied)"); return 1; }
    if (account == "unconfirmed") { Console.WriteLine("Logged in, but no upload completed."); return 0; }
    if (!args.Contains("+run_app_build") || !File.Exists(args[Array.IndexOf(args, "+run_app_build") + 1])) return 2;
    Console.WriteLine("Successfully finished AppID 123 build.");
    return 0;
}
var root = Path.Combine(Path.GetTempPath(), "BrutalForge-SteamPublishing-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var cmdFolder = Path.Combine(root, "tools", "ContentBuilder", "builder");
    Directory.CreateDirectory(cmdFolder);
    var cmdExecutable = Path.Combine(cmdFolder, "steamcmd.exe");
    File.WriteAllText(cmdExecutable, "discovery fixture");
    Check(SteamCmdLocator.Find(root) == cmdExecutable, "Auto-find project ContentBuilder SteamCMD");
    Check(SteamCmdLocator.ResolveExecutable(cmdFolder) == cmdExecutable, "Resolve SteamCMD directory to executable");
    Check(SteamCmdLocator.ResolveExecutable(Path.Combine(root, "missing", "steamcmd.exe")) == null, "Missing SteamCMD rejected");
    File.WriteAllText(Path.Combine(root, "steam.exe"), "Steam client fixture");
    Check(SteamCmdLocator.ResolveExecutable(Path.Combine(root, "steam.exe")) == null, "Steam client is not SteamCMD");
    var login = SteamCmdLogin.CreateStartInfo(cmdExecutable, "test-account");
    Check(login.UseShellExecute && login.WindowStyle == System.Diagnostics.ProcessWindowStyle.Normal && !login.RedirectStandardInput,
        "Interactive SteamCMD login uses a visible console");
    var loginScript = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(login.ArgumentList.Last()));
    Check(login.WorkingDirectory == cmdFolder && login.ArgumentList.Contains("-EncodedCommand") && loginScript.Contains("Read-Host 'Steam password' -AsSecureString") && !loginScript.Contains("run_app_build"),
        "Sign-in requests a fresh password instead of retrying rejected cached credentials");
    Check(loginScript.Contains(cmdExecutable) && loginScript.Contains("'+login' $steamLoginAccount $steamLoginPassword"), "Fresh credentials use the uploader's SteamCMD installation");
    await Reject(() => { SteamCmdLogin.CreateStartInfo(cmdExecutable, ""); return Task.CompletedTask; }, "Sign-in requires an account");
    var content = Path.Combine(root, "Windows build");
    Directory.CreateDirectory(content);
    File.WriteAllText(Path.Combine(content, "Game.exe"), "test");
    var settings = new SteamSettings { AppId = 123, Publishing = new() { WindowsDepotId = 456, SteamCmdPath = Environment.ProcessPath!, Account = "builder" } };
    var manifest = SteamPublisher.CreateManifest(settings, content, root);
    Check(manifest.Contains("\"AppID\" \"123\"") && manifest.Contains("\"456\""), "App/depot IDs");
    Check(manifest.Contains("Windows build") && manifest.Contains("*.pdb") && manifest.Contains("\"FileExclusion\" \"DoNotIncludeWhenShipping\\\\*\"") && manifest.Contains("steam_appid.txt"), "Content/exclusions");
    Check(!manifest.Contains("SetLive"), "Upload-only default");
    Check(SteamPublisher.CreateManifest(settings with { Publishing = settings.Publishing with { Branch = "testing" } }, content, root).Contains("\"SetLive\" \"testing\""), "Beta branch");
    await Reject(() => { SteamPublisher.Validate(settings with { AppId = 0 }); return Task.CompletedTask; }, "Missing App ID");
    await Reject(() => { SteamPublisher.Validate(settings with { Publishing = settings.Publishing with { Branch = "default" } }); return Task.CompletedTask; }, "Default branch");
    await Reject(() => { SteamPublisher.CreateManifest(settings with { Publishing = settings.Publishing with { Description = "bad\"value" } }, content, root); return Task.CompletedTask; }, "VDF injection");
    Check(SteamPublisher.TransientUploadFailure("[2026-11-25 11:47:15]: ERROR! Failed uploading manifest (bytes 0 sent, HTTP error 504)") == "HTTP error 504", "Steam 504 is transient");
    Check(SteamPublisher.TransientUploadFailure("Retrying... \nERROR (No Connection)\n") == "no connection to Steam", "Steam no-connection is transient");
    Check(SteamPublisher.TransientUploadFailure("ERROR! Build for depot 3386152 failed : Access Denied") == null, "Depot denial is not transient");
    Check((await SteamPublisher.UploadAsync(settings, content, default)).Contains("Successfully finished"), "Confirmed upload");
    await Reject(() => SteamPublisher.UploadAsync(settings with { Publishing = settings.Publishing with { Account = "fail" } }, content, default), "Failed upload");
    await Reject(() => SteamPublisher.UploadAsync(settings with { Publishing = settings.Publishing with { Account = "unconfirmed" } }, content, default), "Zero exit without confirmation");
    try
    {
        await SteamPublisher.UploadAsync(settings with { Publishing = settings.Publishing with { Account = "denied" } }, content, default);
        throw new Exception("Denied login was accepted");
    }
    catch (InvalidOperationException error)
    {
        Check(error.Message.StartsWith("SteamCMD login failed before upload.") && error.Message.Contains("Sign in to SteamCMD"), "Access Denied points to interactive sign-in");
    }
    var firstOutput = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var streamedLines = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var streaming = SteamPublisher.UploadAsync(settings with { Publishing = settings.Publishing with { Account = "stream" } }, content, default,
        line => { streamedLines.Enqueue(line); if (line.Contains("Upload in progress")) firstOutput.TrySetResult(line); });
    await firstOutput.Task.WaitAsync(TimeSpan.FromSeconds(10));
    Check(!streaming.IsCompleted, "Console receives SteamCMD output before upload finishes");
    await streaming;
    Check(streamedLines.Any(line => line.Contains("SteamCMD diagnostic")), "SteamCMD stderr also streams to Console");
    var signIns = 0;
    var autoSettings = settings with { Publishing = settings.Publishing with { Account = "reauth" } };
    var autoOutput = await SteamPublisher.UploadWithSignInAsync(autoSettings, content, default, signIn: _ => {
        signIns++;
        File.WriteAllText(Path.Combine(root, ".steampipe", "authenticated"), "test login");
        return Task.CompletedTask;
    });
    Check(signIns == 1 && autoOutput.Contains("Successfully finished"), "Failed cached login signs in and retries existing build automatically");
    signIns = 0;
    await SteamPublisher.UploadWithSignInAsync(settings, content, default, signIn: _ => { signIns++; return Task.CompletedTask; });
    Check(signIns == 0, "Valid cached login skips interactive prompt");
    await Reject(() => SteamPublisher.UploadWithSignInAsync(settings with { Publishing = settings.Publishing with { Account = "denied" } }, content, default,
        signIn: _ => { signIns++; return Task.CompletedTask; }), "Still-denied login stops after one sign-in");
    Check(signIns == 1, "Failed authentication does not loop password prompts");
    signIns = 0;
    await Reject(() => SteamPublisher.UploadWithSignInAsync(settings with { Publishing = settings.Publishing with { Account = "fail" } }, content, default,
        signIn: _ => { signIns++; return Task.CompletedTask; }), "Non-authentication upload failures do not trigger sign-in");
    Check(signIns == 0, "Depot failures do not open sign-in");
    using var cancelledSignIn = new CancellationTokenSource();
    try {
        await SteamPublisher.UploadWithSignInAsync(settings with { Publishing = settings.Publishing with { Account = "denied" } }, content, cancelledSignIn.Token,
            signIn: _ => { cancelledSignIn.Cancel(); return Task.CompletedTask; });
        throw new Exception("Cancelled sign-in resumed upload");
    } catch (OperationCanceledException) { Console.WriteLine("PASS: Cancelled sign-in does not retry upload"); }
    var automaticLogin = SteamCmdLogin.CreateStartInfo(cmdExecutable, "test-account", keepWindowOpen: false);
    Check(!automaticLogin.ArgumentList.Contains("-NoExit"), "Automatic sign-in returns after SteamCMD quits");
    using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
    try { await SteamPublisher.UploadAsync(settings with { Publishing = settings.Publishing with { Account = "wait" } }, content, cancellation.Token); throw new Exception("Cancellation ignored"); }
    catch (OperationCanceledException) { Console.WriteLine("PASS: Cancellation"); }
    var menus = new List<(string Label, bool Enabled)>();
    var destinations = new List<EditorPublishDestination>();
    var plugin = new SteamworksEditorPlugin();
    EditorPlayerSettingsSection? section = null;
    plugin.Initialize(new EditorPluginContext {
        ProjectRoot = root, Scene = () => null!, Selection = () => null, Change = action => action(),
        RegisterMenu = (_, _) => { }, Select = _ => { }, RegisterMeshAsset = (_, _) => "",
        RegisterPlayerSettings = value => section = value,
        RegisterBuildMenu = (label, _, enabled) => menus.Add((label, enabled)), BuildWindowsAndPublish = _ => { }, BuildAndPublish = (_, _) => { },
        RegisterPublishDestination = destinations.Add
    });
    Check(destinations is [{ Id: "steam" } steam] && steam.Targets.SequenceEqual(["win-x64", "linux-x64"]), "Steam is a Build Player destination for Windows and Linux");
    Check(menus.Count == 0, "Steam adds no separate build menu items");
    Check(section != null && !menus.Any(item => item.Label.Contains("Settings")), "Settings section registered in Player Settings only");
    section!.Save();
    var saved = SteamEditorSettings.Load(root);
    Check(saved.Publishing == null && saved.Enabled, "Publishing is optional for runtime settings");
    await Reject(() => { SteamPublisher.Validate(saved); return Task.CompletedTask; }, "Upload without optional publishing configured");
    SteamEditorSettings.Save(root, settings with { LobbyNamespace = "TestGame", RestartThroughSteam = true });
    section.Reload();
    section.Save();
    saved = SteamEditorSettings.Load(root);
    Check(saved.AppId == 123 && saved.Publishing?.WindowsDepotId == 456 && saved.RestartThroughSteam && saved.LobbyNamespace == "TestGame", "Player Settings save/reload preserves runtime and publishing fields");
    var linuxSettings = settings with { Publishing = settings.Publishing with { LinuxDepotId = 789 } };
    SteamPublisher.Validate(linuxSettings, "linux-x64");
    SteamPublisher.Validate(linuxSettings, "win-x64", "linux-x64");
    var linuxDirectory = Path.Combine(root, "Linux build");
    Directory.CreateDirectory(linuxDirectory);
    File.WriteAllText(Path.Combine(linuxDirectory, "Game"), "linux content");
    var both = new Dictionary<string, string> { ["win-x64"] = content, ["linux-x64"] = linuxDirectory };
    var combinedManifest = SteamPublisher.CreateManifest(linuxSettings, both, root);
    Check(combinedManifest.Contains("\"456\"") && combinedManifest.Contains("\"789\"") && combinedManifest.Contains("Windows build") && combinedManifest.Contains("Linux build"), "Combined manifest separates Windows and Linux depot roots");
    var linuxManifest = SteamPublisher.CreateManifest(linuxSettings, new Dictionary<string, string> { ["linux-x64"] = linuxDirectory }, root);
    Check(linuxManifest.Contains("\"789\"") && !linuxManifest.Contains("\"456\""), "Linux-only upload excludes Windows depot");
    await Reject(() => { SteamPublisher.Validate(settings, "linux-x64"); return Task.CompletedTask; }, "Linux depot is required only for Linux publishing");
    await Reject(() => { SteamPublisher.Validate(linuxSettings with { Publishing = linuxSettings.Publishing with { LinuxDepotId = 456 } }, "win-x64", "linux-x64"); return Task.CompletedTask; }, "Combined builds reject identical depot IDs");
    Check((await SteamPublisher.UploadAsync(linuxSettings, both, default)).Contains("Successfully finished"), "Combined upload uses one app-build invocation");
    Check(destinations[0].Targets.Contains("linux-x64"), "Linux publishing available");
    var sharedJson = File.ReadAllText(SteamEditorSettings.PathFor(root));
    Check(sharedJson.Split("\"appId\"").Length == 2, "App ID stored once");
    var legacyRoot = Path.Combine(root, "LegacyGame");
    Directory.CreateDirectory(Path.Combine(legacyRoot, "ProjectSettings"));
    SteamEditorSettings.Save(legacyRoot, new SteamSettings { AppId = 789, LobbyNamespace = "Existing" });
    var legacy = Path.Combine(legacyRoot, "ProjectSettings", "steam-publishing.json");
    File.WriteAllText(legacy, """{"appId":123,"windowsDepotId":456,"account":"old-account"}""");
    var migrated = SteamEditorSettings.Load(legacyRoot);
    Check(migrated.AppId == 789 && migrated.Publishing?.WindowsDepotId == 456 && migrated.LobbyNamespace == "Existing", "Migration keeps shared App ID and runtime fields");
    Check(!File.Exists(legacy) && File.Exists(legacy + ".migrated"), "Legacy settings backed up once");
    SteamEditorSettings.Save(legacyRoot, migrated with { Publishing = null });
    Check(SteamEditorSettings.Load(legacyRoot).Publishing == null, "Disabling publishing does not reimport old settings");
    var fallbackRoot = Path.Combine(root, "PublishingOnlyGame");
    Directory.CreateDirectory(Path.Combine(fallbackRoot, "ProjectSettings"));
    File.WriteAllText(Path.Combine(fallbackRoot, "ProjectSettings", "steam-publishing.json"), """{"appId":123,"windowsDepotId":456}""");
    Check(SteamEditorSettings.Load(fallbackRoot).AppId == 123, "Legacy App ID used when runtime App ID is unset");
    var archivePath = Path.Combine(root, "steamworks.bfplugin");
    using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
    {
        using (var writer = new StreamWriter(archive.CreateEntry("plugin.json").Open()))
            writer.Write(JsonSerializer.Serialize(new PluginManifest { Id = "brutalforge.steamworks", Name = "Steamworks", EntryAssembly = "BrutalForge.Steamworks.dll", EntryType = "BrutalForge.Steamworks.SteamPlugin", EditorAssembly = "BrutalForge.Steamworks.Editor.dll" }, PluginJson.Options));
        archive.CreateEntryFromFile(typeof(SteamPublisher).Assembly.Location, "BrutalForge.Steamworks.Editor.dll");
        archive.CreateEntryFromFile(typeof(SteamSettings).Assembly.Location, "BrutalForge.Steamworks.dll");
    }
    var manager = new PluginManager(Path.Combine(root, "OtherGame"));
    await manager.InstallFileAsync(archivePath);
    var installed = manager.Installed.Single();
    Check(installed.Id == "brutalforge.steamworks" && File.Exists(Path.Combine(manager.InstalledDirectory(installed), "BrutalForge.Steamworks.Editor.dll")), "Combined Steamworks package installation");
    Console.WriteLine("Steam publishing checks passed.");
    return 0;
}
finally { Directory.Delete(root, true); }
static void Check(bool result, string label) { if (!result) throw new Exception(label); Console.WriteLine("PASS: " + label); }
static async Task Reject(Func<Task> action, string label)
{
    try { await action(); }
    catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { Console.WriteLine("PASS: " + label); return; }
    throw new Exception(label + " was accepted");
}
