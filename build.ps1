<#
  Builds Chroniva with the C# compiler that ships with Windows (.NET Framework 4.8). Nothing to install.

    .\build.ps1             # out\Chroniva\Chroniva.exe
    .\build.ps1 -Package    # also out\release\Chroniva-<version>.zip, ready to attach to a GitHub release

  The version comes from src\Chroniva\AssemblyInfo.cs.
#>
param([switch]$Package)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$winmd = Join-Path $env:WINDIR 'System32\WinMetadata'

$refs = @(
    'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
    'System.Runtime.dll', 'System.Runtime.WindowsRuntime.dll', 'System.Runtime.InteropServices.WindowsRuntime.dll',
    'WPF\UIAutomationClient.dll', 'WPF\UIAutomationTypes.dll', 'WPF\WindowsBase.dll'
) | ForEach-Object { '/r:' + (Join-Path $fw $_) }
# WinRT metadata from this PC's Windows install, for notifications.
$refs += @('Windows.Foundation.winmd', 'Windows.UI.winmd', 'Windows.Data.winmd') | ForEach-Object { '/r:' + (Join-Path $winmd $_) }

$srcDir = Join-Path $root 'src\Chroniva'
$sources = Get-ChildItem $srcDir -Filter *.cs | ForEach-Object { $_.FullName }
$manifest = Join-Path $srcDir 'app.manifest'
$outDir = Join-Path $root 'out\Chroniva'
$exe = Join-Path $outDir 'Chroniva.exe'
# The icon is only an input to the build (it ends up inside the exe), so it's kept out of the output folder.
$obj = Join-Path $root 'obj\Chroniva'
$ico = Join-Path $obj 'chroniva.ico'
New-Item -ItemType Directory -Force $outDir, $obj | Out-Null

function Invoke-Csc([string[]]$cscArgs) {
    & $csc @cscArgs
    if ($LASTEXITCODE -ne 0) { throw "csc failed ($LASTEXITCODE)" }
}

$common = @('/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/langversion:5', "/win32manifest:$manifest") + $refs

Write-Host 'Building Chroniva ...' -ForegroundColor Cyan
# Pass 1: build, then let the exe draw its own icon (winexe: '&' wouldn't wait, so Start-Process -Wait).
Invoke-Csc ($common + @("/out:$exe") + $sources)
Start-Process -FilePath $exe -ArgumentList @('--write-icon', "`"$ico`"") -Wait -NoNewWindow
if (-not (Test-Path $ico)) { throw 'icon generation failed' }
# Pass 2: embed the icon. Just the exe: DPI awareness is in its manifest and .NET 4.8 ships with Windows.
Invoke-Csc ($common + @("/out:$exe", "/win32icon:$ico") + $sources)
$version = (Get-Item $exe).VersionInfo.ProductVersion
Write-Host "  -> $exe (version $version)" -ForegroundColor Green

if ($Package) {
    # Only the exe and the docs: never the Chroniva.ini of whoever built it.
    $rel = Join-Path $root 'out\release'
    $stage = Join-Path $root "obj\release\Chroniva-$version"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Force $stage, $rel | Out-Null
    Copy-Item $exe, (Join-Path $root 'README.md'), (Join-Path $root 'CHANGELOG.md'), (Join-Path $root 'LICENSE') $stage
    $zip = Join-Path $rel "Chroniva-$version.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
    Write-Host "  -> $zip" -ForegroundColor Green
}
