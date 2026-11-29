namespace BrutalForge.Steamworks.Editor;

/// <summary>Checks bounded, common SteamCMD locations without scanning entire drives.</summary>
public static class SteamCmdLocator
{
    public static string? ResolveExecutable(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        try
        {
            var path = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
            if (Directory.Exists(path)) path = Path.Combine(path, "steamcmd.exe");
            return Path.GetFileName(path).Equals("steamcmd.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)
                ? Path.GetFullPath(path) : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public static string? Find(string projectRoot, string currentPath = "") =>
        Candidates(projectRoot, currentPath).Select(ResolveExecutable).FirstOrDefault(path => path != null);

    private static IEnumerable<string> Candidates(string projectRoot, string currentPath)
    {
        yield return currentPath;
        yield return Environment.GetEnvironmentVariable("STEAMCMD_PATH") ?? "";
        foreach (var relative in new[] { "steamcmd.exe", "steamcmd/steamcmd.exe", "tools/steamcmd/steamcmd.exe",
                     "tools/ContentBuilder/builder/steamcmd.exe", "ContentBuilder/builder/steamcmd.exe" })
            yield return Path.Combine(projectRoot, relative);
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return Path.Combine(directory.Trim().Trim('"'), "steamcmd.exe");
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var directory in new[] {
                     Environment.GetEnvironmentVariable("STEAMWORKS_SDK_ROOT") ?? "",
                     Path.Combine(user, "steamcmd"), Path.Combine(user, "Downloads", "steamcmd"),
                     Path.Combine(user, "Documents", "steamcmd"), Path.Combine(user, "steamworks_sdk"),
                     Path.Combine(user, "Downloads", "steamworks_sdk"), Path.Combine(user, "Documents", "steamworks_sdk"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SteamCMD"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "SteamCMD"),
                     Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:/", "steamcmd") })
        {
            if (directory.Length == 0) continue;
            yield return Path.Combine(directory, "steamcmd.exe");
            yield return Path.Combine(directory, "tools", "ContentBuilder", "builder", "steamcmd.exe");
            yield return Path.Combine(directory, "sdk", "tools", "ContentBuilder", "builder", "steamcmd.exe");
        }
    }
}
