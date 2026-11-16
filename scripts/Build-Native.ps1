<#
.SYNOPSIS
Builds native/ (FuckThisJIT.Native.dll, x64) with CMake and MSVC.
.DESCRIPTION
Locates Visual Studio through vswhere, picks the matching CMake generator, configures into
artifacts/native/build and copies the DLL to artifacts/native/bin/<Configuration>/FuckThisJIT.Native.dll,
which is where scripts/Build.ps1 packages it from. CMake comes from PATH, or from Visual Studio's bundled copy.
Warnings are errors (/W4 /WX). All output stays under artifacts/ (gitignored).
.PARAMETER Configuration
Build configuration. Default Release.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'native'
$buildRoot = Join-Path $root 'artifacts\native\build'
$binRoot = Join-Path $root "artifacts\native\bin\$Configuration"

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw 'vswhere.exe not found; install Visual Studio with the C++ desktop workload.' }
$vsPath = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
$vsVersion = (& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationVersion | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($vsPath) -or [string]::IsNullOrWhiteSpace($vsVersion)) { throw 'No Visual Studio with the MSVC x64 toolset (VC.Tools.x86.x64) was found.' }

$generators = @{ '18' = 'Visual Studio 18 2026'; '17' = 'Visual Studio 17 2022'; '16' = 'Visual Studio 16 2019' }
$major = ([string]$vsVersion).Split('.')[0]
if (-not $generators.ContainsKey($major)) { throw "Unsupported Visual Studio major version $major ($vsVersion)." }

$cmake = (Get-Command cmake -ErrorAction SilentlyContinue | Select-Object -First 1)
if ($cmake) { $cmake = $cmake.Source }
else {
    $cmake = Join-Path $vsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
    if (-not (Test-Path -LiteralPath $cmake -PathType Leaf)) { throw 'cmake was not found on PATH or in the Visual Studio installation.' }
}

& $cmake --fresh -S $source -B $buildRoot -G $generators[$major] -A x64 | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed.' }
& $cmake --build $buildRoot --config $Configuration --parallel | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }

$built = Join-Path $buildRoot "$Configuration\FuckThisJIT.Native.dll"
if (-not (Test-Path -LiteralPath $built -PathType Leaf)) { throw "Native build did not produce $built." }
New-Item -ItemType Directory -Path $binRoot -Force | Out-Null
Copy-Item -LiteralPath $built -Destination (Join-Path $binRoot 'FuckThisJIT.Native.dll') -Force
Write-Output "Native: $(Join-Path $binRoot 'FuckThisJIT.Native.dll')"
