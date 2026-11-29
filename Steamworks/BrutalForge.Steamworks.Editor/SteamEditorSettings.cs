using System.Text.Json;
using System.Text.Json.Nodes;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.Steamworks.Editor;

/// <summary>Shares runtime and publishing settings and upgrades the former standalone plugin settings.</summary>
public static class SteamEditorSettings
{
    public static string PathFor(string root) => Path.Combine(root, "ProjectSettings", "steamworks.json");
    public static SteamSettings Load(string root)
    {
        var path = PathFor(root);
        var settings = File.Exists(path) ? PluginJson.Read<SteamSettings>(path) : new SteamSettings();
        var legacyPath = Path.Combine(root, "ProjectSettings", "steam-publishing.json");
        if (!File.Exists(legacyPath)) return settings;
        var legacy = JsonNode.Parse(File.ReadAllText(legacyPath)) ?? throw new InvalidDataException("Empty legacy Steam publishing settings.");
        if (settings.Publishing == null)
        {
            settings = settings with {
                AppId = settings.AppId != 0 ? settings.AppId : legacy["appId"]?.GetValue<uint>() ?? 0,
                Publishing = legacy.Deserialize<SteamPublishingSettings>(PluginJson.Options)
            };
            Save(root, settings);
        }
        // Keep a backup, but never reimport it after publishing is disabled.
        File.Move(legacyPath, legacyPath + ".migrated", overwrite: true);
        return settings;
    }
    public static void Save(string root, SteamSettings settings)
    {
        var path = PathFor(root);
        var document = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : new JsonObject();
        if (document == null) throw new InvalidDataException("Steamworks settings must be a JSON object.");
        var values = JsonSerializer.SerializeToNode(settings, PluginJson.Options)!.AsObject();
        foreach (var pair in values) document[pair.Key] = pair.Value?.DeepClone();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".pending";
        File.WriteAllText(pending, document.ToJsonString(PluginJson.Options));
        File.Move(pending, path, overwrite: true);
    }
}
