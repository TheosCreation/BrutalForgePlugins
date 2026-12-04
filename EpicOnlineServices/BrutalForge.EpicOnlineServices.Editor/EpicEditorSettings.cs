using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.EpicOnlineServices.Editor;

/// <summary>Reads and writes <c>ProjectSettings/epic.json</c>, keeping fields written by newer plugin versions.</summary>
public static class EpicEditorSettings
{
    /// <summary>Path of the project's Epic settings.</summary>
    public static string PathFor(string root) => Path.Combine(root, "ProjectSettings", "epic.json");

    /// <summary>Loads the settings, or defaults when the file does not exist.</summary>
    public static EpicSettings Load(string root)
    {
        var path = PathFor(root);
        return File.Exists(path) ? PluginJson.Read<EpicSettings>(path) : new EpicSettings();
    }

    /// <summary>Saves the settings atomically, preserving unknown JSON fields.</summary>
    public static void Save(string root, EpicSettings settings)
    {
        var path = PathFor(root);
        var document = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : new JsonObject();
        if (document == null) throw new InvalidDataException("Epic settings must be a JSON object.");
        var values = JsonSerializer.SerializeToNode(settings, PluginJson.Options)!.AsObject();
        foreach (var pair in values) document[pair.Key] = pair.Value?.DeepClone();
        if (settings.Publishing == null) document.Remove("publishing");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".pending";
        File.WriteAllText(pending, document.ToJsonString(PluginJson.Options));
        File.Move(pending, path, overwrite: true);
    }

    /// <summary>Creates a random 64-character hexadecimal Player Data Storage encryption key.</summary>
    public static string NewEncryptionKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}

/// <summary>
/// Build Patch Tool client credentials for the current Windows user. They are stored outside the project, in
/// <c>%APPDATA%/BrutalForge/Epic/bpt-credentials.json</c>, so they never enter version control or a shipped build.
/// <c>BPT_CLIENT_ID</c> and <c>BPT_CLIENT_SECRET</c> environment variables override the file (for build machines).
/// </summary>
public sealed record EpicPublishingCredentials(string ClientId, string ClientSecret)
{
    /// <summary>Environment variable that overrides the stored client ID.</summary>
    public const string ClientIdVariable = "BPT_CLIENT_ID";
    /// <summary>Environment variable that overrides the stored client secret.</summary>
    public const string ClientSecretVariable = "BPT_CLIENT_SECRET";

    /// <summary>Default per-user credentials file.</summary>
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
        "BrutalForge", "Epic", "bpt-credentials.json");

    /// <summary>True when both values are present.</summary>
    public bool Complete => ClientId.Length > 0 && ClientSecret.Length > 0;

    /// <summary>Loads credentials from the environment, then <paramref name="path"/>; missing values are empty.</summary>
    public static EpicPublishingCredentials Load(string? path = null)
    {
        path ??= DefaultPath;
        var stored = File.Exists(path) ? PluginJson.Read<EpicPublishingCredentials>(path) : new("", "");
        var id = Environment.GetEnvironmentVariable(ClientIdVariable);
        var secret = Environment.GetEnvironmentVariable(ClientSecretVariable);
        return new(string.IsNullOrWhiteSpace(id) ? stored.ClientId ?? "" : id.Trim(), string.IsNullOrWhiteSpace(secret) ? stored.ClientSecret ?? "" : secret.Trim());
    }

    /// <summary>Saves the credentials for the current user. Empty values delete the file.</summary>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        if (ClientId.Length == 0 && ClientSecret.Length == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pending = path + ".pending";
        File.WriteAllText(pending, JsonSerializer.Serialize(this, PluginJson.Options));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(pending, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(pending, path, overwrite: true);
    }

    /// <summary>Hides the secret from <see cref="object.ToString"/> output.</summary>
    public override string ToString() => $"EpicPublishingCredentials {{ ClientId = {ClientId}, ClientSecret = {(ClientSecret.Length > 0 ? "***" : "")} }}";
}
