[CmdletBinding()]
param([string]$Configuration = 'Release', [switch]$InstallWalkingSim, [switch]$SkipDependencies)
$ErrorActionPreference = 'Stop'
$workspace = (Split-Path (Split-Path $PSScriptRoot))
$catalogPath = Join-Path $workspace '.build/PackageRegistry/catalog.json'
$originalCatalog = [IO.File]::ReadAllText($catalogPath)
# Build all output providers as well as media transport. The nested voice build uses SkipDependencies.
if (-not $SkipDependencies) {
    & "$PSScriptRoot/Build-PluginPackages.ps1" -Configuration $Configuration
}
$source = Join-Path $workspace 'Plugins/Voice.Opus/BrutalForge.Voice.Opus'
dotnet build "$source/BrutalForge.Voice.Opus.csproj" -c $Configuration -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Opus voice plugin build failed.' }
$binary = Join-Path $workspace ".build/bin/BrutalForge.Voice.Opus/$Configuration/net10.0"
$stage = Join-Path $workspace ('.build/voice-package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
foreach ($name in @('BrutalForge.Voice.Opus.dll','Concentus.dll','NAudio.Core.dll','NAudio.WinMM.dll')) {
    Copy-Item -LiteralPath "$binary/$name" -Destination $stage
}
# README.md sits in the plugin folder, one level above the project.
foreach ($name in @('plugin.json','README.md','NAudio.LICENSE.txt')) { Copy-Item -LiteralPath $(if ($name -eq 'README.md') { Join-Path (Split-Path $source) $name } else { "$source/$name" }) -Destination $stage }
Copy-Item -LiteralPath "$env:USERPROFILE/.nuget/packages/concentus/2.2.2/LICENSE" -Destination "$stage/Concentus.LICENSE.txt"
$archive = Join-Path $workspace '.build/PackageRegistry/brutalforge.voice.opus-1.0.0.bfplugin'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, "$archive.pending")
Move-Item -LiteralPath "$archive.pending" -Destination $archive -Force
$manifest = Get-Content "$source/plugin.json" -Raw | ConvertFrom-Json
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archive))
$manifest | Add-Member sha256 $hash
$catalogPath = Join-Path $workspace '.build/PackageRegistry/catalog.json'
$catalog = Get-Content $catalogPath -Raw | ConvertFrom-Json
$catalog.plugins = @($catalog.plugins | Where-Object id -ne $manifest.id) + @($manifest)
$catalogText = $originalCatalog
foreach ($id in @('brutalforge.audio.fmod','brutalforge.networking.raknet','brutalforge.networking.relay','brutalforge.audio.steamaudio','brutalforge.steamworks')) {
    $updated = $catalog.plugins | Where-Object id -eq $id
    if ($null -eq $updated) { throw "Required plugin package '$id' is missing. Rebuild without -SkipDependencies." }
    $pattern = '(?s)("id"\s*:\s*"' + [regex]::Escape($id) + '".*?"sha256"\s*:\s*")[^"]*(")'
    if ($id -eq 'brutalforge.steamworks' -and [regex]::IsMatch($catalogText,$pattern)) {
        $steamPattern='(?s)\{\s*"id"\s*:\s*"brutalforge\.steamworks"[^{}]*\}'
        $steamJson=$updated | ConvertTo-Json -Depth 10
        $catalogText=[regex]::Replace($catalogText,$steamPattern,[System.Text.RegularExpressions.MatchEvaluator]{param($match) $steamJson})
    } elseif ([regex]::IsMatch($catalogText, $pattern)) {
        $catalogText = [regex]::Replace($catalogText, $pattern, [System.Text.RegularExpressions.MatchEvaluator]{ param($match) $match.Groups[1].Value + $updated.sha256 + $match.Groups[2].Value })
    } else {
        $closing = $catalogText.LastIndexOf(']')
        $entryJson = $updated | ConvertTo-Json -Depth 10
        $catalogText = $catalogText.Substring(0, $closing).TrimEnd() + ",`n" + $entryJson + "`n" + $catalogText.Substring($closing)
    }
}
$voiceJson = $manifest | ConvertTo-Json -Depth 10
$voicePattern = '(?s)\{\s*"id"\s*:\s*"brutalforge\.voice\.opus"[^{}]*\}'
if ([regex]::IsMatch($catalogText, $voicePattern)) {
    $catalogText = [regex]::Replace($catalogText, $voicePattern, [System.Text.RegularExpressions.MatchEvaluator]{ param($match) $voiceJson })
} else {
    $closing = $catalogText.LastIndexOf(']')
    $catalogText = $catalogText.Substring(0, $closing).TrimEnd() + ",`n" + $voiceJson + "`n" + $catalogText.Substring($closing)
}
[IO.File]::WriteAllText($catalogPath, $catalogText)
if ($InstallWalkingSim) {
    $packages = Join-Path $workspace 'Games/WalkingSim/Packages'
    $lockPath = Join-Path $packages 'packages.lock.json'
    $pluginLock = Get-Content $lockPath -Raw | ConvertFrom-Json
    foreach ($id in @('brutalforge.audio.fmod','brutalforge.networking.raknet','brutalforge.networking.relay','brutalforge.audio.steamaudio','brutalforge.voice.opus')) {
        $entry = $catalog.plugins | Where-Object id -eq $id
        if ($null -eq $entry) { throw "Required plugin package '$id' is missing. Rebuild without -SkipDependencies." }
        $destination = Join-Path $packages "Installed/$id/$($entry.version)"
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $workspace ".build/PackageRegistry/$($entry.downloadUrl)"), $destination, $true)
        $pluginLock.plugins = @($pluginLock.plugins | Where-Object id -ne $id) + @(@{id=$id;version=$entry.version;sha256=$entry.sha256;enabled=$true})
    }
    [IO.File]::WriteAllText($lockPath, ($pluginLock | ConvertTo-Json -Depth 10) + [Environment]::NewLine)
}
Write-Host "Opus voice packaged: $archive"
