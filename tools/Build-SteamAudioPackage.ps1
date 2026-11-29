[CmdletBinding()]
param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$workspace = (Split-Path (Split-Path $PSScriptRoot))
$audioDotnet = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $audioDotnet)) { $audioDotnet = (Get-Command dotnet -ErrorAction Stop).Source }
$source = Join-Path $workspace 'Plugins/Audio.SteamAudio/BrutalForge.Audio.SteamAudio'
$binding = Join-Path $workspace '../../Repos/BRUTAL/Brutal.SteamAudio'
& $audioDotnet build "$source/BrutalForge.Audio.SteamAudio.csproj" -c $Configuration -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Steam Audio plugin build failed.' }
& $audioDotnet pack "$binding/Brutal.SteamAudio.csproj" -c $Configuration -o "$workspace/.build/packages" -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Steam Audio binding pack failed.' }
$binary = Join-Path $workspace ".build/bin/BrutalForge.Audio.SteamAudio/$Configuration/net10.0"
$archivePath = Join-Path $workspace '.build/PackageRegistry/brutalforge.audio.steamaudio-1.1.0.bfplugin'
Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Create($archivePath + '.pending')
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $files = @{}
        foreach ($file in Get-ChildItem $binary -Filter '*.dll') {
            if ($file.Name -eq 'phonon.dll' -or $file.Name -eq 'Brutal.SteamAudio.dll' -or $file.Name -eq 'BrutalForge.Audio.SteamAudio.dll') {
                $files[$file.Name] = $file.FullName
            }
        }
        foreach ($name in @('plugin.json', 'README.md', 'NOTICE.txt')) { $files[$name] = Join-Path $source $name }
        $files['README.md'] = Join-Path (Split-Path $source) 'README.md'  # README sits in the plugin folder
        $files['SteamAudio.LICENSE.md'] = Join-Path $binding 'LICENSE.md'
        $files['SteamAudio.THIRDPARTY.md'] = Join-Path $binding 'THIRDPARTY.md'
        foreach ($name in ($files.Keys | Sort-Object)) {
            $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $target = $entry.Open()
            try { $data = [IO.File]::ReadAllBytes($files[$name]); $target.Write($data, 0, $data.Length) } finally { $target.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }
Move-Item -LiteralPath ($archivePath + '.pending') -Destination $archivePath -Force
$catalogPath = Join-Path $workspace '.build/PackageRegistry/catalog.json'
$catalog = Get-Content $catalogPath -Raw | ConvertFrom-Json
$manifest = Get-Content "$source/plugin.json" -Raw | ConvertFrom-Json
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archivePath))
$hasher = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($hasher.ComputeHash([IO.File]::ReadAllBytes($archivePath))).Replace('-', '').ToLowerInvariant() }
finally { $hasher.Dispose() }
$manifest | Add-Member sha256 $hash
$catalog.plugins = @($catalog.plugins | Where-Object id -ne $manifest.id) + @($manifest)
[IO.File]::WriteAllText($catalogPath, ($catalog | ConvertTo-Json -Depth 8) + [Environment]::NewLine)
Write-Host "Steam Audio package: $archivePath"
