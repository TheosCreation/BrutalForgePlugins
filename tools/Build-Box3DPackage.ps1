param([string]$Configuration = 'Release', [string]$InstallProject = '')
# Packages the Box3D physics plugin (Windows box3d.dll and Linux libbox3d.so) and updates only its catalog entry.
$ErrorActionPreference = 'Stop'
$workspace = (Split-Path (Split-Path $PSScriptRoot))
$source = Join-Path $workspace 'Plugins/Physics.Box3D/BrutalForge.Physics.Box3D'
& dotnet build (Join-Path $source 'BrutalForge.Physics.Box3D.csproj') -c $Configuration --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Box3D plugin build failed.' }
$binary = Join-Path $workspace ".build/bin/BrutalForge.Physics.Box3D/$Configuration/net10.0"
$registry = Join-Path $workspace '.build/PackageRegistry'
$manifest = Get-Content -LiteralPath (Join-Path $source 'plugin.json') -Raw | ConvertFrom-Json
$files = [ordered]@{
    'BRUTAL-BOX3D-THIRD-PARTY-NOTICES.txt' = (Join-Path $binary 'LICENSES/BRUTAL-BOX3D-THIRD-PARTY-NOTICES.txt')
    'BrutalForge.Physics.Box3D.dll' = (Join-Path $binary 'BrutalForge.Physics.Box3D.dll')
    'box3d.dll' = (Join-Path $binary 'box3d.dll')
    'libbox3d.so' = (Join-Path $binary 'libbox3d.so')
    'plugin.json' = (Join-Path $source 'plugin.json')
}
$archive = Join-Path $registry "brutalforge.physics.box3d-$($manifest.version).bfplugin"
Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Create($archive + '.pending')
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($name in $files.Keys) {
            $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $output = $entry.Open()
            try { $bytes = [IO.File]::ReadAllBytes($files[$name]); $output.Write($bytes, 0, $bytes.Length) }
            finally { $output.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Move-Item -LiteralPath ($archive + '.pending') -Destination $archive -Force
$catalogPath = Join-Path $registry 'catalog.json'
$catalogText = [IO.File]::ReadAllText($catalogPath)
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archive))
$manifest | Add-Member sha256 (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
$entryJson = $manifest | ConvertTo-Json -Depth 10
$pattern = '(?s)\{\s*"id"\s*:\s*"brutalforge\.physics\.box3d"(?:[^{}]|\{[^{}]*\})*\}'
if ([regex]::IsMatch($catalogText, $pattern)) { $catalogText = [regex]::Replace($catalogText, $pattern, [System.Text.RegularExpressions.MatchEvaluator]{ param($match) $entryJson }) }
else {
    $end = $catalogText.LastIndexOf(']')
    $catalogText = $catalogText.Substring(0, $end).TrimEnd() + ",`n" + $entryJson + "`n" + $catalogText.Substring($end)
}
[IO.File]::WriteAllText($catalogPath, $catalogText, [Text.UTF8Encoding]::new($false))
if ($InstallProject) {
    $project = (Resolve-Path -LiteralPath $InstallProject).Path
    $installed = Join-Path $project "Packages/Installed/brutalforge.physics.box3d/$($manifest.version)"
    New-Item -ItemType Directory -Force $installed | Out-Null
    foreach ($name in $files.Keys) { Copy-Item -LiteralPath $files[$name] -Destination (Join-Path $installed $name) -Force }
}
Write-Host "Box3D package: $archive"
