using System.Text;
using BrutalForge.Runtime.Plugins;

namespace BrutalForge.GooglePlayGames;

/// <summary>One achievement or leaderboard: the Play Games ID from the Play Console, and the name it has there.</summary>
public sealed record GooglePlayGamesEntry
{
    /// <summary>Play Games ID from the Play Console (Achievements or Leaderboards page), such as <c>CgkIj...EAIQAQ</c>.</summary>
    public string Id { get; init; } = "";
    /// <summary>Name in the Play Console. Importing the Play Console's resources matches entries by this name or by key.</summary>
    public string Title { get; init; } = "";
}

/// <summary>Google Play Games Services settings, stored in <c>ProjectSettings/googleplaygames.json</c>.</summary>
/// <remarks>
/// Games use their own names for achievements and leaderboards (the keys of <see cref="Achievements"/> and
/// <see cref="Leaderboards"/>); the Play Console assigns its own IDs, mapped here. Android builds put
/// <see cref="ApplicationId"/> into the app manifest, where the Play Games SDK reads it.
/// </remarks>
public sealed record GooglePlayGamesSettings
{
    /// <summary>File name under <c>ProjectSettings</c>.</summary>
    public const string FileName = "googleplaygames.json";

    /// <summary>False keeps the plugin installed but never signs in.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Application ID (Play Console &gt; Play Games Services &gt; Configuration), a number such as 714134161039.</summary>
    public string ApplicationId { get; init; } = "";
    /// <summary>Achievements by the game's name.</summary>
    public Dictionary<string, GooglePlayGamesEntry> Achievements { get; init; } = new(StringComparer.Ordinal);
    /// <summary>Leaderboards by the game's name.</summary>
    public Dictionary<string, GooglePlayGamesEntry> Leaderboards { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Reads the settings of the project at <paramref name="projectRoot"/>, or defaults when there are none.</summary>
    public static GooglePlayGamesSettings Load(string projectRoot)
    {
        var path = PathIn(projectRoot);
        return File.Exists(path) ? PluginJson.Read<GooglePlayGamesSettings>(path) : new();
    }

    /// <summary>Path of the settings file in a project.</summary>
    public static string PathIn(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", FileName);

    /// <summary>
    /// Fills in Play Games IDs from the Play Console's Android resources (Achievements or Leaderboards &gt; Get resources), whose
    /// strings are named <c>achievement_&lt;name&gt;</c> and <c>leaderboard_&lt;name&gt;</c>. An entry matches when the resource
    /// name equals its key or its <see cref="GooglePlayGamesEntry.Title"/>, ignoring case, spaces and punctuation.
    /// Returns the updated settings and the resource names that matched no entry.
    /// </summary>
    public (GooglePlayGamesSettings Settings, int Matched, IReadOnlyList<string> Unmatched) ImportResources(string xml)
    {
        var document = System.Xml.Linq.XDocument.Parse(xml);
        var achievements = new Dictionary<string, GooglePlayGamesEntry>(Achievements, StringComparer.Ordinal);
        var leaderboards = new Dictionary<string, GooglePlayGamesEntry>(Leaderboards, StringComparer.Ordinal);
        var applicationId = ApplicationId;
        var matched = 0;
        var unmatched = new List<string>();
        foreach (var element in document.Descendants("string"))
        {
            var name = (string?)element.Attribute("name") ?? "";
            var value = element.Value.Trim();
            if (name == "app_id") { applicationId = value; continue; }
            var table = name.StartsWith("achievement_", StringComparison.Ordinal) ? achievements
                : name.StartsWith("leaderboard_", StringComparison.Ordinal) ? leaderboards : null;
            if (table == null || value.Length == 0) continue;
            var wanted = Normalize(name[(name.IndexOf('_') + 1)..]);
            var key = table.FirstOrDefault(pair => Normalize(pair.Key) == wanted || (pair.Value.Title.Length > 0 && Normalize(pair.Value.Title) == wanted)).Key;
            if (key == null) { unmatched.Add(name); continue; }
            table[key] = table[key] with { Id = value };
            matched++;
        }
        return (this with { ApplicationId = applicationId, Achievements = achievements, Leaderboards = leaderboards }, matched, unmatched);
    }

    /// <summary>Lower-case letters and digits only, so "You're Here" and "youre_here" compare equal.</summary>
    public static string Normalize(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
            if (char.IsAsciiLetterOrDigit(c)) result.Append(char.ToLowerInvariant(c));
        return result.ToString();
    }
}
