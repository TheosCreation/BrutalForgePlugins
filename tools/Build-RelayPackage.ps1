[CmdletBinding()]
param([string]$Configuration='Release',[switch]$InstallWalkingSim)
$ErrorActionPreference='Stop'
$workspace=(Split-Path (Split-Path $PSScriptRoot))
$source=Join-Path $workspace 'Plugins/Networking.Relay/BrutalForge.Networking.Relay'
dotnet build "$source/BrutalForge.Networking.Relay.csproj" -c $Configuration -v quiet
if($LASTEXITCODE -ne 0) { throw 'Lobby relay plugin build failed.' }
$binary=Join-Path $workspace ".build/bin/BrutalForge.Networking.Relay/$Configuration/net10.0"
$stage=Join-Path $workspace ('.build/relay-package-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -LiteralPath "$binary/BrutalForge.Networking.Relay.dll","$source/plugin.json","$(Split-Path $source)/README.md" -Destination $stage
$archive=Join-Path $workspace '.build/PackageRegistry/brutalforge.networking.relay-1.0.0.bfplugin'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage,"$archive.pending")
Move-Item -LiteralPath "$archive.pending" -Destination $archive -Force
$manifest=Get-Content "$source/plugin.json" -Raw | ConvertFrom-Json
$hash=(Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archive))
$manifest | Add-Member sha256 $hash
$catalogPath=Join-Path $workspace '.build/PackageRegistry/catalog.json'
$catalogText=[IO.File]::ReadAllText($catalogPath)
$entryJson=$manifest | ConvertTo-Json -Depth 10
$pattern='(?s)\{\s*"id"\s*:\s*"brutalforge\.networking\.relay"[^{}]*\}'
if([regex]::IsMatch($catalogText,$pattern)) {
    $catalogText=[regex]::Replace($catalogText,$pattern,[System.Text.RegularExpressions.MatchEvaluator]{param($match) $entryJson})
} else {
    $closing=$catalogText.LastIndexOf(']')
    $catalogText=$catalogText.Substring(0,$closing).TrimEnd()+",`n"+$entryJson+"`n"+$catalogText.Substring($closing)
}
[IO.File]::WriteAllText($catalogPath,$catalogText)
if($InstallWalkingSim) {
    $packages=Join-Path $workspace 'Games/WalkingSim/Packages'
    $destination=Join-Path $packages 'Installed/brutalforge.networking.relay/1.0.0'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -Path "$stage/*" -Destination $destination -Force
    $lockPath=Join-Path $packages 'packages.lock.json'
    $pluginLock=Get-Content $lockPath -Raw | ConvertFrom-Json
    $pluginLock.plugins=@($pluginLock.plugins | Where-Object id -ne $manifest.id)+@(@{id=$manifest.id;version=$manifest.version;sha256=$hash;enabled=$true})
    [IO.File]::WriteAllText($lockPath,($pluginLock | ConvertTo-Json -Depth 10)+[Environment]::NewLine)
}
Write-Host "Lobby relay plugin packaged: $archive"
