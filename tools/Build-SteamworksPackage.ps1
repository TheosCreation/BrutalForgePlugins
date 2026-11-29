[CmdletBinding()]
param([string]$Configuration='Release',[switch]$InstallWalkingSim,[string]$NativeRuntime='')
$ErrorActionPreference='Stop'
$workspace=(Split-Path (Split-Path $PSScriptRoot))
$source=Join-Path $workspace 'Plugins/Steamworks/BrutalForge.Steamworks'
$manifest=Get-Content "$source/plugin.json" -Raw | ConvertFrom-Json
dotnet build "$workspace/Plugins/Steamworks/BrutalForge.Steamworks.Editor/BrutalForge.Steamworks.Editor.csproj" -c $Configuration -v quiet
if($LASTEXITCODE -ne 0) { throw 'Steamworks plugin build failed.' }
$binary=Join-Path $workspace ".build/bin/BrutalForge.Steamworks/$Configuration/net10.0"
$stage=Join-Path $workspace ('.build/steamworks-package-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -LiteralPath "$workspace/.build/bin/BrutalForge.Steamworks.Editor/$Configuration/net10.0/BrutalForge.Steamworks.Editor.dll" -Destination $stage
Copy-Item -LiteralPath "$binary/BrutalForge.Steamworks.dll" -Destination $stage
# The Windows wrapper straight from ThirdParty: the build output once held the Linux one under the same name.
Copy-Item -LiteralPath "$source/ThirdParty/Steamworks.NET/Steamworks.NET.dll" -Destination $stage
$linuxWrapper=Join-Path $stage 'runtimes/linux-x64'
New-Item -ItemType Directory -Path $linuxWrapper -Force | Out-Null
Copy-Item -LiteralPath "$source/ThirdParty/Steamworks.NET/linux-x64/Steamworks.NET.dll" -Destination $linuxWrapper
# README.md sits in the plugin folder, one level above the project.
foreach($name in @('plugin.json','README.md','NOTICE.txt')) { Copy-Item -LiteralPath $(if ($name -eq 'README.md') { Join-Path (Split-Path $source) $name } else { "$source/$name" }) -Destination $stage }
Copy-Item -LiteralPath "$source/ThirdParty/Steamworks.NET/LICENSE.txt" -Destination "$stage/Steamworks.NET.LICENSE.txt"
$archive=Join-Path $workspace ".build/PackageRegistry/brutalforge.steamworks-$($manifest.version).bfplugin"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage,"$archive.pending")
Move-Item -LiteralPath "$archive.pending" -Destination $archive -Force
$workshopHasher=[Security.Cryptography.SHA256]::Create()
try { $hash=[BitConverter]::ToString($workshopHasher.ComputeHash([IO.File]::ReadAllBytes($archive))).Replace('-','').ToLowerInvariant() }
finally { $workshopHasher.Dispose() }
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archive))
$manifest | Add-Member sha256 $hash
$catalogPath=Join-Path $workspace '.build/PackageRegistry/catalog.json'
$catalogText=[IO.File]::ReadAllText($catalogPath)
$entryJson=$manifest | ConvertTo-Json -Depth 10
$pattern='(?s)\{\s*"id"\s*:\s*"brutalforge\.steamworks"(?:[^{}]|\{[^{}]*\})*\}'
if([regex]::IsMatch($catalogText,$pattern)) {
    $catalogText=[regex]::Replace($catalogText,$pattern,[System.Text.RegularExpressions.MatchEvaluator]{param($match) $entryJson})
} else {
    $closing=$catalogText.LastIndexOf(']')
    $catalogText=$catalogText.Substring(0,$closing).TrimEnd()+",`n"+$entryJson+"`n"+$catalogText.Substring($closing)
}
[IO.File]::WriteAllText($catalogPath,$catalogText)
if($InstallWalkingSim) {
    if([string]::IsNullOrWhiteSpace($NativeRuntime)) {
        # Reuse the developer-supplied SDK 1.61 runtime already installed for the existing Steam integration.
        $NativeRuntime=Join-Path $workspace 'Games/YoureHereAgain/Packages/Installed/brutalforge.steamworks/1.0.2/steam_api64.dll'
    }
    if(-not (Test-Path -LiteralPath $NativeRuntime)) { throw 'Supply the SDK 1.61 steam_api64.dll with -NativeRuntime.' }
    $packages=Join-Path $workspace 'Games/WalkingSim/Packages'
    $destination=Join-Path $packages "Installed/brutalforge.steamworks/$($manifest.version)"
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -Path "$stage/*" -Destination $destination -Force
    Copy-Item -LiteralPath $NativeRuntime -Destination "$destination/steam_api64.dll" -Force
    $lockPath=Join-Path $packages 'packages.lock.json'
    $pluginLock=Get-Content $lockPath -Raw | ConvertFrom-Json
    $pluginLock.plugins=@($pluginLock.plugins | Where-Object id -ne $manifest.id)+@(@{id=$manifest.id;version=$manifest.version;sha256=$hash;enabled=$true})
    [IO.File]::WriteAllText($lockPath,($pluginLock | ConvertTo-Json -Depth 10)+[Environment]::NewLine)
}
Write-Host "Steamworks plugin packaged: $archive"
