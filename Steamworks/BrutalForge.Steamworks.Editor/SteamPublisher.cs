using System.Diagnostics;

namespace BrutalForge.Steamworks.Editor;

public static class SteamPublisher
{
    public static void Validate(SteamSettings settings, params string[] runtimeIdentifiers)
    {
        var publishing = settings.Publishing ?? throw new InvalidDataException("Configure optional publishing in Player Settings > Steamworks.");
        if (runtimeIdentifiers.Length == 0) runtimeIdentifiers = ["win-x64"];
        if (settings.AppId == 0) throw new InvalidDataException("Set the shared Steam App ID in Player Settings > Steamworks.");
        foreach (var runtime in runtimeIdentifiers)
            if (DepotId(publishing, runtime) == 0) throw new InvalidDataException($"Set the {runtime} depot ID in Player Settings > Steamworks.");
        if (runtimeIdentifiers.Select(runtime => DepotId(publishing, runtime)).Distinct().Count() != runtimeIdentifiers.Length)
            throw new InvalidDataException("Windows and Linux builds need different Steam depot IDs.");
        if (!File.Exists(publishing.SteamCmdPath)) throw new FileNotFoundException("Choose the SteamCMD executable in Player Settings > Steamworks.", publishing.SteamCmdPath);
        if (string.IsNullOrWhiteSpace(publishing.Account) || publishing.Account.Any(char.IsWhiteSpace) || publishing.Account.StartsWith('+')) throw new InvalidDataException("Set a valid Steam build account.");
        if (publishing.Branch.Equals("default", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Leave branch blank and release default builds through Steamworks, or choose a beta branch.");
        Quote(publishing.Branch);
        Quote(publishing.Description);
    }

    /// <summary>Requests interactive sign-in only when cached authentication fails, then retries the same built content once.</summary>
    public static Task<string> UploadWithSignInAsync(SteamSettings settings, string directory, CancellationToken token,
        Action<string>? writeConsole = null, Func<CancellationToken, Task>? signIn = null)
        => UploadWithSignInAsync(settings, new Dictionary<string, string> { ["win-x64"] = directory }, token, writeConsole, signIn);

    public static async Task<string> UploadWithSignInAsync(SteamSettings settings, IReadOnlyDictionary<string, string> directories, CancellationToken token,
        Action<string>? writeConsole = null, Func<CancellationToken, Task>? signIn = null)
    {
        try { return await UploadAsync(settings, directories, token, writeConsole); }
        catch (SteamLoginRequiredException)
        {
            token.ThrowIfCancellationRequested();
            writeConsole?.Invoke("[SteamCMD] Sign-in required. Enter your password and complete Steam Guard in the separate window. Type quit after login succeeds; this upload will resume automatically.");
            if (signIn != null) await signIn(token);
            else await SteamCmdLogin.SignInAsync(settings.Publishing!.SteamCmdPath, settings.Publishing.Account, token);
            token.ThrowIfCancellationRequested();
            writeConsole?.Invoke("[SteamCMD] Sign-in window closed. Retrying upload using the existing builds...");
            return await UploadAsync(settings, directories, token, writeConsole);
        }
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, Action<string>? writeConsole)
    {
        var output = new System.Text.StringBuilder();
        while (await reader.ReadLineAsync() is { } line)
        {
            output.AppendLine(line);
            writeConsole?.Invoke("[SteamCMD] " + line);
        }
        return output.ToString();
    }

    private static string Quote(string value)
    {
        if (value.Any(char.IsControl) || value.Contains('"')) throw new InvalidDataException("Steam build values cannot contain quotes or control characters.");
        return "\"" + value.Replace('\\', '/') + "\"";
    }
    private static uint DepotId(SteamPublishingSettings publishing, string runtimeIdentifier) => runtimeIdentifier switch
    {
        "win-x64" => publishing.WindowsDepotId,
        "linux-x64" => publishing.LinuxDepotId,
        _ => throw new InvalidDataException("Unsupported Steam build target: " + runtimeIdentifier)
    };
    public static string CreateManifest(SteamSettings settings, string contentDirectory, string outputDirectory)
        => CreateManifest(settings, new Dictionary<string, string> { ["win-x64"] = contentDirectory }, outputDirectory);

    public static string CreateManifest(SteamSettings settings, IReadOnlyDictionary<string, string> directories, string outputDirectory)
    {
        if (directories.Count == 0) throw new InvalidDataException("Select at least one build to upload.");
        var publishing = settings.Publishing ?? throw new InvalidDataException("Configure optional publishing in Player Settings > Steamworks.");
        var depots = new System.Text.StringBuilder();
        foreach (var (runtime, directory) in directories)
        {
            depots.AppendLine($$"""
                "{{DepotId(publishing, runtime)}}"
                {
                    "ContentRoot" {{Quote(Path.GetFullPath(directory))}}
                    "FileMapping" { "LocalPath" "*" "DepotPath" "." "recursive" "1" }
                    "FileExclusion" "*.pdb"
                    "FileExclusion" "DoNotIncludeWhenShipping\\*"
                    "FileExclusion" "steam_appid.txt"
                }
                """);
        }
        var live = publishing.Branch.Length == 0 ? "" : "\"SetLive\" " + Quote(publishing.Branch);
        return $$"""
            "AppBuild"
            {
                "AppID" "{{settings.AppId}}"
                "Desc" {{Quote(publishing.Description)}}
                "BuildOutput" {{Quote(Path.GetFullPath(outputDirectory))}}
                {{live}}
                "Depots"
                {
                    {{depots}}
                }
            }
            """;
    }
    public static Task<string> UploadAsync(SteamSettings settings, string directory, CancellationToken token, Action<string>? writeConsole = null)
        => UploadAsync(settings, new Dictionary<string, string> { ["win-x64"] = directory }, token, writeConsole);

    private const int TransientUploadAttempts = 3;

    /// <summary>Uploads through SteamCMD, retrying Steam server-side failures (HTTP 5xx, timeouts) that SteamPipe resumes cheaply.</summary>
    public static async Task<string> UploadAsync(SteamSettings settings, IReadOnlyDictionary<string, string> directories, CancellationToken token, Action<string>? writeConsole = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await UploadOnceAsync(settings, directories, token, writeConsole); }
            catch (SteamTransientUploadException exception) when (attempt < TransientUploadAttempts)
            {
                var delay = TimeSpan.FromSeconds(15 * attempt);
                writeConsole?.Invoke($"[SteamCMD] Steam servers failed the upload temporarily ({exception.Reason}). Retrying in {delay.TotalSeconds:0}s (attempt {attempt + 1} of {TransientUploadAttempts})...");
                await Task.Delay(delay, token);
            }
        }
    }

    /// <summary>Returns the reason when SteamCMD output shows a Steam server-side failure (HTTP 5xx or timeout), otherwise null.</summary>
    public static string? TransientUploadFailure(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)) continue;
            var http = line.IndexOf("HTTP error 5", StringComparison.OrdinalIgnoreCase);
            if (http >= 0) return line[http..].TrimEnd(')', ' ');
            if (line.Contains("No Connection", StringComparison.OrdinalIgnoreCase)) return "no connection to Steam";
            if (line.Contains("timeout", StringComparison.OrdinalIgnoreCase) || line.Contains("timed out", StringComparison.OrdinalIgnoreCase))
                return "timeout";
        }
        return null;
    }

    private static async Task<string> UploadOnceAsync(SteamSettings settings, IReadOnlyDictionary<string, string> directories, CancellationToken token, Action<string>? writeConsole)
    {
        Validate(settings, directories.Keys.ToArray());
        var publishing = settings.Publishing!;
        token.ThrowIfCancellationRequested();
        if (directories.Count == 0) throw new InvalidDataException("Select at least one build to upload.");
        foreach (var (runtime, directory) in directories)
            if (!Directory.Exists(directory) || !Directory.EnumerateFiles(directory).Any()) throw new InvalidDataException($"The {runtime} build output is empty.");
        var work = Path.Combine(Path.GetDirectoryName(directories.First().Value)!, ".steampipe", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var manifest = Path.Combine(work, "app-build.vdf");
        await File.WriteAllTextAsync(manifest, CreateManifest(settings, directories, work), token);
        var info = new ProcessStartInfo(Path.GetFullPath(publishing.SteamCmdPath))
        {
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(publishing.SteamCmdPath))!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        foreach (var arg in new[] { "+@ShutdownOnFailedCommand", "1", "+@NoPromptForPassword", "1", "+login", publishing.Account, "+run_app_build", manifest, "+quit" }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("SteamCMD could not start.");
        process.StandardInput.Close();
        var stdout = ReadOutputAsync(process.StandardOutput, writeConsole);
        var stderr = ReadOutputAsync(process.StandardError, writeConsole);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync();
            await Task.WhenAll(stdout, stderr);
            throw;
        }
        var output = await stdout + Environment.NewLine + await stderr;
        if (process.ExitCode != 0 || !output.Contains("Successfully finished AppID", StringComparison.OrdinalIgnoreCase))
        {
            var loginFailed = output.Split('\n').Any(line => line.Contains("Logging in", StringComparison.OrdinalIgnoreCase)
                && (line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("FAILED", StringComparison.OrdinalIgnoreCase)));
            var message = loginFailed
                ? "SteamCMD login failed before upload. Open Player Settings > Steamworks > Sign in to SteamCMD, complete password/Steam Guard authentication, quit SteamCMD after login succeeds, then retry. Cached credentials were not accepted; depot permissions have not been tested."
                : "Steam upload failed or was not confirmed. Check the SteamCMD output and depot permissions, then retry.";
            if (loginFailed) throw new SteamLoginRequiredException(message + "\n" + output);
            if (TransientUploadFailure(output) is { } reason)
                throw new SteamTransientUploadException(reason, $"Steam servers failed the upload ({reason}). This is a temporary Steam-side error, not a build problem; retry later.\n{output}");
            throw new InvalidOperationException(message + "\n" + output);
        }
        return output;
    }
}

/// <summary>SteamCMD rejected authentication before starting the upload.</summary>
public sealed class SteamLoginRequiredException(string message) : InvalidOperationException(message);

/// <summary>Steam's servers failed the upload (HTTP 5xx or timeout); retrying the same content usually succeeds.</summary>
public sealed class SteamTransientUploadException(string reason, string message) : InvalidOperationException(message)
{
    public string Reason { get; } = reason;
}
