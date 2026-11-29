namespace BrutalForge.Steamworks;

/// <summary>Optional SteamPipe configuration. App ID comes from the parent SteamSettings.</summary>
public sealed record SteamPublishingSettings
{
    public uint WindowsDepotId { get; init; }
    public uint LinuxDepotId { get; init; }
    public string SteamCmdPath { get; init; } = "";
    public string Account { get; init; } = "";
    public string Branch { get; init; } = "";
    public string Description { get; init; } = "BrutalForge build";
}
