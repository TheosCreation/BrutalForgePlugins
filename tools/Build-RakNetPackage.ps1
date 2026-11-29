[CmdletBinding()]
param([string]$Configuration = 'Release', [switch]$InstallWalkingSim)
$ErrorActionPreference = 'Stop'
$workspace = (Split-Path (Split-Path $PSScriptRoot))
$source = Join-Path $workspace 'Plugins/Networking.RakNet/BrutalForge.Networking.RakNet'
dotnet build "$source/BrutalForge.Networking.RakNet.csproj" -c $Configuration -v quiet
if ($LASTEXITCODE -ne 0) { throw 'RakNet plugin build failed.' }
$binary = Join-Path $workspace ".build/bin/BrutalForge.Networking.RakNet/$Configuration/net10.0"
$stage = Join-Path $workspace ('.build/raknet-package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
foreach ($name in @('BrutalForge.Networking.RakNet.dll', 'Brutal.RakNet.dll')) { Copy-Item -LiteralPath "$binary/$name" -Destination $stage }
Copy-Item -LiteralPath "$binary/runtimes/win-x64/native/RakNetDLL.dll" -Destination $stage
# README.md sits in the plugin folder, one level above the project.
foreach ($name in @('plugin.json','README.md')) { Copy-Item -LiteralPath $(if ($name -eq 'README.md') { Join-Path (Split-Path $source) $name } else { "$source/$name" }) -Destination $stage }
Copy-Item -LiteralPath "$env:USERPROFILE/.nuget/packages/ahwoo.brutal.raknet/2026.10.2/LICENSE.txt" -Destination "$stage/RakNet.LICENSE.txt"
$archive = Join-Path $workspace '.build/PackageRegistry/brutalforge.networking.raknet-1.0.0.bfplugin'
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
[IO.File]::WriteAllText($catalogPath, ($catalog | ConvertTo-Json -Depth 10) + [Environment]::NewLine)
if ($InstallWalkingSim) {
    $packages = Join-Path $workspace 'Games/WalkingSim/Packages'
    $destination = Join-Path $packages 'Installed/brutalforge.networking.raknet/1.0.0'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item -Path "$stage/*" -Destination $destination -Force
    $lockPath = Join-Path $packages 'packages.lock.json'
    $pluginLock = Get-Content $lockPath -Raw | ConvertFrom-Json
    $pluginLock.plugins = @($pluginLock.plugins | Where-Object id -ne $manifest.id) + @(@{id=$manifest.id;version=$manifest.version;sha256=$hash;enabled=$true})
    [IO.File]::WriteAllText($lockPath, ($pluginLock | ConvertTo-Json -Depth 10) + [Environment]::NewLine)
}
Write-Host "RakNet plugin packaged: $archive"
