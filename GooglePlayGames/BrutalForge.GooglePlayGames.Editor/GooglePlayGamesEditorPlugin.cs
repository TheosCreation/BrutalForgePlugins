using System.Text.Json;
using System.Text.Json.Nodes;
using Brutal.ImGuiApi;
using BrutalForge.Editor.Contracts;
using BrutalForge.Runtime.Plugins;
using BrutalForge.Runtime.Text;

namespace BrutalForge.GooglePlayGames.Editor;

/// <summary>Player Settings section for Google Play Games: the application ID and the Play Games ID of each achievement and
/// leaderboard, typed in or imported from the Play Console's resources.</summary>
public sealed class GooglePlayGamesEditorPlugin : IEditorPlugin
{
    public string Name => "Google Play Games";
    private readonly Dictionary<string, ImInputString> fields = new();
    private GooglePlayGamesSettings settings = new();
    private string root = "", error = "", message = "";
    private bool enabled, loaded;
    private Func<string, string, IReadOnlyCollection<string>, string?>? pickFile;

    public void Initialize(EditorPluginContext context)
    {
        root = context.ProjectRoot;
        pickFile = context.PickFile;
        Reload();
        context.RegisterPlayerSettings?.Invoke(new(Draw, Save, Reload));
    }

    private ImInputString Field(string key, int capacity = 256)
    {
        if (!fields.TryGetValue(key, out var buffer)) fields.Add(key, buffer = new ImInputString(capacity));
        return buffer;
    }

    private void Reload()
    {
        try
        {
            settings = GooglePlayGamesSettings.Load(root);
            Show(settings);
            message = "";
            loaded = true;
            error = "";
        }
        catch (Exception exception) { loaded = false; error = exception.Message; }
    }

    // Copies settings into the form.
    private void Show(GooglePlayGamesSettings value)
    {
        enabled = value.Enabled;
        Field("app").SetValue(value.ApplicationId.AsSpan());
        foreach (var (key, entry) in value.Achievements) Field("a:" + key).SetValue(entry.Id.AsSpan());
        foreach (var (key, entry) in value.Leaderboards) Field("l:" + key).SetValue(entry.Id.AsSpan());
    }

    // Reads the form back into settings.
    private GooglePlayGamesSettings Collect() => settings with
    {
        Enabled = enabled,
        ApplicationId = Field("app").ToString().Trim(),
        Achievements = settings.Achievements.ToDictionary(pair => pair.Key, pair => pair.Value with { Id = Field("a:" + pair.Key).ToString().Trim() }, StringComparer.Ordinal),
        Leaderboards = settings.Leaderboards.ToDictionary(pair => pair.Key, pair => pair.Value with { Id = Field("l:" + pair.Key).ToString().Trim() }, StringComparer.Ordinal)
    };

    private void Save()
    {
        if (!loaded) throw new InvalidDataException("Reload Google Play Games settings before saving: " + error);
        var value = Collect();
        if (value.ApplicationId.Length > 0 && !value.ApplicationId.All(char.IsAsciiDigit))
            throw new InvalidDataException("The Play Games application ID is a number, such as 714134161039 (Play Console > Play Games Services > Configuration).");
        var path = GooglePlayGamesSettings.PathIn(root);
        // Keep fields written by newer plugin versions.
        var document = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        foreach (var pair in JsonSerializer.SerializeToNode(value, PluginJson.Options)!.AsObject()) document[pair.Key] = pair.Value?.DeepClone();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".pending", document.ToJsonString(PluginJson.Options));
        File.Move(path + ".pending", path, overwrite: true);
        settings = value;
    }

    private bool Draw()
    {
        ImGui.SeparatorText("Google Play Games"u8);
        ImGui.PushID("Google Play Games settings"u8);
        try
        {
            if (!loaded)
            {
                ImGui.TextWrapped(U8.Get(error));
                if (ImGui.Button("Reload Google Play Games settings"u8)) Reload();
                return false;
            }
            var changed = ImGui.Checkbox("Enable Google Play Games on Android"u8, ref enabled);
            changed |= ImGui.InputText("Application ID"u8, Field("app"));
            ImGui.TextWrapped("Play Console > Play Games Services > Setup and management > Configuration. Sign-in only works for builds signed with a key whose SHA-1 is on one of its Android credentials: Google's app signing key for Play installs, your upload key for builds you install yourself."u8);
            if (ImGui.Button("Import Play Console resources..."u8)) changed |= Import();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Achievements or Leaderboards > Get resources > Android (XML). Save it as a .xml file and pick it here; IDs are matched by name."u8);
            if (message.Length > 0) ImGui.TextWrapped(U8.Get(message));
            changed |= Table("Achievements", "a:", settings.Achievements);
            changed |= Table("Leaderboards", "l:", settings.Leaderboards);
            return changed;
        }
        finally { ImGui.PopID(); }
    }

    private bool Table(string title, string prefix, Dictionary<string, GooglePlayGamesEntry> entries)
    {
        var missing = entries.Keys.Count(key => Field(prefix + key).ToString().Trim().Length == 0);
        if (!ImGui.TreeNode(U8.Get($"{title} ({entries.Count - missing}/{entries.Count} with IDs)###{title}"))) return false;
        var changed = false;
        foreach (var key in entries.Keys.Order(StringComparer.Ordinal))
            changed |= ImGui.InputText(U8.Get(entries[key].Title.Length > 0 ? $"{entries[key].Title}##{key}" : key), Field(prefix + key));
        if (entries.Count == 0) ImGui.TextDisabled("None. Add names to ProjectSettings/googleplaygames.json."u8);
        ImGui.TreePop();
        return changed;
    }

    private bool Import()
    {
        try
        {
            var path = pickFile?.Invoke(root, "Play Console resources", ["xml"]);
            if (path == null) return false;
            var (imported, matched, unmatched) = Collect().ImportResources(File.ReadAllText(path));
            settings = imported;
            Show(imported);
            message = $"Imported {matched} IDs." + (unmatched.Count > 0 ? $" No entry matched: {string.Join(", ", unmatched)}." : "") + " Save Player Settings to keep them.";
            return true;
        }
        catch (Exception exception) { message = "Import failed: " + exception.Message; return false; }
    }
}
