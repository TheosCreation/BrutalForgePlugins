using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace BrutalForge.EpicOnlineServices.Editor;

/// <summary>Finds, downloads and runs Epic's Build Patch Tool, which uploads builds to the Epic Games Store.</summary>
public static partial class BuildPatchTool
{
    /// <summary>Epic's public download of the latest Build Patch Tool.</summary>
    public const string DownloadUrl = "https://launcher-public-service-prod06.ol.epicgames.com/launcher/api/installer/download/BuildPatchTool.zip";
    private const string SecretVariable = "BRUTALFORGE_BPT_CLIENT_SECRET";

    /// <summary>Folder the editor installs Build Patch Tool versions into (one subfolder per version).</summary>
    public static string InstallRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "BrutalForge", "Tools", "BuildPatchTool");

    /// <summary>Executable path inside an extracted Build Patch Tool archive.</summary>
    public static string ExecutableIn(string directory) => OperatingSystem.IsWindows()
        ? Path.Combine(directory, "Engine", "Binaries", "Win64", "BuildPatchTool.exe")
        : Path.Combine(directory, "Engine", "Binaries", OperatingSystem.IsMacOS() ? "Mac" : "Linux", "BuildPatchTool");

    /// <summary>Returns <paramref name="configured"/> when it exists, else the newest installed copy, else null.</summary>
    public static string? Find(string? configured, string? installRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return Path.GetFullPath(configured);
        installRoot ??= InstallRoot;
        if (!Directory.Exists(installRoot)) return null;
        return Directory.EnumerateDirectories(installRoot)
            .Select(directory => (Directory: directory, Version: VersionOf(Path.GetFileName(directory))))
            .Where(item => File.Exists(ExecutableIn(item.Directory)))
            .OrderByDescending(item => item.Version)
            .Select(item => ExecutableIn(item.Directory))
            .FirstOrDefault();
    }

    private static Version VersionOf(string name) => VersionPattern().Match(name) is { Success: true } match && Version.TryParse(match.Value, out var version) ? version : new(0, 0);

    [GeneratedRegex(@"\d+(\.\d+){1,3}")]
    private static partial Regex VersionPattern();

    /// <summary>
    /// Downloads Epic's Build Patch Tool archive and extracts it under <paramref name="installRoot"/>, then returns the executable.
    /// An already installed version is reused.
    /// </summary>
    public static async Task<string> InstallAsync(HttpClient http, CancellationToken token, Action<string>? log = null, string? installRoot = null, string url = DownloadUrl)
    {
        installRoot ??= InstallRoot;
        Directory.CreateDirectory(installRoot);
        log?.Invoke("[BuildPatchTool] Downloading " + url);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        // The redirect target names the version, e.g. BuildPatchTool_1.8.8.zip.
        var finalName = Path.GetFileNameWithoutExtension(response.RequestMessage?.RequestUri?.AbsolutePath ?? "");
        var folderName = finalName.StartsWith("BuildPatchTool", StringComparison.OrdinalIgnoreCase) && VersionOf(finalName) > new Version(0, 0)
            ? finalName : "BuildPatchTool_" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var target = Path.Combine(installRoot, folderName);
        if (File.Exists(ExecutableIn(target)))
        {
            log?.Invoke("[BuildPatchTool] Already installed: " + target);
            return ExecutableIn(target);
        }
        var archive = Path.Combine(installRoot, folderName + ".zip.pending");
        await using (var file = File.Create(archive))
            await response.Content.CopyToAsync(file, token);
        try { return Extract(archive, target, log); }
        finally { File.Delete(archive); }
    }

    /// <summary>Extracts a Build Patch Tool archive into <paramref name="target"/> and returns the executable.</summary>
    public static string Extract(string archive, string target, Action<string>? log = null)
    {
        var staging = target + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var zip = ZipFile.OpenRead(archive))
            {
                var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                foreach (var entry in zip.Entries)
                {
                    var destination = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                    if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The Build Patch Tool archive contains an unsafe path: " + entry.FullName);
                    if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(destination); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: false);
                }
            }
            if (!File.Exists(ExecutableIn(staging)))
                throw new InvalidDataException("The downloaded archive does not contain " + Path.GetRelativePath(staging, ExecutableIn(staging)) + ".");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(ExecutableIn(staging), File.GetUnixFileMode(ExecutableIn(staging)) | UnixFileMode.UserExecute);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            Directory.Move(staging, target);
            staging = "";
            log?.Invoke("[BuildPatchTool] Installed " + target);
            return ExecutableIn(target);
        }
        finally
        {
            if (staging.Length > 0 && Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    /// <summary>Throws with a Player Settings hint when uploading cannot start.</summary>
    public static void Validate(EpicSettings settings, EpicPublishingCredentials credentials, string? executable)
    {
        var publishing = settings.Publishing ?? throw new InvalidDataException("Configure Epic Games Store publishing in Player Settings > Epic Online Services.");
        if (publishing.OrganizationId.Length == 0) throw new InvalidDataException("Set the Epic organization ID in Player Settings > Epic Online Services.");
        if (settings.ProductId.Length == 0) throw new InvalidDataException("Set the Epic product ID in Player Settings > Epic Online Services.");
        if (publishing.ArtifactId.Length == 0) throw new InvalidDataException("Set the Epic artifact ID in Player Settings > Epic Online Services.");
        if (!credentials.Complete) throw new InvalidDataException("Save the Build Patch Tool client ID and secret in Player Settings > Epic Online Services (stored for this Windows user only).");
        if (executable == null) throw new FileNotFoundException("Download the Build Patch Tool in Player Settings > Epic Online Services, or choose BuildPatchTool.exe.");
        foreach (var value in new[] { settings.ProductId, publishing.OrganizationId, publishing.ArtifactId, publishing.LabelSandboxId, publishing.Label, publishing.AppLaunch, publishing.AppArgs, credentials.ClientId })
            Quote(value);
    }

    /// <summary>Picks the executable the launcher starts, relative to <paramref name="buildRoot"/>.</summary>
    public static string AppLaunch(string buildRoot, string configured)
    {
        if (configured.Length > 0)
        {
            if (!File.Exists(Path.Combine(buildRoot, configured))) throw new FileNotFoundException($"The build does not contain the configured launch executable {configured}.");
            return configured.Replace('\\', '/');
        }
        var executables = Directory.GetFiles(buildRoot, "*.exe", SearchOption.TopDirectoryOnly);
        return executables.Length == 1
            ? Path.GetFileName(executables[0])
            : throw new InvalidDataException("The build has " + executables.Length + " executables at its root. Set the launch executable in Player Settings > Epic Online Services.");
    }

    /// <summary>Creates a unique build version such as <c>MyGame-20261203-154500-win64</c>.</summary>
    public static string BuildVersion(string prefix, DateTime utc)
    {
        var clean = Regex.Replace(prefix.Trim(), "[^A-Za-z0-9._+-]", "-").Trim('-');
        return (clean.Length > 0 ? clean + "-" : "") + utc.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-win64";
    }

    /// <summary>Arguments for <c>-mode=UploadBinary</c>. The secret travels in an environment variable, never on the command line.</summary>
    public static string UploadArguments(EpicSettings settings, EpicPublishingCredentials credentials, string buildRoot, string buildVersion, string appLaunch, string cloudDirectory, string? ignoreList)
    {
        var publishing = settings.Publishing!;
        var arguments = new StringBuilder("-mode=UploadBinary");
        Append(arguments, "OrganizationId", publishing.OrganizationId);
        Append(arguments, "ProductId", settings.ProductId);
        Append(arguments, "ArtifactId", publishing.ArtifactId);
        Append(arguments, "ClientId", credentials.ClientId);
        Append(arguments, "ClientSecretEnvVar", SecretVariable);
        Append(arguments, "BuildRoot", Path.GetFullPath(buildRoot));
        Append(arguments, "CloudDir", Path.GetFullPath(cloudDirectory));
        Append(arguments, "BuildVersion", buildVersion);
        Append(arguments, "AppLaunch", appLaunch);
        Append(arguments, "AppArgs", publishing.AppArgs);
        if (ignoreList != null) Append(arguments, "FileIgnoreList", Path.GetFullPath(ignoreList));
        return arguments.ToString();
    }

    /// <summary>Arguments for <c>-mode=LabelBinary</c>.</summary>
    public static string LabelArguments(EpicSettings settings, EpicPublishingCredentials credentials, string buildVersion)
    {
        var publishing = settings.Publishing!;
        var arguments = new StringBuilder("-mode=LabelBinary");
        Append(arguments, "OrganizationId", publishing.OrganizationId);
        Append(arguments, "ProductId", settings.ProductId);
        Append(arguments, "ArtifactId", publishing.ArtifactId);
        Append(arguments, "ClientId", credentials.ClientId);
        Append(arguments, "ClientSecretEnvVar", SecretVariable);
        Append(arguments, "BuildVersion", buildVersion);
        Append(arguments, "Label", publishing.Label);
        Append(arguments, "Platform", "Windows");
        if (publishing.LabelSandboxId.Length > 0) Append(arguments, "SandboxId", publishing.LabelSandboxId);
        return arguments.ToString();
    }

    private static void Append(StringBuilder arguments, string name, string value) => arguments.Append(" -").Append(name).Append('=').Append(Quote(value));

    // Build Patch Tool reads -Name="value" itself; a value cannot contain quotes, and a trailing backslash would escape the closing quote.
    private static string Quote(string value)
    {
        if (value.Contains('"') || value.Any(char.IsControl)) throw new InvalidDataException("Epic publishing values cannot contain quotes or control characters.");
        return "\"" + value.TrimEnd('\\', '/') + "\"";
    }

    /// <summary>Writes the BuildRoot-relative files the upload leaves out (debug symbols), or returns null when there are none.</summary>
    public static string? WriteIgnoreList(string buildRoot, string workDirectory)
    {
        var ignored = Directory.EnumerateFiles(buildRoot, "*.pdb", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(buildRoot, path).Replace('\\', '/')).ToArray();
        if (ignored.Length == 0) return null;
        Directory.CreateDirectory(workDirectory);
        var path = Path.Combine(workDirectory, "ignore-list.txt");
        File.WriteAllText(path, string.Join("\r\n", ignored) + "\r\n");
        return path;
    }

    /// <summary>Uploads a built Windows player, then applies the configured label. Returns the uploaded build version.</summary>
    public static async Task<string> UploadAsync(EpicSettings settings, EpicPublishingCredentials credentials, string executable, string buildRoot,
        string cloudDirectory, CancellationToken token, Action<string>? log = null)
    {
        Validate(settings, credentials, executable);
        if (!Directory.Exists(buildRoot) || !Directory.EnumerateFileSystemEntries(buildRoot).Any()) throw new InvalidDataException("The Windows build output is empty.");
        var publishing = settings.Publishing!;
        var appLaunch = AppLaunch(buildRoot, publishing.AppLaunch);
        var version = BuildVersion(publishing.BuildVersionPrefix, DateTime.UtcNow);
        var work = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(buildRoot))!, ".bpt", Guid.NewGuid().ToString("N"));
        var ignoreList = WriteIgnoreList(buildRoot, work);
        Directory.CreateDirectory(cloudDirectory);
        log?.Invoke($"[BuildPatchTool] Uploading {version} (launches {appLaunch}).");
        await RunAsync(executable, UploadArguments(settings, credentials, buildRoot, version, appLaunch, cloudDirectory, ignoreList), credentials.ClientSecret, token, log);
        if (publishing.Label.Length > 0)
        {
            log?.Invoke($"[BuildPatchTool] Labelling {version} as {publishing.Label} (Windows).");
            await RunAsync(executable, LabelArguments(settings, credentials, version), credentials.ClientSecret, token, log);
        }
        return version;
    }

    private static async Task RunAsync(string executable, string arguments, string secret, CancellationToken token, Action<string>? log)
    {
        var info = new ProcessStartInfo(executable, arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        info.Environment[SecretVariable] = secret;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Build Patch Tool could not start.");
        process.StandardInput.Close();
        var output = new StringBuilder();
        async Task Read(StreamReader reader)
        {
            while (await reader.ReadLineAsync(token) is { } line)
            {
                // Never echo the secret, even if a tool version prints its arguments or environment.
                if (secret.Length > 0) line = line.Replace(secret, "***", StringComparison.Ordinal);
                lock (output) output.AppendLine(line);
                log?.Invoke("[BuildPatchTool] " + line);
            }
        }
        var stdout = Read(process.StandardOutput);
        var stderr = Read(process.StandardError);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            throw;
        }
        try { await Task.WhenAll(stdout, stderr); }
        catch (OperationCanceledException) { }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Build Patch Tool failed (exit code {process.ExitCode}). Check the Console output, the IDs and the client's permissions for this artifact.\n{output}");
    }
}
