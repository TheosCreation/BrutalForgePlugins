using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Text;

namespace BrutalForge.Steamworks.Editor;

public sealed class SteamworksEditorPlugin : IEditorPlugin
{
    public string Name => "Steamworks";
    private readonly Dictionary<string, ImInputString> fields = new();
    private string root = "", error = "";
    private bool enabled, restart, publishingEnabled, loaded;
    private Func<string, string, IReadOnlyCollection<string>, string?>? pickFile;
    private string steamCmdMessage = "";

    public void Initialize(EditorPluginContext context)
    {
        root = context.ProjectRoot;
        pickFile = context.PickFile;
        Reload();
        context.RegisterPlayerSettings?.Invoke(new(Draw, Save, Reload));
        // File > Build Player lists Steam as an upload destination; it takes the Windows and Linux builds that are ticked.
        context.RegisterPublishDestination?.Invoke(new("steam", "Steam", ["win-x64", "linux-x64"], targets =>
        {
            // Publishing uses the saved shared App ID, never a separate copy or unsaved form fields.
            var snapshot = SteamEditorSettings.Load(root);
            SteamPublisher.Validate(snapshot, targets.ToArray());
            return async (directories, token) =>
            {
                var output = await SteamPublisher.UploadWithSignInAsync(snapshot, directories, token, context.WriteConsole);
                return context.WriteConsole == null ? output : "Steam upload succeeded. See Console for SteamCMD output.";
            };
        })
        {
            Description = "Uploads the ticked Windows and Linux builds with SteamCMD to the depots in Player Settings > Steamworks.",
            Unavailable = () => publishingEnabled ? null : "set up publishing in Player Settings > Steamworks"
        });
    }
    private void Reload()
    {
        try
        {
            var settings = SteamEditorSettings.Load(root);
            enabled = settings.Enabled;
            restart = settings.RestartThroughSteam;
            publishingEnabled = settings.Publishing != null;
            var publishing = settings.Publishing ?? new SteamPublishingSettings();
            foreach (var (label, value) in new[] {
                ("App ID", settings.AppId.ToString()), ("Lobby namespace", settings.LobbyNamespace),
                ("Windows depot ID", publishing.WindowsDepotId.ToString()), ("Linux depot ID", publishing.LinuxDepotId.ToString()),
                ("SteamCMD path", publishing.SteamCmdPath), ("Steam account", publishing.Account),
                ("Beta branch (blank = upload only)", publishing.Branch), ("Build description", publishing.Description) })
            {
                if (!fields.TryGetValue(label, out var buffer)) fields.Add(label, buffer = new ImInputString(2048));
                buffer.SetValue(value.AsSpan());
            }
            steamCmdMessage = "";
            loaded = true;
            error = "";
        }
        catch (Exception exception) { loaded = false; error = exception.Message; }
    }
    private uint Parse(string label) => uint.TryParse(fields[label].ToString(), out var value) ? value : throw new InvalidDataException(label + " must be an unsigned integer (0 if unused).");
    private string Text(string label) => fields[label].ToString().Trim();
    private void Save()
    {
        if (!loaded) throw new InvalidDataException("Reload Steamworks settings before saving: " + error);
        SteamEditorSettings.Save(root, new SteamSettings {
            AppId = Parse("App ID"), Enabled = enabled, RestartThroughSteam = restart, LobbyNamespace = Text("Lobby namespace"),
            Publishing = !publishingEnabled ? null : new SteamPublishingSettings {
                WindowsDepotId = Parse("Windows depot ID"), LinuxDepotId = Parse("Linux depot ID"),
                SteamCmdPath = Text("SteamCMD path"), Account = Text("Steam account"),
                Branch = Text("Beta branch (blank = upload only)"), Description = fields["Build description"].ToString()
            }
        });
    }
    private bool DrawSteamCmdPicker()
    {
        var changed = false;
        if (ImGui.Button("Auto-find SteamCMD"u8))
        {
            var found = SteamCmdLocator.Find(root, Text("SteamCMD path"));
            if (found == null) steamCmdMessage = "SteamCMD was not found in PATH or common install/SDK folders. Use Browse to select steamcmd.exe.";
            else
            {
                fields["SteamCMD path"].SetValue(found.AsSpan());
                steamCmdMessage = "SteamCMD found. Save Player Settings to keep this path.";
                changed = true;
            }
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(pickFile == null);
        if (ImGui.Button("Browse...##SteamCMD"u8))
        {
            try
            {
                var selected = pickFile?.Invoke(Text("SteamCMD path") is { Length: > 0 } current ? current : root, "SteamCMD executable", ["exe"]);
                if (selected != null)
                {
                    var resolved = SteamCmdLocator.ResolveExecutable(selected);
                    if (resolved == null) steamCmdMessage = "Select an existing steamcmd.exe executable.";
                    else
                    {
                        fields["SteamCMD path"].SetValue(resolved.AsSpan());
                        steamCmdMessage = "Save Player Settings to keep this path.";
                        changed = true;
                    }
                }
            }
            catch (Exception exception) { steamCmdMessage = exception.Message; }
        }
        ImGui.EndDisabled();
        if (steamCmdMessage.Length > 0) ImGui.TextWrapped(U8.Get(steamCmdMessage));
        return changed;
    }

    private void DrawSteamCmdSignIn()
    {
        if (ImGui.Button("Sign in to SteamCMD..."u8))
        {
            try
            {
                using var process = System.Diagnostics.Process.Start(SteamCmdLogin.CreateStartInfo(Text("SteamCMD path"), Text("Steam account")))
                    ?? throw new InvalidOperationException("SteamCMD could not start.");
                steamCmdMessage = "Enter your password in the separate sign-in window, then complete Steam Guard in SteamCMD. Type quit after login succeeds, close the sign-in window, then retry the upload.";
            }
            catch (Exception exception) { steamCmdMessage = exception.Message; }
        }
        ImGui.TextWrapped("Sign in requests a fresh password in a separate window instead of reusing cached credentials. SteamCMD handles Steam Guard."u8);
    }

    private bool Draw()
    {
        ImGui.SeparatorText("Steamworks"u8);
        ImGui.PushID("Steamworks settings"u8);
        try
        {
            if (!loaded)
            {
                ImGui.TextWrapped(U8.Get(error));
                if (ImGui.Button("Reload Steamworks settings"u8)) Reload();
                return false;
            }
            var changed = ImGui.Checkbox("Enable Steamworks runtime"u8, ref enabled);
            changed |= ImGui.InputText("App ID"u8, fields["App ID"]);
            changed |= ImGui.Checkbox("Restart through Steam"u8, ref restart);
            changed |= ImGui.InputText("Lobby namespace"u8, fields["Lobby namespace"]);
            ImGui.TextWrapped("App ID is shared by runtime Steamworks and editor publishing. Runtime support requires steam_api64.dll."u8);
            changed |= ImGui.Checkbox("Configure optional Steam publishing"u8, ref publishingEnabled);
            if (publishingEnabled)
            {
                foreach (var label in new[] { "Windows depot ID", "Linux depot ID", "SteamCMD path", "Steam account", "Beta branch (blank = upload only)", "Build description" })
                {
                    changed |= ImGui.InputText(U8.Get(label), fields[label]);
                    if (label == "SteamCMD path") changed |= DrawSteamCmdPicker();
                    if (label == "Steam account") DrawSteamCmdSignIn();
                }
                ImGui.TextWrapped("Authenticate once in SteamCMD. Passwords are not stored here. A blank branch uploads without making the build live. Windows and Linux builds use separate depots."u8);
            }
            ImGui.TextWrapped("Use Save Player Settings or Revert below. Publishing fields are only required when uploading."u8);
            return changed;
        }
        finally { ImGui.PopID(); }
    }
}
