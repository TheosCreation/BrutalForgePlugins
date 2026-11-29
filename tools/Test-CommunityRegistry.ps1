# Validates community.json, the public list of community-made plugins, the way the engine's
# Package Manager will read it (PluginManager.ReadCatalogAsync / InstallAsync). Run by
# .github/workflows/validate-community.yml on every pull request; run it locally before opening one:
#   pwsh tools/Test-CommunityRegistry.ps1 [-Catalog community.json] [-SkipDownloads]
param(
    [string]$Catalog = (Join-Path $PSScriptRoot '../community.json'),
    [switch]$SkipDownloads
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$maximumBytes = 128MB
$errors = [System.Collections.Generic.List[string]]::new()
function Fail([string]$entry, [string]$message) { $errors.Add("${entry}: $message") }

$document = Get-Content -LiteralPath $Catalog -Raw | ConvertFrom-Json
if ($document.version -ne 1) { throw "$Catalog must have ""version"": 1." }
$entries = @($document.plugins)

# Ids of the official plugins in this repository: a community entry may not reuse them.
$official = Get-ChildItem -Path (Join-Path $PSScriptRoot '..') -Filter plugin.json -Recurse -Depth 3 -File |
    ForEach-Object { (Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json).id }

$seen = @{}
foreach ($entry in $entries) {
    $name = if ($entry.id) { "$($entry.id) $($entry.version)" } else { '(entry without id)' }
    foreach ($field in 'id', 'version', 'name', 'description', 'author', 'license', 'downloadUrl', 'sha256') {
        if (-not $entry.$field) { Fail $name "missing ""$field""" }
    }
    if ($entry.id -notmatch '^[a-z0-9][a-z0-9.-]{1,79}$') { Fail $name 'id must be lower-case letters, digits, dots or dashes (2-80 characters)' }
    if ($entry.id -like 'brutalforge.*') { Fail $name 'the brutalforge. id prefix is reserved for official plugins; use your own prefix' }
    if ($official -contains $entry.id) { Fail $name 'id belongs to an official plugin' }
    if ($seen.ContainsKey($entry.id)) { Fail $name 'id is listed twice; keep one entry per plugin (update its version instead)' }
    $seen[$entry.id] = $true
    $parsed = $null
    if (-not [Version]::TryParse([string]$entry.version, [ref]$parsed)) { Fail $name 'version must look like 1.2.3' }
    if ($entry.apiVersion -ne 1) { Fail $name 'apiVersion must be 1' }
    if ($entry.builtin) { Fail $name 'community plugins cannot be built in' }
    if ($entry.downloadUrl -notmatch '^https://') { Fail $name 'downloadUrl must be an absolute https:// URL (for example a GitHub release asset)' }
    if ($entry.repository -and $entry.repository -notmatch '^https://') { Fail $name 'repository must be an https:// URL' }
    if ($entry.sha256 -notmatch '^[a-fA-F0-9]{64}$') { Fail $name 'sha256 must be the 64-character SHA-256 of the .bfplugin file' }
    foreach ($file in @($entry.entryAssembly, $entry.editorAssembly, $entry.runtimeFile) + @($entry.runtimeFiles.PSObject.Properties.Value) | Where-Object { $_ }) {
        if ($file -ne [IO.Path]::GetFileName($file) -or $file.Contains(':')) { Fail $name "$file must be a simple file name" }
    }
    if ($SkipDownloads -or $entry.downloadUrl -notmatch '^https://') { continue }

    # Download the package and check it exactly as the Package Manager will before installing.
    $temp = [IO.Path]::GetTempFileName()
    try {
        Invoke-WebRequest -Uri $entry.downloadUrl -OutFile $temp -MaximumRedirection 5 -UseBasicParsing
        if ((Get-Item -LiteralPath $temp).Length -gt $maximumBytes) { Fail $name 'package is larger than 128 MB'; continue }
        $hash = (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash
        if ($hash -ne $entry.sha256.ToUpperInvariant()) { Fail $name "sha256 does not match the download (actual $($hash.ToLowerInvariant()))" }
        $archive = [IO.Compression.ZipFile]::OpenRead($temp)
        try {
            $names = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
            if ($archive.Entries.Count -gt 4096 -or ($archive.Entries | Measure-Object Length -Sum).Sum -gt $maximumBytes) { Fail $name 'package expands to more than 4096 files or 128 MB' }
            if ($names | Where-Object { $_ -match '(^|/)\.\.?(/|$)' -or $_.Contains(':') -or $_.StartsWith('/') }) { Fail $name 'package contains unsafe paths' }
            $manifestEntry = $archive.GetEntry('plugin.json')
            if (-not $manifestEntry) { Fail $name 'package has no plugin.json at its root'; continue }
            $reader = [IO.StreamReader]::new($manifestEntry.Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($manifest.id -ne $entry.id -or $manifest.version -ne $entry.version -or $manifest.apiVersion -ne $entry.apiVersion) {
                Fail $name "plugin.json in the package says $($manifest.id) $($manifest.version) (api $($manifest.apiVersion))"
            }
            foreach ($assembly in @($manifest.entryAssembly, $manifest.editorAssembly) | Where-Object { $_ }) {
                if ($names -notcontains $assembly) { Fail $name "package is missing $assembly" }
            }
        } finally { $archive.Dispose() }
    } catch { Fail $name "download failed: $($_.Exception.Message)" }
    finally { Remove-Item -LiteralPath $temp -ErrorAction SilentlyContinue }
}

if ($errors.Count -gt 0) {
    $errors | ForEach-Object { Write-Host "::error::$_" }
    throw "$($errors.Count) problem(s) in $([IO.Path]::GetFileName($Catalog))."
}
Write-Host "$([IO.Path]::GetFileName($Catalog)): $($entries.Count) community plugin(s) valid."
