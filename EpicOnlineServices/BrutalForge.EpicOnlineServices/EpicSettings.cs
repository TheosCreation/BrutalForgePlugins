using System.Text.Json.Serialization;

namespace BrutalForge.EpicOnlineServices;

/// <summary>How the game signs in to Epic when the Epic Games Launcher did not start it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EpicLoginMode>))]
public enum EpicLoginMode
{
    /// <summary>Sign in only with the exchange code the Epic Games Launcher passes. Other launches (Steam, the editor) skip Epic.</summary>
    LauncherOnly,
    /// <summary>Also sign in through the EOS SDK's Developer Authentication Tool, for testing outside the launcher.</summary>
    DeveloperTool,
    /// <summary>Also sign in with the player's saved Epic login, or the Epic account portal in a browser window.</summary>
    AccountPortal
}

/// <summary>Epic Online Services settings, stored in <c>ProjectSettings/epic.json</c>.</summary>
/// <remarks>
/// The IDs come from the Epic Developer Portal: Product Settings shows the product, sandbox and deployment IDs; Clients shows a
/// client with the GameClient policy. That client ships inside the game, so its secret is not a publishing credential.
/// Build Patch Tool credentials are separate and never stored here (see the editor plugin's per-user credentials).
/// </remarks>
public sealed record EpicSettings
{
    /// <summary>False keeps the plugin installed but never contacts Epic.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>Product ID (Product Settings).</summary>
    public string ProductId { get; init; } = "";
    /// <summary>Sandbox ID used when the launcher does not pass one (normally the Live sandbox).</summary>
    public string SandboxId { get; init; } = "";
    /// <summary>Deployment ID used when the launcher does not pass one; it must belong to <see cref="SandboxId"/>.</summary>
    public string DeploymentId { get; init; } = "";
    /// <summary>Sandbox ID used outside the Epic Games Launcher (editor Play, test sign-ins), normally the Dev sandbox.
    /// Blank uses <see cref="SandboxId"/>.</summary>
    public string TestSandboxId { get; init; } = "";
    /// <summary>Deployment ID used with <see cref="TestSandboxId"/>; it must belong to that sandbox.</summary>
    public string TestDeploymentId { get; init; } = "";
    /// <summary>Game client ID (Product Settings &gt; Clients, GameClient policy).</summary>
    public string ClientId { get; init; } = "";
    /// <summary>Game client secret. It ships with the game; do not reuse the Build Patch Tool secret here.</summary>
    public string ClientSecret { get; init; } = "";
    /// <summary>64 hexadecimal characters that encrypt cloud saves (Player Data Storage). Never change it after release.</summary>
    public string EncryptionKey { get; init; } = "";
    /// <summary>Sign-in used when the launcher did not start the game.</summary>
    public EpicLoginMode LoginMode { get; init; } = EpicLoginMode.LauncherOnly;
    /// <summary>Developer Authentication Tool address, for <see cref="EpicLoginMode.DeveloperTool"/>.</summary>
    public string DeveloperToolHost { get; init; } = "localhost:6547";
    /// <summary>Credential name created in the Developer Authentication Tool.</summary>
    public string DeveloperToolCredential { get; init; } = "";
    /// <summary>Loads the Epic overlay (achievement toasts, friends). It renders over OpenGL on Windows.</summary>
    public bool Overlay { get; init; } = true;
    /// <summary>Optional editor publishing configuration. Runtime sessions do not need it.</summary>
    public EpicPublishingSettings? Publishing { get; init; }

    /// <summary>Sandbox and deployment for this launch: the launcher's when it passes them, the test pair outside the launcher
    /// when both are set, otherwise <see cref="SandboxId"/> and <see cref="DeploymentId"/>.</summary>
    public (string SandboxId, string DeploymentId) DeploymentFor(EpicLaunchArguments launch)
    {
        if (!launch.FromLauncher && launch.SandboxId.Length == 0 && TestSandboxId.Length > 0 && TestDeploymentId.Length > 0)
            return (TestSandboxId, TestDeploymentId);
        return (launch.SandboxId.Length > 0 ? launch.SandboxId : SandboxId, launch.DeploymentId.Length > 0 ? launch.DeploymentId : DeploymentId);
    }

    /// <summary>Returns the first missing runtime setting, or null when the game can create an EOS platform.</summary>
    public string? MissingRuntimeSetting()
    {
        if (ProductId.Length == 0) return "Product ID";
        if (SandboxId.Length == 0) return "Sandbox ID";
        if (DeploymentId.Length == 0) return "Deployment ID";
        if (ClientId.Length == 0) return "Client ID";
        if (ClientSecret.Length == 0) return "Client secret";
        return null;
    }

    /// <summary>True when <paramref name="key"/> is a valid Player Data Storage encryption key (64 hexadecimal characters).</summary>
    public static bool IsValidEncryptionKey(string key) => key.Length == 64 && key.All(Uri.IsHexDigit);
}

/// <summary>Build Patch Tool upload settings, stored under <c>publishing</c> in <c>ProjectSettings/epic.json</c>.</summary>
public sealed record EpicPublishingSettings
{
    /// <summary>Organization ID (Organization settings in the Developer Portal).</summary>
    public string OrganizationId { get; init; } = "";
    /// <summary>Artifact ID that receives Windows builds (Product Settings &gt; Artifacts and Namespaces).</summary>
    public string ArtifactId { get; init; } = "";
    /// <summary>BuildPatchTool executable. Blank uses the copy the editor downloads.</summary>
    public string BuildPatchToolPath { get; init; } = "";
    /// <summary>Executable the launcher starts, relative to the build root. Blank picks the build's only .exe.</summary>
    public string AppLaunch { get; init; } = "";
    /// <summary>Arguments the launcher passes to the game.</summary>
    public string AppArgs { get; init; } = "";
    /// <summary>Prefix of each upload's unique build version; a timestamp is appended.</summary>
    public string BuildVersionPrefix { get; init; } = "";
    /// <summary>Label applied after a successful upload, such as a test label. Blank uploads without labelling.</summary>
    public string Label { get; init; } = "";
    /// <summary>Sandbox the label applies to. Blank uses the artifact's default.</summary>
    public string LabelSandboxId { get; init; } = "";
}
