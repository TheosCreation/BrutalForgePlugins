using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Text;

namespace BrutalForge.EpicOnlineServices.Editor;

/// <summary>Player Settings section and Build menu entry for Epic Online Services and Epic Games Store uploads.</summary>
public sealed class EpicEditorPlugin : IEditorPlugin
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly string[] RuntimeFields = ["Product ID", "Sandbox ID", "Deployment ID", "Test sandbox ID (blank = Sandbox ID)", "Test deployment ID", "Client ID", "Client secret", "Encryption key", "Developer tool host", "Developer tool credential"];
    private static readonly string[] PublishingFields = ["Organization ID", "Artifact ID", "BuildPatchTool path", "Launch executable (blank = only .exe)", "Launch arguments", "Build version prefix", "Label after upload (blank = none)", "Label sandbox ID (blank = default)"];
    private static readonly HashSet<string> Secrets = ["Client secret", "BPT client secret"];

    public string Name => "Epic Online Services";
    private readonly Dictionary<string, ImInputString> fields = new();
    private string root = "", error = "", toolMessage = "", credentialMessage = "";
    private bool enabled, overlay, publishingEnabled, loaded;
    private EpicLoginMode loginMode;
    private Func<string, string, IReadOnlyCollection<string>, string?>? pickFile;
    private Action<string>? writeConsole;
    private Task? download;

    public void Initialize(EditorPluginContext context)
    {
        root = context.ProjectRoot;
        pickFile = context.PickFile;
        writeConsole = context.WriteConsole;
        Reload();
        context.RegisterPlayerSettings?.Invoke(new(Draw, Save, Reload));
        // File > Build Player lists the Epic Games Store as an upload destination for the Windows build.
        context.RegisterPublishDestination?.Invoke(new("epic", "Epic Games Store", ["win-x64"], _ =>
        {
            // Upload with the saved settings, never unsaved form fields.
            var settings = EpicEditorSettings.Load(root);
            var credentials = EpicPublishingCredentials.Load();
            var executable = BuildPatchTool.Find(settings.Publishing?.BuildPatchToolPath);
            BuildPatchTool.Validate(settings, credentials, executable);
            return async (directories, token) =>
            {
                var version = await BuildPatchTool.UploadAsync(settings, credentials, executable!, directories["win-x64"],
                    Path.Combine(root, ".build", "EpicCloudDir", settings.Publishing!.ArtifactId), token, context.WriteConsole);
                var label = settings.Publishing.Label.Length > 0 ? $" and labelled {settings.Publishing.Label}" : ". Label it in the Developer Portal to release it";
                return $"Uploaded Epic build {version}{label}.";
            };
        })
        {
            Description = "Uploads the Windows build with BuildPatchTool to the artifact in Player Settings > Epic Online Services.",
            Unavailable = () => publishingEnabled ? null : "set up publishing in Player Settings > Epic Online Services"
        });
    }

    private ImInputString Field(string label, int capacity = 2048)
    {
        if (!fields.TryGetValue(label, out var buffer)) fields.Add(label, buffer = new ImInputString(capacity));
        return buffer;
    }

    private string Text(string label) => Field(label).ToString().Trim();

    private void Reload()
    {
        try
        {
            var settings = EpicEditorSettings.Load(root);
            enabled = settings.Enabled;
            overlay = settings.Overlay;
            loginMode = settings.LoginMode;
            publishingEnabled = settings.Publishing != null;
            var publishing = settings.Publishing ?? new EpicPublishingSettings();
            foreach (var (label, value) in new[] {
                ("Product ID", settings.ProductId), ("Sandbox ID", settings.SandboxId), ("Deployment ID", settings.DeploymentId),
                ("Test sandbox ID (blank = Sandbox ID)", settings.TestSandboxId), ("Test deployment ID", settings.TestDeploymentId),
                ("Client ID", settings.ClientId), ("Client secret", settings.ClientSecret), ("Encryption key", settings.EncryptionKey),
                ("Developer tool host", settings.DeveloperToolHost), ("Developer tool credential", settings.DeveloperToolCredential),
                ("Organization ID", publishing.OrganizationId), ("Artifact ID", publishing.ArtifactId), ("BuildPatchTool path", publishing.BuildPatchToolPath),
                ("Launch executable (blank = only .exe)", publishing.AppLaunch), ("Launch arguments", publishing.AppArgs),
                ("Build version prefix", publishing.BuildVersionPrefix.Length > 0 ? publishing.BuildVersionPrefix : new DirectoryInfo(root).Name),
                ("Label after upload (blank = none)", publishing.Label), ("Label sandbox ID (blank = default)", publishing.LabelSandboxId) })
                Field(label).SetValue(value.AsSpan());
            var credentials = EpicPublishingCredentials.Load();
            Field("BPT client ID").SetValue(credentials.ClientId.AsSpan());
            Field("BPT client secret").SetValue(credentials.ClientSecret.AsSpan());
            toolMessage = credentialMessage = "";
            loaded = true;
            error = "";
        }
        catch (Exception exception) { loaded = false; error = exception.Message; }
    }

    private void Save()
    {
        if (!loaded) throw new InvalidDataException("Reload Epic Online Services settings before saving: " + error);
        var key = Text("Encryption key");
        if (key.Length > 0 && !EpicSettings.IsValidEncryptionKey(key))
            throw new InvalidDataException("The Epic encryption key must be 64 hexadecimal characters. Use Generate.");
        EpicEditorSettings.Save(root, new EpicSettings
        {
            Enabled = enabled, Overlay = overlay, LoginMode = loginMode,
            ProductId = Text("Product ID"), SandboxId = Text("Sandbox ID"), DeploymentId = Text("Deployment ID"),
            TestSandboxId = Text("Test sandbox ID (blank = Sandbox ID)"), TestDeploymentId = Text("Test deployment ID"),
            ClientId = Text("Client ID"), ClientSecret = Text("Client secret"), EncryptionKey = key,
            DeveloperToolHost = Text("Developer tool host"), DeveloperToolCredential = Text("Developer tool credential"),
            Publishing = !publishingEnabled ? null : new EpicPublishingSettings
            {
                OrganizationId = Text("Organization ID"), ArtifactId = Text("Artifact ID"), BuildPatchToolPath = Text("BuildPatchTool path"),
                AppLaunch = Text("Launch executable (blank = only .exe)"), AppArgs = Text("Launch arguments"), BuildVersionPrefix = Text("Build version prefix"),
                Label = Text("Label after upload (blank = none)"), LabelSandboxId = Text("Label sandbox ID (blank = default)")
            }
        });
    }

    private bool Input(string label)
        => Secrets.Contains(label) ? ImGui.InputText(U8.Get(label), Field(label), ImGuiInputTextFlags.Password) : ImGui.InputText(U8.Get(label), Field(label));

    private bool Draw()
    {
        ImGui.SeparatorText("Epic Online Services"u8);
        ImGui.PushID("Epic Online Services settings"u8);
        try
        {
            if (!loaded)
            {
                ImGui.TextWrapped(U8.Get(error));
                if (ImGui.Button("Reload Epic settings"u8)) Reload();
                return false;
            }
            var changed = ImGui.Checkbox("Enable Epic Online Services runtime"u8, ref enabled);
            foreach (var label in RuntimeFields.Take(8)) changed |= Input(label);
            if (ImGui.Button("Generate encryption key"u8))
            {
                Field("Encryption key").SetValue(EpicEditorSettings.NewEncryptionKey().AsSpan());
                changed = true;
            }
            ImGui.TextWrapped("IDs come from the Developer Portal: Product Settings (product, sandbox, deployment) and Clients (a GameClient-policy client). The game client ships with the game; never put the Build Patch Tool secret here. The encryption key protects cloud saves: never change it after release."u8);
            if (ImGui.BeginCombo("Sign-in outside the launcher"u8, U8.Get(loginMode.ToString())))
            {
                foreach (var mode in Enum.GetValues<EpicLoginMode>())
                    if (ImGui.Selectable(U8.Get(mode.ToString()), mode == loginMode)) { loginMode = mode; changed = true; }
                ImGui.EndCombo();
            }
            if (loginMode == EpicLoginMode.DeveloperTool)
            {
                changed |= Input("Developer tool host");
                changed |= Input("Developer tool credential");
            }
            changed |= ImGui.Checkbox("Epic overlay"u8, ref overlay);
            ImGui.TextWrapped("Launches from the Epic Games Launcher sign in automatically. LauncherOnly skips Epic for Steam and editor launches, unless Project > Play Platform is Epic (then the account portal is used). Outside the launcher the test sandbox and deployment are used when both are set (normally Dev). Runtime support needs EOSSDK-Win64-Shipping.dll in the installed plugin folder."u8);

            changed |= ImGui.Checkbox("Configure Epic Games Store publishing"u8, ref publishingEnabled);
            if (publishingEnabled)
            {
                foreach (var label in PublishingFields)
                {
                    changed |= Input(label);
                    if (label == "BuildPatchTool path") changed |= DrawToolPicker();
                }
                DrawCredentials();
            }
            ImGui.TextWrapped("Use Save Player Settings or Revert below. Publishing fields are only required when uploading."u8);
            return changed;
        }
        finally { ImGui.PopID(); }
    }

    private bool DrawToolPicker()
    {
        var changed = false;
        if (download is { IsCompleted: true } finished)
        {
            if (finished.Exception is { } failure) toolMessage = "Download failed: " + failure.GetBaseException().Message;
            download = null;
        }
        ImGui.BeginDisabled(download != null);
        if (ImGui.Button(download != null ? "Downloading BuildPatchTool..."u8 : "Download BuildPatchTool"u8))
        {
            toolMessage = "Downloading from Epic...";
            var task = BuildPatchTool.InstallAsync(Http, CancellationToken.None, writeConsole);
            download = task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) toolMessage = "Installed " + t.Result + ". Leave the path blank to use the newest download.";
            }, TaskScheduler.Default);
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Find"u8))
        {
            var found = BuildPatchTool.Find(Text("BuildPatchTool path"));
            toolMessage = found == null ? "No Build Patch Tool found. Download it or choose BuildPatchTool.exe." : "Using " + found;
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(pickFile == null);
        if (ImGui.Button("Browse...##BuildPatchTool"u8))
        {
            try
            {
                var selected = pickFile?.Invoke(Text("BuildPatchTool path") is { Length: > 0 } current ? current : BuildPatchTool.InstallRoot, "BuildPatchTool executable", ["exe"]);
                if (selected != null)
                {
                    Field("BuildPatchTool path").SetValue(selected.AsSpan());
                    toolMessage = "Save Player Settings to keep this path.";
                    changed = true;
                }
            }
            catch (Exception exception) { toolMessage = exception.Message; }
        }
        ImGui.EndDisabled();
        if (toolMessage.Length > 0) ImGui.TextWrapped(U8.Get(toolMessage));
        return changed;
    }

    private void DrawCredentials()
    {
        ImGui.SeparatorText("Build Patch Tool credentials (this PC only)"u8);
        Input("BPT client ID");
        Input("BPT client secret");
        if (ImGui.Button("Save credentials for this Windows user"u8))
        {
            try
            {
                new EpicPublishingCredentials(Text("BPT client ID"), Text("BPT client secret")).Save();
                credentialMessage = "Saved to " + EpicPublishingCredentials.DefaultPath + ". It is outside the project and never shipped.";
            }
            catch (Exception exception) { credentialMessage = exception.Message; }
        }
        ImGui.TextWrapped("Developer Portal > Product Settings > BPT Credentials. These are separate from the game client above. BPT_CLIENT_ID and BPT_CLIENT_SECRET environment variables override them."u8);
        if (credentialMessage.Length > 0) ImGui.TextWrapped(U8.Get(credentialMessage));
    }
}
