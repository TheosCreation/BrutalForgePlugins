using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using BrutalForge.EpicOnlineServices;
using BrutalForge.EpicOnlineServices.Editor;
using BrutalForge.Runtime.Plugins;

// Executable checks for the Epic Online Services plugin. Run from the engine root:
//   dotnet .build/bin/EpicOnlineServices.Checks/AttackValidation/net10.0/EpicOnlineServices.Checks.dll [--native <EOSSDK-Win64-Shipping.dll>]
// --native also drives the real EOS SDK: initialize, create a platform, sign in through an unreachable Developer
// Authentication Tool and confirm the failure arrives through the native callbacks without crashing.
var failures = 0;
void Check(bool condition, string message)
{
    if (condition) return;
    failures++;
    Console.Error.WriteLine("FAIL: " + message);
}
void Throws<T>(Action action, string message) where T : Exception
{
    try { action(); Check(false, message + " (no exception)"); }
    catch (T) { }
    catch (Exception error) { Check(false, $"{message} (threw {error.GetType().Name}: {error.Message})"); }
}
var scratch = Path.Combine(Path.GetTempPath(), "epic-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
try
{
    // Native struct layouts, computed by hand from the 1.16.3 headers for 64-bit (8-byte pointers, natural alignment).
    var layouts = new (Type Type, int Size)[]
    {
        (typeof(Eos.InitializeOptions), 72), (typeof(Eos.PlatformOptions), 144),
        (typeof(Eos.AuthCredentials), 48), (typeof(Eos.AuthLoginOptions), 32),
        (typeof(Eos.AuthLoginCallbackInfo), 56), (typeof(Eos.ConnectCredentials), 24),
        (typeof(Eos.ConnectLoginOptions), 24), (typeof(Eos.ConnectLoginCallbackInfo), 32),
        (typeof(Eos.UnlockAchievementsOptions), 32), (typeof(Eos.IngestData), 24),
        (typeof(Eos.IngestStatOptions), 40), (typeof(Eos.LeaderboardRecord), 32),
        (typeof(Eos.FileMetadata), 40), (typeof(Eos.ReadFileOptions), 48),
        (typeof(Eos.ReadFileDataCallbackInfo), 48), (typeof(Eos.WriteFileOptions), 48),
        (typeof(Eos.WriteFileDataCallbackInfo), 32), (typeof(Eos.LogMessage), 24),
        (typeof(Eos.UiDisplaySettingsUpdatedCallbackInfo), 16),
    };
    foreach (var (type, size) in layouts)
        Check(Marshal.SizeOf(type) == size, $"{type.Name} is {Marshal.SizeOf(type)} bytes, expected {size}");
    Check(Marshal.OffsetOf<Eos.PlatformOptions>(nameof(Eos.PlatformOptions.Flags)) == 88, "PlatformOptions.Flags offset");
    Check(Marshal.OffsetOf<Eos.PlatformOptions>(nameof(Eos.PlatformOptions.CacheDirectory)) == 96, "PlatformOptions.CacheDirectory offset");
    Check(Marshal.OffsetOf<Eos.ReadFileDataCallbackInfo>(nameof(Eos.ReadFileDataCallbackInfo.DataChunk)) == 40, "ReadFileDataCallbackInfo.DataChunk offset");

    // Launcher arguments.
    var launch = EpicLaunchArguments.Parse(["Game.exe", "-AUTH_LOGIN=unused", "-AUTH_PASSWORD=abc123", "-AUTH_TYPE=exchangecode", "-epicapp=Artifact",
        "-epicenv=Prod", "-EpicPortal", "-epicusername=\"Some Player\"", "-epicsandboxid=sandbox1", "-epicdeploymentid=deploy1"]);
    Check(launch.FromLauncher && launch.ExchangeCode == "abc123", "exchange code parsed");
    Check(launch.UserName == "Some Player" && launch.SandboxId == "sandbox1" && launch.DeploymentId == "deploy1", "launcher values parsed");
    var plain = EpicLaunchArguments.Parse(["Game.exe", "--smoke-test"]);
    Check(!plain.FromLauncher && plain.ExchangeCode == "", "plain launch is not from the launcher");
    Check(!EpicServices.ShouldStart(new EpicSettings(), plain), "LauncherOnly skips plain launches");
    Check(EpicServices.ShouldStart(new EpicSettings(), launch), "LauncherOnly starts from the launcher");
    Check(!EpicServices.ShouldStart(new EpicSettings { Enabled = false }, launch), "disabled never starts");
    Check(EpicServices.ShouldStart(new EpicSettings { LoginMode = EpicLoginMode.DeveloperTool }, plain), "DeveloperTool starts outside the launcher");
    Check(EpicServices.ShouldStart(new EpicSettings(), plain, selected: true), "chosen platform starts outside the launcher");
    Check(!EpicServices.ShouldStart(new EpicSettings { Enabled = false }, plain, selected: true), "chosen but disabled never starts");
    var ids = new EpicSettings { SandboxId = "live", DeploymentId = "liveDeploy", TestSandboxId = "dev", TestDeploymentId = "devDeploy" };
    Check(ids.DeploymentFor(plain) == ("dev", "devDeploy"), "outside the launcher uses the test sandbox");
    Check(ids.DeploymentFor(launch) == ("sandbox1", "deploy1"), "launcher sandbox wins");
    Check(ids.DeploymentFor(EpicLaunchArguments.Parse(["-EpicPortal"])) == ("live", "liveDeploy"), "launcher without IDs uses the release sandbox");
    Check((ids with { TestDeploymentId = "" }).DeploymentFor(plain) == ("live", "liveDeploy"), "half a test pair is ignored");

    // Settings.
    Check(new EpicSettings().MissingRuntimeSetting() == "Product ID", "missing product ID reported");
    Check(EpicSettings.IsValidEncryptionKey(EpicEditorSettings.NewEncryptionKey()), "generated encryption key is valid");
    Check(!EpicSettings.IsValidEncryptionKey("abc"), "short encryption key rejected");
    var project = Path.Combine(scratch, "Project");
    Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));
    File.WriteAllText(EpicEditorSettings.PathFor(project), """{ "futureField": 7, "productId": "old" }""");
    EpicEditorSettings.Save(project, new EpicSettings { ProductId = "p", LoginMode = EpicLoginMode.AccountPortal, Publishing = new() { ArtifactId = "a" } });
    var saved = JsonNode.Parse(File.ReadAllText(EpicEditorSettings.PathFor(project)))!.AsObject();
    Check((int?)saved["futureField"] == 7, "unknown settings fields preserved");
    Check((string?)saved["loginMode"] == "AccountPortal", "login mode saved as text");
    var reloaded = EpicEditorSettings.Load(project);
    Check(reloaded.ProductId == "p" && reloaded.LoginMode == EpicLoginMode.AccountPortal && reloaded.Publishing?.ArtifactId == "a", "settings round trip");
    EpicEditorSettings.Save(project, reloaded with { Publishing = null });
    Check(!JsonNode.Parse(File.ReadAllText(EpicEditorSettings.PathFor(project)))!.AsObject().ContainsKey("publishing"), "disabling publishing removes it");

    // Per-user credentials.
    var credentialsPath = Path.Combine(scratch, "credentials", "bpt.json");
    new EpicPublishingCredentials("client", "secret-value").Save(credentialsPath);
    var previousId = Environment.GetEnvironmentVariable(EpicPublishingCredentials.ClientIdVariable);
    var previousSecret = Environment.GetEnvironmentVariable(EpicPublishingCredentials.ClientSecretVariable);
    Environment.SetEnvironmentVariable(EpicPublishingCredentials.ClientIdVariable, null);
    Environment.SetEnvironmentVariable(EpicPublishingCredentials.ClientSecretVariable, null);
    try
    {
        var credentials = EpicPublishingCredentials.Load(credentialsPath);
        Check(credentials is { ClientId: "client", ClientSecret: "secret-value", Complete: true }, "credentials round trip");
        Check(!credentials.ToString().Contains("secret-value"), "credentials ToString hides the secret");
        Environment.SetEnvironmentVariable(EpicPublishingCredentials.ClientSecretVariable, "from-env");
        Check(EpicPublishingCredentials.Load(credentialsPath).ClientSecret == "from-env", "environment overrides the stored secret");
        new EpicPublishingCredentials("", "").Save(credentialsPath);
        Check(!File.Exists(credentialsPath), "empty credentials delete the file");
    }
    finally
    {
        Environment.SetEnvironmentVariable(EpicPublishingCredentials.ClientIdVariable, previousId);
        Environment.SetEnvironmentVariable(EpicPublishingCredentials.ClientSecretVariable, previousSecret);
    }

    // Build Patch Tool arguments: the secret is passed by environment variable only.
    var publishSettings = new EpicSettings { ProductId = "prod", Publishing = new() { OrganizationId = "org", ArtifactId = "art", AppArgs = "", Label = "Test", LabelSandboxId = "sb" } };
    var bptCredentials = new EpicPublishingCredentials("cid", "TOP-SECRET");
    var build = Path.Combine(scratch, "Build");
    Directory.CreateDirectory(Path.Combine(build, "Data"));
    File.WriteAllText(Path.Combine(build, "Game.exe"), "");
    File.WriteAllText(Path.Combine(build, "Game.pdb"), "");
    File.WriteAllText(Path.Combine(build, "Data", "Native.pdb"), "");
    var upload = BuildPatchTool.UploadArguments(publishSettings, bptCredentials, build + "\\", "v1", "Game.exe", Path.Combine(scratch, "Cloud"), null);
    Check(upload.StartsWith("-mode=UploadBinary") && upload.Contains("-OrganizationId=\"org\"") && upload.Contains("-ProductId=\"prod\"") && upload.Contains("-ArtifactId=\"art\""), "upload IDs");
    Check(upload.Contains("-ClientSecretEnvVar=") && !upload.Contains("TOP-SECRET"), "upload passes the secret by environment variable");
    Check(upload.Contains("-AppArgs=\"\"") && upload.Contains($"-BuildRoot=\"{Path.GetFullPath(build).TrimEnd('\\')}\""), "upload paths are quoted without a trailing backslash");
    var label = BuildPatchTool.LabelArguments(publishSettings, bptCredentials, "v1");
    Check(label.Contains("-mode=LabelBinary") && label.Contains("-Label=\"Test\"") && label.Contains("-Platform=\"Windows\"") && label.Contains("-SandboxId=\"sb\""), "label arguments");
    Throws<InvalidDataException>(() => BuildPatchTool.UploadArguments(publishSettings with { Publishing = publishSettings.Publishing! with { AppArgs = "a\"b" } }, bptCredentials, build, "v", "Game.exe", scratch, null), "quotes rejected");
    Check(BuildPatchTool.AppLaunch(build, "") == "Game.exe", "single executable picked");
    File.WriteAllText(Path.Combine(build, "Other.exe"), "");
    Throws<InvalidDataException>(() => BuildPatchTool.AppLaunch(build, ""), "two executables need a setting");
    Check(BuildPatchTool.AppLaunch(build, "Game.exe") == "Game.exe", "configured executable used");
    Check(BuildPatchTool.BuildVersion("You're Here Again", new DateTime(2026, 12, 3, 15, 45, 0, DateTimeKind.Utc)) == "You-re-Here-Again-20261203-154500-win64", "build version is sanitized and unique");
    var ignore = BuildPatchTool.WriteIgnoreList(build, Path.Combine(scratch, "work"));
    Check(ignore != null && File.ReadAllText(ignore).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x).SequenceEqual(["Data/Native.pdb", "Game.pdb"]), "ignore list excludes debug symbols");
    Throws<InvalidDataException>(() => BuildPatchTool.Validate(publishSettings, new("", ""), "x"), "missing credentials rejected");
    Throws<FileNotFoundException>(() => BuildPatchTool.Validate(publishSettings, bptCredentials, null), "missing tool rejected");

    // Build Patch Tool install layout and newest-version lookup.
    var installRoot = Path.Combine(scratch, "Tools");
    foreach (var version in new[] { "1.8.8", "1.10.0" })
    {
        var archive = Path.Combine(scratch, $"BuildPatchTool_{version}.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry(Path.GetRelativePath("root", BuildPatchTool.ExecutableIn("root")).Replace('\\', '/')).Open()))
                writer.Write("tool");
        BuildPatchTool.Extract(archive, Path.Combine(installRoot, $"BuildPatchTool_{version}"));
    }
    Check(BuildPatchTool.Find(null, installRoot) == BuildPatchTool.ExecutableIn(Path.Combine(installRoot, "BuildPatchTool_1.10.0")), "newest installed tool found");
    var evil = Path.Combine(scratch, "evil.zip");
    using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create)) zip.CreateEntry("../escape.txt");
    Throws<InvalidDataException>(() => BuildPatchTool.Extract(evil, Path.Combine(installRoot, "Evil")), "unsafe archive paths rejected");

    // Cloud file names.
    EpicClient.ValidateName("slot-1.json");
    Throws<ArgumentException>(() => EpicClient.ValidateName("Saves/slot-1.json"), "path separators rejected");
    Throws<ArgumentException>(() => EpicClient.ValidateName(new string('a', 65)), "long names rejected");

    // Player packaging ships enabled plugins' settings without their publishing section.
    var game = Path.Combine(scratch, "Game");
    var installed = Path.Combine(game, "Packages", "Installed", EpicPlugin.Id, "1.0.0");
    Directory.CreateDirectory(installed);
    Directory.CreateDirectory(Path.Combine(game, "ProjectSettings"));
    File.WriteAllText(Path.Combine(installed, "plugin.json"), $$"""{ "id": "{{EpicPlugin.Id}}", "version": "1.0.0", "apiVersion": 1, "projectSettings": ["epic.json"] }""");
    File.WriteAllText(Path.Combine(game, "Packages", "packages.lock.json"), $$"""{ "version": 1, "plugins": [ { "id": "{{EpicPlugin.Id}}", "version": "1.0.0", "sha256": "", "enabled": true } ] }""");
    File.WriteAllText(Path.Combine(game, "ProjectSettings", "epic.json"), """{ "productId": "p", "publishing": { "organizationId": "o" } }""");
    var player = Path.Combine(scratch, "Player");
    PluginRuntime.Package(game, player, "win-x64");
    var shipped = Path.Combine(player, "ProjectSettings", "epic.json");
    Check(File.Exists(shipped), "epic.json ships with the player");
    Check(File.Exists(shipped) && JsonNode.Parse(File.ReadAllText(shipped)) is JsonObject shippedSettings && (string?)shippedSettings["productId"] == "p" && !shippedSettings.ContainsKey("publishing"), "shipped settings omit publishing");
    File.WriteAllText(Path.Combine(game, "Packages", "packages.lock.json"), $$"""{ "version": 1, "plugins": [ { "id": "{{EpicPlugin.Id}}", "version": "1.0.0", "sha256": "", "enabled": false } ] }""");
    PluginRuntime.Package(game, player, "win-x64");
    Check(!File.Exists(shipped), "disabled plugin's settings are removed from the player");

    // Optional: the real SDK.
    var nativeIndex = Array.IndexOf(args, "--native");
    if (nativeIndex >= 0)
    {
        var dll = Path.GetFullPath(args[nativeIndex + 1]);
        new EpicPlugin().Initialize(new PluginContext(Path.GetDirectoryName(dll)!));
        var settings = new EpicSettings
        {
            ProductId = new string('a', 32), SandboxId = new string('b', 32), DeploymentId = new string('c', 32),
            ClientId = "xyza7891" + new string('d', 24), ClientSecret = "not-a-real-secret", EncryptionKey = EpicEditorSettings.NewEncryptionKey(),
            LoginMode = EpicLoginMode.DeveloperTool, DeveloperToolHost = "127.0.0.1:1", DeveloperToolCredential = "nobody", Overlay = false
        };
        using var client = new EpicClient(settings, plain, "EpicChecks");
        var files = client.CloudStorage.ListFiles();
        var started = Environment.TickCount64;
        while (EpicServices.LastError == null && Environment.TickCount64 - started < 60000)
        {
            client.Update();
            Thread.Sleep(16);
        }
        for (var i = 0; i < 10 && !files.IsCompleted; i++) { client.Update(); Thread.Sleep(16); }
        Console.WriteLine("Native sign-in result: " + (EpicServices.LastError ?? "(none)"));
        Check(EpicServices.LastError != null, "unreachable developer tool reports a sign-in error");
        Check(!client.SignedIn, "unreachable developer tool does not sign in");
        Check(files.IsFaulted, "calls waiting for sign-in fail when sign-in fails");
    }
}
finally
{
    try { Directory.Delete(scratch, true); } catch (IOException) { }
}
Console.WriteLine(failures == 0 ? "Epic Online Services checks passed." : $"{failures} Epic Online Services check(s) failed.");
return failures == 0 ? 0 : 1;
