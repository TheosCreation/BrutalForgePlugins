[CmdletBinding()]
param([string]$Configuration='Release')
$ErrorActionPreference='Stop'
# MSBuild may supply a PSModulePath without Windows PowerShell's built-in modules.
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1') -Global
$pluginWorkspace=(Split-Path (Split-Path $PSScriptRoot))
$pluginDotnet=Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if(-not (Test-Path -LiteralPath $pluginDotnet)) {$pluginDotnet=(Get-Command dotnet -ErrorAction Stop).Source}
$pluginSource=Join-Path $pluginWorkspace 'Plugins/Audio.Fmod/BrutalForge.Audio.Fmod'
$box3dSource=Join-Path $pluginWorkspace 'Plugins/Physics.Box3D/BrutalForge.Physics.Box3D'
$steamSource=Join-Path $pluginWorkspace 'Plugins/Steamworks/BrutalForge.Steamworks'
$pluginRegistry=Join-Path $pluginWorkspace 'Engine/PackageRegistry'
& $pluginDotnet build (Join-Path $pluginSource 'BrutalForge.Audio.Fmod.csproj') -c $Configuration --nologo -v quiet
if($LASTEXITCODE -ne 0) {throw 'Optional FMOD adapter build failed.'}
$pluginBinary=Join-Path $pluginWorkspace ".build/bin/BrutalForge.Audio.Fmod/$Configuration/net10.0"
New-Item -ItemType Directory -Path $pluginRegistry -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression
$pluginArchivePath=Join-Path $pluginRegistry 'brutalforge.audio.fmod-1.1.0.bfplugin'
$pluginStream=[IO.File]::Create($pluginArchivePath+'.pending')
try {
    $pluginArchive=[IO.Compression.ZipArchive]::new($pluginStream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try {
        $pluginFiles=@{
            'plugin.json'=(Join-Path $pluginSource 'plugin.json')
            'BrutalForge.Audio.Fmod.dll'=(Join-Path $pluginBinary 'BrutalForge.Audio.Fmod.dll')
            'Brutal.Fmod.dll'=(Join-Path $pluginBinary 'Brutal.Fmod.dll')
            'NOTICE.txt'=(Join-Path $pluginSource 'NOTICE.txt')
        }
        foreach($pluginName in ($pluginFiles.Keys | Sort-Object)) {
            $pluginEntry=$pluginArchive.CreateEntry($pluginName,[IO.Compression.CompressionLevel]::Optimal)
            $pluginEntry.LastWriteTime=[DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $pluginEntryStream=$pluginEntry.Open()
            try {$pluginBytes=[IO.File]::ReadAllBytes($pluginFiles[$pluginName]);$pluginEntryStream.Write($pluginBytes,0,$pluginBytes.Length)} finally {$pluginEntryStream.Dispose()}
        }
    } finally {$pluginArchive.Dispose()}
} finally {$pluginStream.Dispose()}
Move-Item -LiteralPath ($pluginArchivePath+'.pending') -Destination $pluginArchivePath -Force
$box3dProject=Join-Path $box3dSource 'BrutalForge.Physics.Box3D.csproj'
& $pluginDotnet build $box3dProject -c $Configuration --nologo -v quiet
if($LASTEXITCODE -ne 0) {throw 'Optional Box3D adapter build failed.'}
$box3dBinary=Join-Path $pluginWorkspace ".build/bin/BrutalForge.Physics.Box3D/$Configuration/net10.0"
$box3dArchivePath=Join-Path $pluginRegistry 'brutalforge.physics.box3d-1.0.0.bfplugin'
$box3dStream=[IO.File]::Create($box3dArchivePath+'.pending')
try {
    $box3dArchive=[IO.Compression.ZipArchive]::new($box3dStream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try {
        $box3dFiles=@{
            'plugin.json'=(Join-Path $box3dSource 'plugin.json')
            'BrutalForge.Physics.Box3D.dll'=(Join-Path $box3dBinary 'BrutalForge.Physics.Box3D.dll')
            'box3d.dll'=(Join-Path $box3dBinary 'box3d.dll')
            'libbox3d.so'=(Join-Path $box3dBinary 'libbox3d.so')
            'BRUTAL-BOX3D-THIRD-PARTY-NOTICES.txt'=(Join-Path $box3dBinary 'LICENSES\BRUTAL-BOX3D-THIRD-PARTY-NOTICES.txt')
        }
        foreach($box3dName in ($box3dFiles.Keys | Sort-Object)) {
            $box3dEntry=$box3dArchive.CreateEntry($box3dName,[IO.Compression.CompressionLevel]::Optimal)
            $box3dEntry.LastWriteTime=[DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $box3dEntryStream=$box3dEntry.Open()
            try {$box3dBytes=[IO.File]::ReadAllBytes($box3dFiles[$box3dName]);$box3dEntryStream.Write($box3dBytes,0,$box3dBytes.Length)} finally {$box3dEntryStream.Dispose()}
        }
    } finally {$box3dArchive.Dispose()}
} finally {$box3dStream.Dispose()}
Move-Item -LiteralPath ($box3dArchivePath+'.pending') -Destination $box3dArchivePath -Force
function New-CatalogEntry($source,$archivePath) {
    $entry=Get-Content -LiteralPath (Join-Path $source 'plugin.json') -Raw | ConvertFrom-Json
    $entry | Add-Member downloadUrl ([IO.Path]::GetFileName($archivePath))
    $hasher=[Security.Cryptography.SHA256]::Create()
    try {$hash=[BitConverter]::ToString($hasher.ComputeHash([IO.File]::ReadAllBytes($archivePath))).Replace('-','').ToLowerInvariant()} finally {$hasher.Dispose()}
    $entry | Add-Member sha256 $hash
    return $entry
}
& (Join-Path $PSScriptRoot 'Build-SteamworksPackage.ps1') -Configuration $Configuration
$steamVersion=(Get-Content (Join-Path $steamSource 'plugin.json') -Raw | ConvertFrom-Json).version
$steamArchivePath=Join-Path $pluginRegistry ("brutalforge.steamworks-"+$steamVersion+".bfplugin")
$pluginManifest=New-CatalogEntry $pluginSource $pluginArchivePath
$box3dManifest=New-CatalogEntry $box3dSource $box3dArchivePath
$steamManifest=New-CatalogEntry $steamSource $steamArchivePath
$pluginBuiltIn=[ordered]@{id='brutalforge.audio.openal';version='1.25.2';name='OpenAL Soft';description='Default audio backend, included with the engine. WAV, Ogg and MP3 playback, positional effects, loops and music.';author='OpenAL Soft contributors / BrutalForge';license='LGPL-2.0-or-later (OpenAL Soft); MIT decoders';website='https://openal-soft.org/';category='Audio';apiVersion=1;builtin=$true}
$pluginCatalogJson=[ordered]@{version=1;plugins=@($pluginBuiltIn,$pluginManifest,$box3dManifest,$steamManifest)} | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText((Join-Path $pluginRegistry 'catalog.json'),$pluginCatalogJson+[Environment]::NewLine,[Text.UTF8Encoding]::new($false))
Write-Host "Plugin registry: $pluginRegistry (FMOD and Steamworks runtimes are not included; Box3D includes its Windows x64 runtime)."
& (Join-Path $PSScriptRoot 'Build-SteamAudioPackage.ps1') -Configuration $Configuration
& (Join-Path $PSScriptRoot 'Build-RakNetPackage.ps1') -Configuration $Configuration
& (Join-Path $PSScriptRoot 'Build-RelayPackage.ps1') -Configuration $Configuration
& (Join-Path $PSScriptRoot 'Build-VoicePackage.ps1') -Configuration $Configuration -SkipDependencies

& (Join-Path $PSScriptRoot 'Build-CsgPackage.ps1') -Configuration $Configuration
# Every other plugin (Plugins/<Area>/<Project>/plugin.json) uses the generic packager (Templates/Plugin layout, no native runtimes).
$dedicatedPackages=@('brutalforge.audio.fmod','brutalforge.physics.box3d','brutalforge.steamworks','brutalforge.audio.steamaudio','brutalforge.networking.raknet','brutalforge.networking.relay','brutalforge.voice.opus','brutalforge.csg')
foreach($pluginJson in Get-ChildItem -Path (Join-Path $pluginWorkspace 'Plugins/*/*/plugin.json')) {
    $pluginId=(Get-Content -LiteralPath $pluginJson.FullName -Raw | ConvertFrom-Json).id
    if($dedicatedPackages -notcontains $pluginId) {& (Join-Path $pluginWorkspace 'tools/Build-PluginPackage.ps1') -Plugin $pluginJson.DirectoryName -Configuration $Configuration}
}
