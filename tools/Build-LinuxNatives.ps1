<#
.SYNOPSIS
Cross-compiles the plugins' native libraries for linux-x64 on Windows with Zig (no WSL or Linux machine needed).

.DESCRIPTION
- libmanifoldc.so for the CSG plugin, from the ManifoldNET source commit the NuGet package was built from (so its C API
  matches ManifoldNET's P/Invokes), sequential (no TBB), written to Plugins/Csg/BrutalForge.Csg/ThirdParty/linux-x64.
- libbox3d.so for the Box3D plugin, from the same Box3D checkout as the Windows box3d.dll, written next to it
  (<BRUTAL>/.build/box3d-native-linux).
Targets glibc 2.28 (SteamOS / Steam Linux Runtime and every current distribution). The C++ runtime is linked statically,
so each library needs only libc, libm, libpthread and libdl. Zig and Ninja come from PyPI into .build/linux-cross.
#>
[CmdletBinding()]
param(
    [string]$Box3DSource = (Join-Path $env:USERPROFILE 'Repos/BRUTAL/.build/box3d'),
    [string]$Box3DOutput = (Join-Path $env:USERPROFILE 'Repos/BRUTAL/.build/box3d-native-linux'),
    [switch]$SkipManifold,
    [switch]$SkipBox3D
)
$ErrorActionPreference = 'Stop'
$workspace = (Split-Path (Split-Path $PSScriptRoot))
$work = Join-Path $workspace '.build/linux-cross'
New-Item -ItemType Directory -Force $work | Out-Null
$python = Join-Path $work 'tools/Scripts/python.exe'
if (-not (Test-Path -LiteralPath $python)) {
    & python -m venv (Join-Path $work 'tools')
    if ($LASTEXITCODE -ne 0) { throw 'Creating the Python environment for Zig failed.' }
}
& $python -m pip install --quiet --disable-pip-version-check 'ziglang==0.17.1' 'ninja==1.13.2'
if ($LASTEXITCODE -ne 0) { throw 'Installing Zig and Ninja failed.' }
$zig = (Join-Path $work 'tools/Lib/site-packages/ziglang/zig.exe').Replace('\', '/')
$env:PATH = (Join-Path $work 'tools/Scripts') + ';' + $env:PATH

# CMake needs plain compiler executables; these wrappers pin the target.
$target = 'x86_64-linux-gnu.2.28'
foreach ($tool in 'cc', 'c++', 'ar', 'ranlib') {
    $arguments = if ($tool -in 'cc', 'c++') { "$tool -target $target" } else { $tool }
    [IO.File]::WriteAllText((Join-Path $work "zig-$tool.cmd"), "@`"$zig`" $arguments %*`r`n")
}
$w = $work.Replace('\', '/')
$toolchain = Join-Path $work 'linux-x64.cmake'
[IO.File]::WriteAllText($toolchain, @"
set(CMAKE_SYSTEM_NAME Linux)
set(CMAKE_SYSTEM_PROCESSOR x86_64)
set(CMAKE_C_COMPILER "$w/zig-cc.cmd")
set(CMAKE_CXX_COMPILER "$w/zig-c++.cmd")
set(CMAKE_AR "$w/zig-ar.cmd" CACHE FILEPATH "" FORCE)
set(CMAKE_RANLIB "$w/zig-ranlib.cmd" CACHE FILEPATH "" FORCE)
set(CMAKE_FIND_ROOT_PATH_MODE_PROGRAM NEVER)
set(CMAKE_FIND_ROOT_PATH_MODE_LIBRARY ONLY)
set(CMAKE_FIND_ROOT_PATH_MODE_INCLUDE ONLY)
"@)

function Invoke-CMake([string[]]$Arguments) {
    & cmake @Arguments
    if ($LASTEXITCODE -ne 0) { throw "cmake $($Arguments -join ' ') failed." }
}
# Strip symbols at link time (zig objcopy cannot strip ELF files).
$common = @('-G', 'Ninja', "-DCMAKE_TOOLCHAIN_FILE=$toolchain", '-DCMAKE_BUILD_TYPE=Release', '-DCMAKE_SHARED_LINKER_FLAGS=-s',
    '-DCMAKE_DISABLE_PRECOMPILE_HEADERS=ON')

if (-not $SkipManifold) {
    # ManifoldNET 1.0.7-alpha's nuspec names this repository and commit.
    $manifold = Join-Path $work 'manifold-src'
    if (-not (Test-Path -LiteralPath (Join-Path $manifold '.git'))) {
        & git clone --quiet https://github.com/weianweigan/manifold-csharp.git $manifold
        if ($LASTEXITCODE -ne 0) { throw 'Cloning the Manifold source failed.' }
    }
    & git -C $manifold checkout --quiet 94bd588a03bf6c22c41c2bf2539b1c980e497b6e
    if ($LASTEXITCODE -ne 0) { throw 'Checking out the ManifoldNET commit failed.' }
    $build = Join-Path $work 'manifold-build'
    # Static internal libraries so libmanifoldc.so is self-contained; no TBB (MANIFOLD_PAR=NONE).
    Invoke-CMake (@('-S', $manifold, '-B', $build) + $common + @('-DBUILD_SHARED_LIBS=OFF', '-DMANIFOLD_PAR=NONE', '-DMANIFOLD_TEST=OFF',
        '-DMANIFOLD_CBIND=ON', '-DMANIFOLD_PYBIND=OFF', '-DMANIFOLD_JSBIND=OFF', '-DMANIFOLD_EXPORT=OFF'))
    Invoke-CMake @('--build', $build, '--target', 'manifoldc')
    $destination = Join-Path $workspace 'Plugins/Csg/BrutalForge.Csg/ThirdParty/linux-x64'
    New-Item -ItemType Directory -Force $destination | Out-Null
    Copy-Item -LiteralPath (Join-Path $build 'bindings/c/libmanifoldc.so') -Destination $destination -Force
    Copy-Item -LiteralPath (Join-Path $manifold 'LICENSE') -Destination (Join-Path $destination 'manifold.LICENSE.txt') -Force
    Write-Host "libmanifoldc.so -> $destination"
}

if (-not $SkipBox3D) {
    if (-not (Test-Path -LiteralPath (Join-Path $Box3DSource 'CMakeLists.txt'))) { throw "Box3D source not found: $Box3DSource" }
    $build = Join-Path $work 'box3d-build'
    # The same options as the Windows box3d.dll build (<BRUTAL>/.build/box3d-native-prototype).
    Invoke-CMake (@('-S', $Box3DSource, '-B', $build) + $common + @('-DBUILD_SHARED_LIBS=ON', '-DBOX3D_SAMPLES=OFF', '-DBOX3D_UNIT_TESTS=OFF',
        '-DBOX3D_BENCHMARKS=OFF', '-DBOX3D_DOCS=OFF', '-DBOX3D_VALIDATE=ON', '-DBOX3D_PROFILE=OFF'))
    Invoke-CMake @('--build', $build, '--target', 'box3d')
    New-Item -ItemType Directory -Force $Box3DOutput | Out-Null
    $library = Get-ChildItem -LiteralPath (Join-Path $build 'bin') -Filter 'libbox3d.so.*.*' | Select-Object -First 1
    Copy-Item -LiteralPath $library.FullName -Destination (Join-Path $Box3DOutput 'libbox3d.so') -Force
    Write-Host "libbox3d.so -> $Box3DOutput"
}
