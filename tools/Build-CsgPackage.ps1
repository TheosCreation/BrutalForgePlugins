param([string]$Configuration = 'Debug', [string]$InstallProject = '')
$ErrorActionPreference = 'Stop'
$workspace = (Split-Path (Split-Path $PSScriptRoot))
$source = Join-Path $workspace 'Plugins/Csg/BrutalForge.Csg'
$editorProject = Join-Path $workspace 'Plugins/Csg/BrutalForge.Csg.Editor/BrutalForge.Csg.Editor.csproj'
& dotnet build $editorProject -c $Configuration -p:SkipPluginRegistry=true --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'CSG plugin build failed.' }
$binary = Join-Path $workspace ".build/bin/BrutalForge.Csg.Editor/$Configuration/net10.0"
$registry = Join-Path $workspace '.build/PackageRegistry'
$stage = Join-Path $workspace '.build/CsgPackage'
New-Item -ItemType Directory -Force $stage, $registry | Out-Null
# libmanifoldc.so (Linux, from Plugins/tools/Build-LinuxNatives.ps1) has its own name, so both platforms' natives ship together.
$files = @('BrutalForge.Csg.dll', 'BrutalForge.Csg.Editor.dll', 'ManifoldNET.dll', 'manifoldc.dll', 'tbb12.dll', 'libmanifoldc.so', 'manifold.LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $source 'plugin.json') -Destination $stage -Force
# The license is not build output; player builds move plugin licenses into ThirdParty/Plugins/<id>/ when staging.
Copy-Item -LiteralPath (Join-Path $source 'ThirdParty/linux-x64/manifold.LICENSE.txt') -Destination $stage -Force
foreach ($file in $files | Where-Object { $_ -ne 'manifold.LICENSE.txt' }) { Copy-Item -LiteralPath (Join-Path $binary $file) -Destination $stage -Force }
$archive = Join-Path $registry 'brutalforge.csg-1.0.0.bfplugin'
Add-Type -AssemblyName System.IO.Compression
$stream = [IO.File]::Create($archive + ".pending")
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($file in (@('plugin.json') + $files | Sort-Object)) {
            $entry = $zip.CreateEntry($file, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980,1,1,0,0,0,[TimeSpan]::Zero)
            $output = $entry.Open()
            try { $bytes = [IO.File]::ReadAllBytes((Join-Path $stage $file)); $output.Write($bytes,0,$bytes.Length) }
            finally { $output.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
Move-Item -LiteralPath ($archive + ".pending") -Destination $archive -Force
$catalogPath = Join-Path $registry 'catalog.json'
$catalogText = [IO.File]::ReadAllText($catalogPath)
$manifest = Get-Content -LiteralPath (Join-Path $source 'plugin.json') -Raw | ConvertFrom-Json
$manifest | Add-Member downloadUrl ([IO.Path]::GetFileName($archive))
$manifest | Add-Member sha256 (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
$entry = $manifest | ConvertTo-Json -Depth 10
$pattern = '(?s)\{[^{}]*"id"\s*:\s*"brutalforge\.csg"[^{}]*\}'
if ([regex]::IsMatch($catalogText,$pattern)) { $catalogText = [regex]::Replace($catalogText,$pattern,[System.Text.RegularExpressions.MatchEvaluator]{param($match) $entry}) }
else {
    $end = $catalogText.LastIndexOf(']')
    $catalogText = $catalogText.Insert($end, "," + [Environment]::NewLine + $entry + [Environment]::NewLine)
}
[IO.File]::WriteAllText($catalogPath, $catalogText, [Text.UTF8Encoding]::new($false))
if ($InstallProject) {
    $project = (Resolve-Path -LiteralPath $InstallProject).Path
    $installed = Join-Path $project 'Packages/Installed/brutalforge.csg/1.0.0'
    New-Item -ItemType Directory -Force $installed | Out-Null
    foreach ($file in (@('plugin.json') + $files)) { Copy-Item -LiteralPath (Join-Path $stage $file) -Destination $installed -Force }
}
Write-Host "CSG package: $archive"
